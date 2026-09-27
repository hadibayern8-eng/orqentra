import { z } from 'zod';
import { baseEnvSchema, loadEnv } from '@orqentra/shared-config';
import { isArgon2idEncodedHash } from '../common/crypto/argon2-parameters.js';

/** A configuration value counts as supplied only when it is a non-blank string. */
const supplied = (value: unknown): value is string =>
  typeof value === 'string' && value.trim().length > 0;

/**
 * THE SINGLE DEFINITION OF "THE SERVICE PRINCIPAL IS CONFIGURED".
 *
 * <p>
 * Used by BOTH the schema refinement below and ServicePrincipalModule.register(), so the boot
 * validator and the route-registration decision cannot disagree about what "configured" means.
 * Two independently written predicates would be free to drift into a state where the process
 * boots but the route is missing, or worse, present without a verifier.
 * </p>
 *
 * <p>
 * BOOT ORDER. register() runs during module evaluation, which in this CommonJS build happens when
 * main.ts requires app.module.js — before bootstrap() calls loadIamEnv(). That is safe here
 * because both read the same process.env: no .env file exists in this repository, so
 * ConfigModule never mutates process.env, and every required IAM variable is set by the launcher
 * as a real environment variable before node starts. A partial configuration is still refused,
 * by loadIamEnv() in bootstrap(), before the process ever listens.
 * </p>
 */
export function isServicePrincipalConfigured(
  env: NodeJS.ProcessEnv = process.env,
): boolean {
  return (
    supplied(env['SERVICE_PRINCIPAL_CLIENT_ID']) &&
    supplied(env['SERVICE_PRINCIPAL_SECRET_HASH'])
  );
}

/**
 * IAM-specific environment schema.
 * Extends the base schema shared by all services.
 * Service fails to start if any required variable is missing or malformed.
 *
 * JWT key notes:
 *   - JWT_PRIVATE_KEY / JWT_PUBLIC_KEY must be PEM-formatted RS256 keys.
 *   - When stored as a single-line env var, encode literal newlines as \n.
 *     The schema transforms them back to actual newlines before use.
 *   - Never commit real keys. Use a secrets manager in production.
 */
export const iamEnvSchema = baseEnvSchema.extend({
  PORT: z.coerce.number().int().positive().default(3001),

  JWT_PRIVATE_KEY: z
    .string()
    .min(1)
    .transform((k) => k.replace(/\\n/g, '\n')),

  JWT_PUBLIC_KEY: z
    .string()
    .min(1)
    .transform((k) => k.replace(/\\n/g, '\n')),

  // Token issuer. The resource API validates this exact string, so the two services must be
  // configured to the same value. Required rather than defaulted: a silent default here would
  // let IAM and API drift apart and only fail at runtime, which is the mismatch this replaces.
  JWT_ISSUER: z.string().min(1),

  JWT_EXPIRES_IN: z.coerce.number().int().positive().default(900),

// ABSOLUTE session ceiling. Set at login and never advanced by a refresh.
  REFRESH_TOKEN_EXPIRES_DAYS: z.coerce.number().int().positive().default(7),

  // IDLE window. A family with no successful refresh inside this interval is dead even though
  // its absolute expiry is still in the future.
  //
  // 720 minutes (12h) is a DEVELOPMENT default chosen conservatively because the source
  // documentation does not specify one - the handoff lists 7-day idle / 30-day absolute as
  // "recommended but NOT approved". It must be shorter than the absolute ceiling to have any
  // effect. Production values require explicit approval.
  REFRESH_IDLE_TIMEOUT_MINUTES: z.coerce.number().int().positive().default(720),

  // Exact browser origins permitted to send credentialed (cookie-bearing) requests.
  // Comma-separated. Never '*': a wildcard is invalid with credentials and would expose the
  // refresh cookie to any site.
  CORS_ALLOWED_ORIGINS: z.string().default('http://localhost:5173'),

  // Secure flag on the refresh cookie. Defaults ON; only a local HTTP dev origin may turn it
  // off, and doing so is an explicit, visible act.
  //
  // NOT z.coerce.boolean(): that treats ANY non-empty string as true, so the literal 'false'
  // would silently stay true. Only the exact string 'false' disables it, and anything
  // unrecognised keeps the secure default rather than failing open.
  REFRESH_COOKIE_SECURE: z
    .string()
    .optional()
    .transform((v) => v?.trim().toLowerCase() !== 'false'),

  // ── MFA ─────────────────────────────────────────────────────────────────────
  //
  // TOTP seeds are encrypted with Vault Transit so the encryption key never leaves Vault. All
  // three are REQUIRED rather than defaulted: a service that starts without them would accept
  // enrollment and then be unable to verify anything, which is worse than refusing to boot.
  //
  // ORQENTRA_VAULT_IAM_TOKEN is IAM's own restricted identity — scoped to encrypt/decrypt on the
  // MFA key alone. It is deliberately NOT ORQENTRA_VAULT_APP_TOKEN: the API's connector-secret
  // capability and IAM's MFA capability are separate trust domains.
  VAULT_ADDR: z.string().min(1),
  ORQENTRA_VAULT_IAM_TOKEN: z.string().min(1),
  VAULT_MFA_KEY_NAME: z.string().min(1).default('orqentra-mfa'),

  // Challenge lifetime between the password leg and the second factor.
  MFA_CHALLENGE_TTL_SECONDS: z.coerce.number().int().positive().default(300),

  // Failed second-factor attempts permitted per challenge before it is destroyed and the user
  // must re-authenticate with their password.
  MFA_MAX_ATTEMPTS: z.coerce.number().int().positive().default(5),

  // ── Service principal (optional as a WHOLE) ─────────────────────────────────
  //
  // The one machine identity permitted to mint organization-scoped ingest tokens. Optional
  // because a deployment that does not need service tokens must not be forced to invent a
  // credential: with these absent the token route is never registered at all, so there is no
  // surface to probe. Supplying only part of it is a BOOT FAILURE — see the refinement below.
  //
  // THERE IS NO AUDIENCE OR SCOPE VARIABLE, DELIBERATELY. The service token's audience
  // (orqentra-ingest) and scope (events:publish) are code constants in
  // auth/jwt/jwt-payload.interface.ts. Making them configurable — even validated against an exact
  // literal — would leave a field that LOOKS repurposable, and the whole point is that an
  // operator cannot re-aim this principal at another service. Unexpressible beats validated.

  /** Non-secret identifier of the service principal. */
  SERVICE_PRINCIPAL_CLIENT_ID: z.string().trim().min(1).optional(),

  /**
   * Argon2id ENCODED VERIFIER of the client secret. Never the secret itself.
   *
   * The shape is enforced so that a plaintext secret pasted here is a boot failure rather than a
   * value that is stored in configuration and can never verify anything.
   */
  SERVICE_PRINCIPAL_SECRET_HASH: z
    .string()
    .trim()
    .min(1)
    .optional()
    .refine((v) => v === undefined || isArgon2idEncodedHash(v), {
      message:
        'must be an Argon2id ENCODED HASH ($argon2id$v=..$m=..,t=..,p=..$salt$hash), not a plaintext secret',
    }),

  /**
   * Service-token lifetime in seconds. Its own setting, NOT JWT_EXPIRES_IN: one variable governing
   * both would mean retuning human sessions silently retunes machine credentials.
   *
   * The floor is twice the 60-second refresh safety margin a future token cache will use — below
   * that a cache would discard tokens nearly as fast as it mints them. The ceiling equals the
   * human access-token default, which keeps one platform invariant true: no Orqentra-issued access
   * token outlives 15 minutes.
   */
  SERVICE_TOKEN_EXPIRES_IN: z.coerce.number().int().min(120).max(900).default(300),
})
  .superRefine((env, ctx) => {
    // ALL OR NOTHING. A half-configured principal is the dangerous state: a client id with no
    // verifier would be an identity nothing can authenticate, and a verifier with no client id
    // would be an unreachable credential sitting in configuration. Either is a deployment mistake
    // that must stop the service rather than degrade it.
    const parts = {
      SERVICE_PRINCIPAL_CLIENT_ID: env.SERVICE_PRINCIPAL_CLIENT_ID,
      SERVICE_PRINCIPAL_SECRET_HASH: env.SERVICE_PRINCIPAL_SECRET_HASH,
    };
    const present = Object.values(parts).filter(supplied);
    if (present.length === 0 || present.length === Object.keys(parts).length) return;

    for (const [name, value] of Object.entries(parts)) {
      if (supplied(value)) continue;
      ctx.addIssue({
        code: z.ZodIssueCode.custom,
        path: [name],
        // Names the field and the rule. Never the value: configuration errors are read from
        // consoles and log files that are not necessarily as protected as configuration is.
        message:
          'is required when any other service-principal variable is set. The service principal ' +
          'is configured as a whole or not at all.',
      });
    }
  });

export type IamEnv = z.infer<typeof iamEnvSchema>;

export function loadIamEnv(env: NodeJS.ProcessEnv = process.env): IamEnv {
  return loadEnv(iamEnvSchema, env);
}
