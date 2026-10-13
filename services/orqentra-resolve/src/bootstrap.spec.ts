import type { Pool } from 'pg';
import { prepareResolveRuntime } from './bootstrap';
import { ResolveStartupError } from './config/resolve-env';
import { RESOLVER_COLUMN_MATRIX, V044_COLUMNS, V044_INDEXES } from './entity-mount/registry-database';

/** S13-4 (+ S12-G3) — the startup path main.ts and the disposable harness both use. */

const database = {
  POSTGRES_HOST: 'h', POSTGRES_PORT: '5432', POSTGRES_DB: 'd', POSTGRES_USER: 'orqentra_resolve', POSTGRES_PASSWORD: 'p',
};
const enabled = { ENTITY_REGISTRY_PERSISTENT_ENABLED: 'true', ...database };
const goodRow = {
  session_user: 'orqentra_resolve', current_user: 'orqentra_resolve', rolcanlogin: true, rolsuper: false, rolbypassrls: false,
  rolinherit: false, rolcreatedb: false, rolcreaterole: false, rolreplication: false, memberships: 0, schema_create: false,
  column_privileges: RESOLVER_COLUMN_MATRIX.join(';'), destructive_privileges: 0, other_relation_privileges: 0,
  v044_columns: V044_COLUMNS.length, alias_identity_key: true, v044_indexes: V044_INDEXES.length, transition_guard: true,
  pg_trgm: true, routing_authority: true, rls_forced_tables: 4,
};
const fakePool = (row: Record<string, unknown>) => {
  const pool = { query: jest.fn().mockResolvedValue({ rows: [row] }), end: jest.fn().mockResolvedValue(undefined) };
  return pool;
};

describe('prepareResolveRuntime', () => {
  it('S12-G3 — disabled (default) still needs its database: graph routing has no default engine', async () => {
    const createPool = jest.fn();
    await expect(prepareResolveRuntime({}, createPool)).rejects.toBeInstanceOf(ResolveStartupError);
    expect(createPool).not.toHaveBeenCalled();
  });

  it('S12-G3 — disabled + verified posture → the legacy entity path over the routing pool', async () => {
    const pool = fakePool(goodRow);
    const runtime = await prepareResolveRuntime(database, () => pool as unknown as Pool);
    expect(runtime).toEqual({ persistentRegistry: false, pool });
    expect(pool.query).toHaveBeenCalledTimes(1);
    expect(pool.end).not.toHaveBeenCalled();
  });

  it('S12-G3 — disabled + a database without V045 routing authority → refusal, and the pool is CLOSED', async () => {
    const pool = fakePool({ ...goodRow, routing_authority: false, rls_forced_tables: 3,
      column_privileges: RESOLVER_COLUMN_MATRIX.filter((m) => !m.startsWith('organization_graph_routing.')).join(';') });
    const error = await prepareResolveRuntime(database, () => pool as unknown as Pool).catch((e) => e);
    expect(error).toBeInstanceOf(ResolveStartupError);
    expect(error.message).toContain('V045 graph routing authority');
    expect(pool.end).toHaveBeenCalled();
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
