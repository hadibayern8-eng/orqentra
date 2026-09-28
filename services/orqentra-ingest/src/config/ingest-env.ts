import { z } from 'zod';
import { ServiceTokenVerifier } from '../auth/service-token-verifier';

/**
 * ITEM 12, S5a — orqentra-ingest's MANDATORY configuration, validated before Nest is created.
 *
 * Authentication and connector binding are no longer optional, so neither is their configuration: a
 * missing or malformed value stops the process. There is no default, no fallback role and no tracked .env.
 *
 *   JWT_PUBLIC_KEY     IAM's RS256 PUBLIC key (PEM; the escaped-newline form "\n" is accepted, as in IAM)
 *   JWT_ISSUER         IAM's issuer, compared exactly by the S3a verifier
 *   POSTGRES_HOST / POSTGRES_PORT / POSTGRES_DB / POSTGRES_USER / POSTGRES_PASSWORD
 *                      a DIRECT LOGIN for the S3b binding read. POSTGRES_USER must be EXACTLY
 *                      orqentra_ingest — never the schema owner, never another runtime role.
 *
 * Every refusal names the VARIABLE, never its value: a key, an issuer or a password must not surface in a
 * startup log.
 */
export const INGEST_DATABASE_ROLE = 'orqentra_ingest';

const schema = z.object({
  JWT_PUBLIC_KEY: z.string().min(1),
  JWT_ISSUER: z.string().min(1),
  POSTGRES_HOST: z.string().min(1),
  POSTGRES_PORT: z.coerce.number().int().min(1).max(65535),
  POSTGRES_DB: z.string().min(1),
  POSTGRES_USER: z.literal(INGEST_DATABASE_ROLE),
  POSTGRES_PASSWORD: z.string().min(1),
});

export interface IngestDatabaseConfig {
  readonly host: string;
  readonly port: number;
  readonly database: string;
  readonly user: typeof INGEST_DATABASE_ROLE;
  readonly password: string;
}

export interface IngestConfig {
  readonly jwtPublicKeyPem: string;
  readonly jwtIssuer: string;
  readonly database: IngestDatabaseConfig;
}

/** A startup refusal. The message names requirements only — never a configured value. */
export class IngestStartupError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'IngestStartupError';
  }
}

export function loadIngestEnv(env: NodeJS.ProcessEnv): IngestConfig {
  const parsed = schema.safeParse(env);
  if (!parsed.success) {
    const names = [...new Set(parsed.error.issues.map((issue) => String(issue.path[0])))].sort();
    throw new IngestStartupError(
      `orqentra-ingest configuration is missing or invalid: ${names.join(', ')}. ` +
        `POSTGRES_USER must be ${INGEST_DATABASE_ROLE}.`,
    );
  }

  const values = parsed.data;
  const jwtPublicKeyPem = values.JWT_PUBLIC_KEY.replace(/\\n/g, '\n');

  // The key must be exactly what the S3a verifier accepts: RSA, at least 2048 bits, PUBLIC material only.
  // Constructing the verifier IS the check, so the two can never disagree.
  try {
    new ServiceTokenVerifier({ publicKeyPem: jwtPublicKeyPem, issuer: values.JWT_ISSUER });
  } catch {
    throw new IngestStartupError(
      'orqentra-ingest configuration is invalid: JWT_PUBLIC_KEY must be an RSA public key of at least ' +
        '2048 bits (public material only), and JWT_ISSUER must be non-empty.',
    );
  }

  return Object.freeze({
    jwtPublicKeyPem,
    jwtIssuer: values.JWT_ISSUER,
    database: Object.freeze({
      host: values.POSTGRES_HOST,
      port: values.POSTGRES_PORT,
      database: values.POSTGRES_DB,
      user: values.POSTGRES_USER,
      password: values.POSTGRES_PASSWORD,
    }),
  });
}
