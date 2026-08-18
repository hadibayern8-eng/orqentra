import { z } from 'zod';
import { baseEnvSchema, loadEnv } from '@orqentra/shared-config';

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
});

export type IamEnv = z.infer<typeof iamEnvSchema>;

export function loadIamEnv(env: NodeJS.ProcessEnv = process.env): IamEnv {
  return loadEnv(iamEnvSchema, env);
}
