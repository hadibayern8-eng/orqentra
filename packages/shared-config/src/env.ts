import { z } from 'zod';

/**
 * Base environment schema shared by all Orqentra services.
 * Each service extends this with its own required variables.
 *
 * Fails fast at startup with a clear error message if any required
 * variable is missing or malformed — never silently proceeds with
 * undefined config values.
 */
export const baseEnvSchema = z.object({
  NODE_ENV: z.enum(['development', 'test', 'production']).default('development'),
  LOG_LEVEL: z.enum(['trace', 'debug', 'info', 'warn', 'error', 'fatal']).default('info'),

  // Kafka
  KAFKA_BROKER_HOST: z.string().min(1),
  KAFKA_BROKER_PORT: z.coerce.number().int().min(1).max(65535).default(9092),

  // PostgreSQL
  POSTGRES_HOST: z.string().min(1),
  POSTGRES_PORT: z.coerce.number().int().min(1).max(65535).default(5432),
  POSTGRES_DB: z.string().min(1),
  POSTGRES_USER: z.string().min(1),
  POSTGRES_PASSWORD: z.string().min(1),

  // Redis
  REDIS_HOST: z.string().min(1),
  REDIS_PORT: z.coerce.number().int().min(1).max(65535).default(6379),
  REDIS_PASSWORD: z.string().min(1),
});

export type BaseEnv = z.infer<typeof baseEnvSchema>;

/**
 * Parses and validates process.env against the given Zod schema.
 * Throws a ZodError with a human-readable message on failure —
 * the service will not start if config is invalid.
 */
export function loadEnv<T extends z.ZodTypeAny>(schema: T, env: NodeJS.ProcessEnv = process.env): z.infer<T> {
  const result = schema.safeParse(env);

  if (!result.success) {
    const issues = result.error.issues
      .map((i) => `  ${i.path.join('.')}: ${i.message}`)
      .join('\n');
    throw new Error(`Configuration error — missing or invalid environment variables:\n${issues}`);
  }

  return result.data as z.infer<T>;
}

/** Convenience: parse base env from process.env */
export function loadBaseEnv(env: NodeJS.ProcessEnv = process.env): BaseEnv {
  return loadEnv(baseEnvSchema, env);
}
