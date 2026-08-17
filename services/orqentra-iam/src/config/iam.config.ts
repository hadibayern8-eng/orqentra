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

  REFRESH_TOKEN_EXPIRES_DAYS: z.coerce.number().int().positive().default(7),
});

export type IamEnv = z.infer<typeof iamEnvSchema>;

export function loadIamEnv(env: NodeJS.ProcessEnv = process.env): IamEnv {
  return loadEnv(iamEnvSchema, env);
}
