import type { Pool } from 'pg';
import { prepareResolveRuntime } from './bootstrap';
import { ResolveStartupError } from './config/resolve-env';
import { RESOLVER_COLUMN_MATRIX, V044_COLUMNS, V044_INDEXES } from './entity-mount/registry-database';

/** S13-4 — the startup path main.ts and the disposable harness both use. */

const enabled = {
  ENTITY_REGISTRY_PERSISTENT_ENABLED: 'true',
  POSTGRES_HOST: 'h', POSTGRES_PORT: '5432', POSTGRES_DB: 'd', POSTGRES_USER: 'orqentra_resolve', POSTGRES_PASSWORD: 'p',
};
const goodRow = {
  session_user: 'orqentra_resolve', current_user: 'orqentra_resolve', rolcanlogin: true, rolsuper: false, rolbypassrls: false,
  rolinherit: false, rolcreatedb: false, rolcreaterole: false, rolreplication: false, memberships: 0, schema_create: false,
  column_privileges: RESOLVER_COLUMN_MATRIX.join(';'), destructive_privileges: 0, other_relation_privileges: 0,
  v044_columns: V044_COLUMNS.length, alias_identity_key: true, v044_indexes: V044_INDEXES.length, transition_guard: true,
  pg_trgm: true, rls_forced_tables: 3,
};
const fakePool = (row: Record<string, unknown>) => {
  const pool = { query: jest.fn().mockResolvedValue({ rows: [row] }), end: jest.fn().mockResolvedValue(undefined) };
  return pool;
};

describe('prepareResolveRuntime', () => {
  it('disabled (default): no pool, no database configuration needed', async () => {
    const createPool = jest.fn();
    expect(await prepareResolveRuntime({}, createPool)).toEqual({ persistentRegistry: false });
    expect(createPool).not.toHaveBeenCalled();
  });

  it('enabled + verified posture → the persistent runtime with that pool', async () => {
    const pool = fakePool(goodRow);
    const runtime = await prepareResolveRuntime(enabled, () => pool as unknown as Pool);
    expect(runtime).toEqual({ persistentRegistry: true, pool, entityCacheTtlSec: 300 });
    expect(pool.end).not.toHaveBeenCalled();
  });

  it('enabled + a failed posture (e.g. a V043 database) → refusal, and the pool is CLOSED', async () => {
    const pool = fakePool({ ...goodRow, v044_columns: 0 });
    await expect(prepareResolveRuntime(enabled, () => pool as unknown as Pool)).rejects.toBeInstanceOf(ResolveStartupError);
    expect(pool.end).toHaveBeenCalled();
  });

  it('enabled + missing configuration → refusal before any pool exists', async () => {
    const createPool = jest.fn();
    await expect(prepareResolveRuntime({ ENTITY_REGISTRY_PERSISTENT_ENABLED: 'true' }, createPool)).rejects.toBeInstanceOf(ResolveStartupError);
    expect(createPool).not.toHaveBeenCalled();
  });
});
