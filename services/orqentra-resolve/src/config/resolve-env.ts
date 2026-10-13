/**
 * BUILD ORDER STEP 13, S13-4 — orqentra-resolve's persistent entity-registry ACTIVATION — and, since BUILD ORDER STEP
 * 12, S12-G3, its ALWAYS-required database configuration — validated before Nest is created (bootstrap.ts).
 *
 *   POSTGRES_HOST / POSTGRES_PORT / POSTGRES_DB / POSTGRES_USER / POSTGRES_PASSWORD   (ALWAYS mandatory)
 *       a DIRECT LOGIN as EXACTLY orqentra_resolve. Every resolved event carries routing_config.graph_engine, and that
 *       engine now comes only from the per-organization graph route in PostgreSQL (V045, D-G4 Option A) — there is no
 *       default engine, so a resolver without its database cannot route and refuses to start. No default, no fallback
 *       role, no tracked credential (S13-5 owns injection).
 *
 *   ENTITY_REGISTRY_PERSISTENT_ENABLED
 *       the explicit entity-registry activation gate. ABSENT or exactly `false` → DISABLED (the checked-in default): the
 *       legacy entity placeholder path runs; the database is used for graph routing only. Exactly `true` → ENABLED. Any
 *       other value is refused: an ambiguous switch on an identity path never guesses.
 *
 *   ENTITY_CACHE_TTL_SEC   (read only when ENABLED)
 *       the positive entity-cache TTL (existing variable; default 300), a positive integer.
 *
 * Every refusal names the VARIABLE, never its value.
 */
export const RESOLVE_DATABASE_ROLE = 'orqentra_resolve';
export const PERSISTENT_ACTIVATION_VARIABLE = 'ENTITY_REGISTRY_PERSISTENT_ENABLED';
const DEFAULT_ENTITY_CACHE_TTL_SEC = 300;

export interface ResolveDatabaseConfig {
  readonly host: string;
  readonly port: number;
  readonly database: string;
  readonly user: typeof RESOLVE_DATABASE_ROLE;
  readonly password: string;
}

export type ResolveEnv =
  | { readonly persistentRegistry: false; readonly database: ResolveDatabaseConfig }
  | { readonly persistentRegistry: true; readonly database: ResolveDatabaseConfig; readonly entityCacheTtlSec: number };

/** A startup refusal. The message names requirements only — never a configured value. */
export class ResolveStartupError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ResolveStartupError';
  }
}

const nonEmpty = (value: string | undefined): value is string => typeof value === 'string' && value.length > 0;

export function loadResolveEnv(env: NodeJS.ProcessEnv): ResolveEnv {
  const gate = env[PERSISTENT_ACTIVATION_VARIABLE];
  if (gate !== undefined && gate !== 'false' && gate !== 'true') {
    throw new ResolveStartupError(
      `orqentra-resolve configuration is invalid: ${PERSISTENT_ACTIVATION_VARIABLE} must be exactly true or false.`,
    );
  }
  const persistentRegistry = gate === 'true';

  const invalid: string[] = [];
  const host = env.POSTGRES_HOST;
  if (!nonEmpty(host)) invalid.push('POSTGRES_HOST');
  const portText = env.POSTGRES_PORT;
  const port = typeof portText === 'string' && /^[0-9]{1,5}$/.test(portText) ? Number(portText) : NaN;
  if (!(Number.isInteger(port) && port >= 1 && port <= 65535)) invalid.push('POSTGRES_PORT');
  const database = env.POSTGRES_DB;
  if (!nonEmpty(database)) invalid.push('POSTGRES_DB');
  if (env.POSTGRES_USER !== RESOLVE_DATABASE_ROLE) invalid.push('POSTGRES_USER');
  const password = env.POSTGRES_PASSWORD;
  if (!nonEmpty(password)) invalid.push('POSTGRES_PASSWORD');
  const ttlText = env.ENTITY_CACHE_TTL_SEC;
  const ttl = ttlText === undefined ? DEFAULT_ENTITY_CACHE_TTL_SEC : /^[0-9]{1,6}$/.test(ttlText) ? Number(ttlText) : NaN;
  if (persistentRegistry && !(Number.isInteger(ttl) && ttl > 0)) invalid.push('ENTITY_CACHE_TTL_SEC');

  if (invalid.length > 0) {
    throw new ResolveStartupError(
      `orqentra-resolve database configuration (required for graph routing) is missing or invalid: ` +
        `${invalid.join(', ')}. POSTGRES_USER must be ${RESOLVE_DATABASE_ROLE}.`,
    );
  }

  const config = Object.freeze({
    host: host as string, port, database: database as string, user: RESOLVE_DATABASE_ROLE, password: password as string,
  });
  if (!persistentRegistry) return Object.freeze({ persistentRegistry: false as const, database: config });
  return Object.freeze({ persistentRegistry: true as const, database: config, entityCacheTtlSec: ttl });
}
