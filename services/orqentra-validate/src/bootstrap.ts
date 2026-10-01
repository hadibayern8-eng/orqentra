import { loadValidateEnv } from './config/validate-env';
import { assertContractDatabasePosture, createContractPool } from './database/contract-database';
import type { ValidateRuntime } from './database/contract-database.module';

/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E3 — everything that must be true BEFORE the application exists.
 *
 * 1. the mandatory database configuration is present and valid (loadValidateEnv, fail closed);
 * 2. the contract pool is created as a direct login of orqentra_validate;
 * 3. PostgreSQL itself confirms the approved E1 least-privilege posture for that login.
 *
 * Any failure throws a ValidateStartupError whose message names requirements only, and the pool is closed. The
 * Kafka consumer does not exist until this has succeeded, so no record is ever processed by an unverified runtime.
 * main.ts and the disposable enforcement harness both go through this function, so the harness proves the
 * production startup path rather than a copy of it.
 */
export async function prepareValidateRuntime(env: NodeJS.ProcessEnv): Promise<ValidateRuntime> {
  const config = loadValidateEnv(env);
  const pool = createContractPool(config);
  try {
    await assertContractDatabasePosture(pool);
  } catch (error) {
    await pool.end().catch(() => undefined);
    throw error;
  }
  return { pool, status: Object.freeze({ verified: true }) };
}
