import {
  APPROVED_CONNECTOR_COLUMNS,
  assertContractDatabasePosture,
  CONTRACT_POOL_LIMITS,
  CONTRACT_POSTURE_SQL,
  createContractPool,
} from './contract-database';
import { ValidateStartupError } from '../config/validate-env';

/**
 * E3 — the startup posture check, against scripted catalog rows. That PostgreSQL really produces these rows for the
 * E1-granted role (and refuses a drifted one) is proved in event-type-enforcement.integration.spec.ts.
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
  readable_connector_columns: 'event_type_definitions,id,organization_id,source_system',
  writable_connector_columns: 0,
  other_relation_privileges: 0,
  sequence_privileges: 0,
  connectors_rls_forced: true,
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
  it('accepts exactly the E1 posture, with one read-only catalog query', async () => {
    const q = db(COMPLIANT);
    await expect(assertContractDatabasePosture(q)).resolves.toBeUndefined();
    expect(q.queries).toEqual([CONTRACT_POSTURE_SQL]);
    // One SELECT statement; privilege NAMES appear only as quoted arguments to has_*_privilege.
    expect(CONTRACT_POSTURE_SQL.trim()).toMatch(/^SELECT\b/);
    expect(CONTRACT_POSTURE_SQL).not.toContain(';');
    expect(CONTRACT_POSTURE_SQL.replace(/'[^']*'/g, "''")).not.toMatch(/\b(INSERT|UPDATE|DELETE|TRUNCATE|GRANT|REVOKE|ALTER|CREATE|SET)\b/i);
  });

  it('the approved columns are exactly the E1 grant', () => {
    expect([...APPROVED_CONNECTOR_COLUMNS]).toEqual(['event_type_definitions', 'id', 'organization_id', 'source_system']);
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
    ['a fifth readable column (credential_ref)', { readable_connector_columns: 'credential_ref,event_type_definitions,id,organization_id,source_system' }, 'SELECT on exactly the four approved connectors columns'],
    ['a missing approved column', { readable_connector_columns: 'id,organization_id,source_system' }, 'SELECT on exactly the four approved connectors columns'],
    ['no readable column', { readable_connector_columns: '' }, 'SELECT on exactly the four approved connectors columns'],
    ['a writable connectors column', { writable_connector_columns: 1 }, 'no column write on connectors'],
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
