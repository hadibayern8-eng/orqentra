import { IngestStartupError } from '../config/ingest-env';
import { assertBindingDatabasePosture, BINDING_POOL_LIMITS, createBindingPool, POSTURE_SQL } from './binding-database';

/**
 * ITEM 12, S5a — the startup posture check's DECISIONS, over scripted catalog rows. The same check against
 * real PostgreSQL — the approved role and real defective roles — runs in the disposable harness.
 */

const approved = {
  session_user: 'orqentra_ingest', current_user: 'orqentra_ingest',
  rolcanlogin: true, rolsuper: false, rolbypassrls: false, rolinherit: false,
  rolcreatedb: false, rolcreaterole: false, rolreplication: false,
  memberships: 0, owned_relations: 0, owned_schemas: 0, owned_functions: 0,
  can_select: true, can_insert: false, can_update: false, can_delete: false, can_truncate: false,
};

const db = (row: Record<string, unknown> | undefined) => ({
  queries: [] as string[],
  async query(text: string) {
    this.queries.push(text);
    return { rows: row ? [row] : [] };
  },
});

describe('assertBindingDatabasePosture', () => {
  it('accepts the approved least-privilege direct login, with ONE read-only catalog query', async () => {
    const conn = db(approved);
    await expect(assertBindingDatabasePosture(conn)).resolves.toBeUndefined();
    expect(conn.queries).toEqual([POSTURE_SQL]);
    // Outside string literals (the privilege NAMES passed to has_table_privilege) there is no write verb.
    const code = POSTURE_SQL.replace(/'[^']*'/g, "''");
    expect(code).toMatch(/^\s*SELECT\b/);
    expect(code).not.toMatch(/\b(INSERT|UPDATE|DELETE|TRUNCATE|GRANT|ALTER|CREATE|SET)\b(?!_)/i);
  });

  it.each([
    ['a different session user (SET ROLE from a privileged login)', { session_user: 'orqentra_dev' }, 'session_user'],
    ['a different current user', { current_user: 'orqentra_api' }, 'current_user'],
    ['NOLOGIN', { rolcanlogin: false }, 'LOGIN'],
    ['SUPERUSER', { rolsuper: true }, 'NOSUPERUSER'],
    ['BYPASSRLS', { rolbypassrls: true }, 'NOBYPASSRLS'],
    ['INHERIT', { rolinherit: true }, 'NOINHERIT'],
    ['CREATEDB', { rolcreatedb: true }, 'NOCREATEDB'],
    ['CREATEROLE', { rolcreaterole: true }, 'NOCREATEROLE'],
    ['REPLICATION', { rolreplication: true }, 'NOREPLICATION'],
    ['a membership', { memberships: 1 }, 'memberships'],
    ['an owned relation', { owned_relations: 1 }, 'owns nothing'],
    ['an owned schema', { owned_schemas: 1 }, 'owns nothing'],
    ['an owned function', { owned_functions: 2 }, 'owns nothing'],
    ['no SELECT on connectors', { can_select: false }, 'SELECT on connectors'],
    ['INSERT on connectors', { can_insert: true }, 'no write on connectors'],
    ['UPDATE on connectors', { can_update: true }, 'no write on connectors'],
    ['DELETE on connectors', { can_delete: true }, 'no write on connectors'],
    ['TRUNCATE on connectors', { can_truncate: true }, 'no write on connectors'],
  ])('refuses %s', async (_label, overrides, named) => {
    const error = await assertBindingDatabasePosture(db({ ...approved, ...overrides })).catch((e: unknown) => e);
    expect(error).toBeInstanceOf(IngestStartupError);
    expect((error as Error).message).toContain(named);
  });

  it('refuses when no role row is returned', async () => {
    await expect(assertBindingDatabasePosture(db(undefined))).rejects.toBeInstanceOf(IngestStartupError);
  });

  it('refuses a failing query without echoing the database text', async () => {
    const error = await assertBindingDatabasePosture({
      query: async () => { throw new Error('FATAL: CANARYserver host=10.0.0.1'); },
    }).then(() => undefined, (e: unknown) => e as Error);
    expect(error).toBeInstanceOf(IngestStartupError);
    expect(`${error?.message}${error?.stack}`).not.toContain('CANARYserver');
  });
});

describe('createBindingPool', () => {
  it('bounds connection wait, statement time and pool size, as a direct login', async () => {
    const pool = createBindingPool({ host: '127.0.0.1', port: 1, database: 'd', user: 'orqentra_ingest', password: 'p' });
    const options = (pool as unknown as { options: Record<string, unknown> }).options;
    expect(options.user).toBe('orqentra_ingest');
    expect(options.max).toBe(BINDING_POOL_LIMITS.max);
    expect(options.connectionTimeoutMillis).toBe(3000);
    expect(options.statement_timeout).toBe(3000);
    expect(pool.listenerCount('error')).toBe(1);
    await pool.end();
  });
});
