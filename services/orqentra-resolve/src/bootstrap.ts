import type { Pool } from 'pg';
import { loadResolveEnv, ResolveDatabaseConfig } from './config/resolve-env';
import type { ResolveRuntime } from './entity-mount/entity-mount.module';
import { assertRegistryDatabasePosture, createRegistryPool } from './entity-mount/registry-database';

/**
 * BUILD ORDER STEP 13, S13-4 — everything that must be true BEFORE the application (and its Kafka consumer) exists.
 *
 * 1. the activation gate and, only when it is on, the database configuration are valid (loadResolveEnv, fail closed);
 * 2. DISABLED → the legacy runtime: no pool is created and no database configuration is read;
 * 3. ENABLED → the pool is created as a direct login of orqentra_resolve, and PostgreSQL itself must confirm the role
 *    posture and the frozen V044 contract. Any failure closes the pool and throws ResolveStartupError: the service
 *    never starts in a state where an eligible subject could silently take the legacy path.
 *
 * main.ts and the disposable mount harness both go through this function, so the harness proves the production
 * startup path rather than a copy of it.
 */
const DISABLED: ResolveRuntime = Object.freeze({ persistentRegistry: false as const });

export async function prepareResolveRuntime(
  env: NodeJS.ProcessEnv,
  createPool: (database: ResolveDatabaseConfig) => Pool = createRegistryPool,
): Promise<ResolveRuntime> {
  const config = loadResolveEnv(env);
  if (!config.persistentRegistry) return DISABLED;

  const pool = createPool(config.database);
  try {
    await assertRegistryDatabasePosture(pool);
  } catch (error) {
    await pool.end().catch(() => undefined);
    throw error;
  }
  return Object.freeze({ persistentRegistry: true as const, pool, entityCacheTtlSec: config.entityCacheTtlSec });
}
