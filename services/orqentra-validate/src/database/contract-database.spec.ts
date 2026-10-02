import {
  APPROVED_CONNECTOR_COLUMNS,
  APPROVED_HISTORY_COLUMNS,
  assertContractDatabasePosture,
  CONTRACT_POOL_LIMITS,
  CONTRACT_POSTURE_SQL,
  createContractPool,
} from './contract-database';
import { ValidateStartupError } from '../config/validate-env';

/**
 * E3 / H1c-F5 — the startup posture check, against scripted catalog rows. That PostgreSQL really produces these rows
 * for the F5-granted role (and refuses V041, the old E1 grant and a drifted one) is proved in
 * event-type-enforcement.integration.spec.ts.
 */

const COMPLIANT: Record<string, unknown> = Object.freeze({
  session_user: 'orqentra_validate',
  current_user: 'orqentra_validate',
  rolcanlogin: true,
  rolsuper: false,
  rolbypassrls: false,
  rolinherit: false,
  rolcreatedb: false,
  rolcreaterole: false,
  rolreplication: false,
  memberships: 0,
  owned_relations: 0,
  owned_schemas: 0,
  owned_functions: 0,
  owned_database: 0,
  can_connect: true,
  schema_usage: true,
  schema_create: false,
  connector_table_privileges: '',
  readable_connector_columns: 'id,organization_id,source_system',
  writable_connector_columns: 0,
  history_present: true,
  history_table_privileges: '',
  readable_history_columns: 'connector_id,event_type_definitions,fence_generation,organization_id',
  writable_history_columns: 0,
  other_relation_privileges: 0,
  sequence_privileges: 0,
  connectors_rls_forced: true,
  history_rls_forced: true,
});

/** What a database WITHOUT V042 (V041) reports through the to_regclass guard. */
const V041: Record<string, unknown> = Object.freeze({
  history_present: false,
  history_table_privileges: '',
  readable_history_columns: '',
  writable_history_columns: 0,
  history_rls_forced: false,
});

/** The E1 grant applied to a V042 database: the current declaration still readable, no history column. */
const OLD_E1_GRANT: Record<string, unknown> = Object.freeze({
  readable_connector_columns: 'event_type_definitions,id,organization_id,source_system',
  readable_history_columns: '',
});

const db = (row: Record<string, unknown> | undefined) => ({
  queries: [] as string[],
  async query(text: string) {
    this.queries.push(text);
    return { rows: row === undefined ? [] : [row] };
  },
});

const refusalOf = async (row: Record<string, unknown>) =>
  assertContractDatabasePosture(db(row)).then(() => undefined, (e: unknown) => e as Error);

describe('assertContractDatabasePosture', () => {
  it('accepts exactly the F5 posture, with one read-only catalog query', async () => {
    const q = db(COMPLIANT);
    await expect(assertContractDatabasePosture(q)).resolves.toBeUndefined();
    expect(q.queries).toEqual([CONTRACT_POSTURE_SQL]);
    // One SELECT statement; privilege NAMES appear only as quoted arguments to has_*_privilege.
    expect(CONTRACT_POSTURE_SQL.trim()).toMatch(/^SELECT\b/);
    expect(CONTRACT_POSTURE_SQL).not.toContain(';');
    expect(CONTRACT_POSTURE_SQL.replace(/'[^']*'/g, "''")).not.toMatch(/\b(INSERT|UPDATE|DELETE|TRUNCATE|GRANT|REVOKE|ALTER|CREATE|SET)\b/i);
  });

  it('the approved columns are exactly the F5 grant: three connectors columns, four history columns', () => {
    expect([...APPROVED_CONNECTOR_COLUMNS]).toEqual(['id', 'organization_id', 'source_system']);
    expect([...APPROVED_HISTORY_COLUMNS]).toEqual(['connector_id', 'event_type_definitions', 'fence_generation', 'organization_id']);
    // The obsolete current-declaration authority and the current generation are NOT approved.
    expect(APPROVED_CONNECTOR_COLUMNS).not.toContain('event_type_definitions');
    expect(APPROVED_CONNECTOR_COLUMNS).not.toContain('event_type_fence_generation');
    expect(APPROVED_HISTORY_COLUMNS).not.toContain('declaration_sha256');
  });

  it('resolves the history table with to_regclass, so V041 answers a closed property instead of failing the query', () => {
    expect(CONTRACT_POSTURE_SQL).toContain("to_regclass('public.connector_event_type_declaration_generations')");
    expect(CONTRACT_POSTURE_SQL).not.toContain("'public.connector_event_type_declaration_generations'::regclass");
    // Every OTHER relation is checked; the history table is excluded by oid in a NULL-safe way.
    expect(CONTRACT_POSTURE_SQL).toContain('c.oid IS DISTINCT FROM h.oid');
  });

  it('refuses a V041 database (no declaration history), naming the property', async () => {
    const error = await refusalOf({ ...COMPLIANT, ...V041 });
    expect(error).toBeInstanceOf(ValidateStartupError);
    expect(error!.message).toContain('declaration history table present (V042)');
    expect(error!.message).toContain('SELECT on exactly the four approved declaration history columns');
  });

  it('refuses the OLD E1 grant on a V042 database (current declaration readable, no history)', async () => {
    const error = await refusalOf({ ...COMPLIANT, ...OLD_E1_GRANT });
    expect(error!.message).toBe(
      'orqentra-validate refuses its database connection; required posture not met: ' +
        'SELECT on exactly the three approved connectors columns, ' +
        'SELECT on exactly the four approved declaration history columns.',
    );
  });

  it.each<[string, Record<string, unknown>, string]>([
    ['session_user is the owner', { session_user: 'orqentra_dev' }, 'session_user'],
    ['current_user switched (SET ROLE)', { current_user: 'orqentra_dev' }, 'current_user'],
    ['NOLOGIN', { rolcanlogin: false }, 'LOGIN'],
    ['SUPERUSER', { rolsuper: true }, 'NOSUPERUSER'],
    ['BYPASSRLS', { rolbypassrls: true }, 'NOBYPASSRLS'],
    ['INHERIT', { rolinherit: true }, 'NOINHERIT'],
    ['CREATEDB', { rolcreatedb: true }, 'NOCREATEDB'],
    ['CREATEROLE', { rolcreaterole: true }, 'NOCREATEROLE'],
    ['REPLICATION', { rolreplication: true }, 'NOREPLICATION'],
    ['a role membership', { memberships: 1 }, 'no role memberships'],
    ['owns a relation', { owned_relations: 1 }, 'owns nothing'],
    ['owns a schema', { owned_schemas: 1 }, 'owns nothing'],
    ['owns a function', { owned_functions: 1 }, 'owns nothing'],
    ['owns the database', { owned_database: 1 }, 'owns nothing'],
    ['no CONNECT', { can_connect: false }, 'CONNECT on the database'],
    ['no USAGE on public', { schema_usage: false }, 'USAGE on public'],
    ['CREATE on public', { schema_create: true }, 'no CREATE on public'],
    ['table-level SELECT on connectors', { connector_table_privileges: 'SELECT' }, 'no table-level privilege on connectors'],
    ['table-level UPDATE on connectors', { connector_table_privileges: 'UPDATE' }, 'no table-level privilege on connectors'],
    ['a fourth readable column (credential_ref)', { readable_connector_columns: 'credential_ref,id,organization_id,source_system' }, 'SELECT on exactly the three approved connectors columns'],
    ['the obsolete current declaration still readable', { readable_connector_columns: 'event_type_definitions,id,organization_id,source_system' }, 'SELECT on exactly the three approved connectors columns'],
    ['the current fence generation readable', { readable_connector_columns: 'event_type_fence_generation,id,organization_id,source_system' }, 'SELECT on exactly the three approved connectors columns'],
    ['a missing approved column', { readable_connector_columns: 'id,organization_id' }, 'SELECT on exactly the three approved connectors columns'],
    ['no readable column', { readable_connector_columns: '' }, 'SELECT on exactly the three approved connectors columns'],
    ['a writable connectors column', { writable_connector_columns: 1 }, 'no column write on connectors'],
    ['the history table missing', { history_present: false }, 'declaration history table present (V042)'],
    ['table-level SELECT on the history', { history_table_privileges: 'SELECT' }, 'no table-level privilege on the declaration history'],
    ['table-level INSERT on the history', { history_table_privileges: 'INSERT' }, 'no table-level privilege on the declaration history'],
    ['the history hash readable', { readable_history_columns: 'connector_id,declaration_sha256,event_type_definitions,fence_generation,organization_id' }, 'SELECT on exactly the four approved declaration history columns'],
    ['a history timestamp readable', { readable_history_columns: 'connector_id,event_type_definitions,fence_generation,organization_id,superseded_at' }, 'SELECT on exactly the four approved declaration history columns'],
    ['a missing history column', { readable_history_columns: 'connector_id,fence_generation,organization_id' }, 'SELECT on exactly the four approved declaration history columns'],
    ['no history column', { readable_history_columns: '' }, 'SELECT on exactly the four approved declaration history columns'],
    ['a writable history column', { writable_history_columns: 1 }, 'no column write on the declaration history'],
    ['history RLS not forced', { history_rls_forced: false }, 'declaration history RLS enabled and forced'],
    ['a privilege on another relation', { other_relation_privileges: 1 }, 'no privilege on any other relation'],
    ['a sequence privilege', { sequence_privileges: 1 }, 'no sequence privilege'],
    ['connectors RLS not forced', { connectors_rls_forced: false }, 'connectors RLS enabled and forced'],
    ['a value of the wrong type (string "false")', { rolsuper: 'false' }, 'NOSUPERUSER'],
  ])('refuses %s, naming the property', async (_l, override, property) => {
    const error = await refusalOf({ ...COMPLIANT, ...override });
    expect(error).toBeInstanceOf(ValidateStartupError);
    expect(error!.message).toContain('required posture not met: ');
    expect(error!.message).toContain(property);
  });

  it('names every failed property at once', async () => {
    const error = await refusalOf({ ...COMPLIANT, rolsuper: true, rolbypassrls: true, memberships: 2 });
    expect(error!.message).toBe(
      'orqentra-validate refuses its database connection; required posture not met: NOSUPERUSER, NOBYPASSRLS, no role memberships.',
    );
  });

  it('no role row → refused', async () => {
    await expect(assertContractDatabasePosture(db(undefined))).rejects.toThrow('(no role row)');
  });

  it('a failed query → a fixed refusal; the driver text never surfaces', async () => {
    const failing = { query: async () => { throw new Error('CANARY password=hunter2 host=db.internal'); } };
    const error = await assertContractDatabasePosture(failing).then(() => undefined, (e: unknown) => e as Error);
    expect(error).toBeInstanceOf(ValidateStartupError);
    expect(error!.message).toBe('orqentra-validate could not verify its database posture (connection or query failed).');
    expect(String(error!.stack)).not.toContain('CANARY');
  });
});

describe('createContractPool', () => {
  it('uses the approved limits and the literal role, and swallows idle errors through a fixed callback', async () => {
    expect(CONTRACT_POOL_LIMITS).toEqual({ max: 5, connectionTimeoutMillis: 3000, statementTimeoutMillis: 3000, idleTimeoutMillis: 30_000 });
    const onIdle = jest.fn();
    const pool = createContractPool(
      { host: '127.0.0.1', port: 1, database: 'x_test', user: 'orqentra_validate', password: 'p' },
      onIdle,
    );
    const options = (pool as unknown as { options: Record<string, unknown> }).options;
    expect(options).toMatchObject({
      max: 5,
      connectionTimeoutMillis: 3000,
      statement_timeout: 3000,
      idleTimeoutMillis: 30_000,
      user: 'orqentra_validate',
      application_name: 'orqentra-validate',
    });
    pool.emit('error', new Error('CANARY idle'));
    expect(onIdle).toHaveBeenCalledWith();
    await pool.end();
  });
});
