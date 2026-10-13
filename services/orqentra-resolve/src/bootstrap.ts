import type { Pool } from 'pg';
import { loadResolveEnv, ResolveDatabaseConfig } from './config/resolve-env';
import type { ResolveRuntime } from './entity-mount/entity-mount.module';
import { assertRegistryDatabasePosture, createRegistryPool } from './entity-mount/registry-database';

/**
 * BUILD ORDER STEP 13, S13-4 (+ STEP 12, S12-G3) — everything that must be true BEFORE the application (and its Kafka
 * consumer) exists.
 *
 * 1. the activation gate and the database configuration are valid (loadResolveEnv, fail closed);
 * 2. the pool is ALWAYS created as a direct login of orqentra_resolve — graph routing reads the per-organization route
 *    (V045) on every event, whichever entity path is active — and PostgreSQL itself must confirm the role posture, the
 *    frozen V044 contract and the V045 routing authority. Any failure closes the pool and throws ResolveStartupError;
 * 3. DISABLED → the legacy entity path over that pool's routing; ENABLED → the persistent registry as well. The service
 *    never starts in a state where an eligible subject could silently take the legacy path, or an event could be
 *    routed without its authoritative route.
 *
 * main.ts and the disposable mount harness both go through this function, so the harness proves the production
 * startup path rather than a copy of it.
 */
export async function prepareResolveRuntime(
  env: NodeJS.ProcessEnv,
  createPool: (database: ResolveDatabaseConfig) => Pool = createRegistryPool,
): Promise<ResolveRuntime> {
  const config = loadResolveEnv(env);

  const pool = createPool(config.database);
  try {
    await assertRegistryDatabasePosture(pool);
  } catch (error) {
    await pool.end().catch(() => undefined);
    throw error;
  }
  if (!config.persistentRegistry) return Object.freeze({ persistentRegistry: false as const, pool });
  return Object.freeze({ persistentRegistry: true as const, pool, entityCacheTtlSec: config.entityCacheTtlSec });
}
