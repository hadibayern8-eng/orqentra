import { INestApplication, ValidationPipe } from '@nestjs/common';
import type { IngestRuntime } from './app.module';
import { loadIngestEnv } from './config/ingest-env';
import { assertBindingDatabasePosture, createBindingPool } from './database/binding-database';

/**
 * ITEM 12, S5a — everything that must be true BEFORE the application exists.
 *
 * 1. the mandatory configuration is present and valid (loadIngestEnv, fail closed);
 * 2. the binding pool is created as a direct login of orqentra_ingest;
 * 3. PostgreSQL itself confirms the approved least-privilege posture for that login.
 *
 * Any failure throws an IngestStartupError whose message names requirements only, and the pool is closed.
 * main.ts and the disposable end-to-end harness both go through this function, so the harness proves the
 * production startup path rather than a copy of it.
 */
export async function prepareIngestRuntime(env: NodeJS.ProcessEnv): Promise<IngestRuntime> {
  const config = loadIngestEnv(env);
  const pool = createBindingPool(config.database);
  try {
    await assertBindingDatabasePosture(pool);
  } catch (error) {
    await pool.end().catch(() => undefined);
    throw error;
  }
  return { config, pool };
}

/** The global request pipeline, shared by main.ts and the harness. Unchanged by S5a. */
export function configureIngestApp(app: INestApplication): void {
  app.useGlobalPipes(
    new ValidationPipe({
      whitelist: true,
      forbidNonWhitelisted: false,
      transform: true,
      // Return all validation errors, not just the first one
      stopAtFirstError: false,
    }),
  );
}
