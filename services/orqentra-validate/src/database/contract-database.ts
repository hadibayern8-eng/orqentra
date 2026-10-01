import { Pool } from 'pg';
import { VALIDATE_DATABASE_ROLE, ValidateDatabaseConfig, ValidateStartupError } from '../config/validate-env';

/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E3 — the connector-contract pool and the startup posture check.
 *
 * <h3>The pool</h3>
 * A direct login as orqentra_validate, nothing else. Validate processes one message per partition assignment at a
 * time, so at most 5 connections. Waits are bounded: at most 3 s to obtain a connection (`connectionTimeoutMillis`)
 * and a 3 s server-side `statement_timeout` on every statement. A lookup that exceeds either THROWS, so the record is
 * redelivered — it is never refused. An idle-connection error is swallowed with a fixed callback: pg would otherwise
 * crash the process on it, and its text can name the server.
 */
export const CONTRACT_POOL_LIMITS = Object.freeze({
  max: 5,
  connectionTimeoutMillis: 3000,
  statementTimeoutMillis: 3000,
  idleTimeoutMillis: 30_000,
});

export function createContractPool(database: ValidateDatabaseConfig, onIdleError: () => void = () => undefined): Pool {
  const pool = new Pool({
    host: database.host,
    port: database.port,
    database: database.database,
    user: database.user,
    password: database.password,
    max: CONTRACT_POOL_LIMITS.max,
    connectionTimeoutMillis: CONTRACT_POOL_LIMITS.connectionTimeoutMillis,
    statement_timeout: CONTRACT_POOL_LIMITS.statementTimeoutMillis,
    idleTimeoutMillis: CONTRACT_POOL_LIMITS.idleTimeoutMillis,
    application_name: 'orqentra-validate',
  });
  pool.on('error', () => onIdleError());
  return pool;
}

/** The four columns the E1 grant script grants, and the only ones the posture may expose. */
export const APPROVED_CONNECTOR_COLUMNS = Object.freeze(['event_type_definitions', 'id', 'organization_id', 'source_system']);

/**
 * The one read-only catalog query the posture check runs. Exported so a test can pin it.
 *
 * It asks PostgreSQL for the EFFECTIVE privilege of the connected role by any route (direct, PUBLIC or membership),
 * exactly as the E1 grant script's own verification block does — the E1 contract is the authority, not a weaker
 * reading of it.
 */
export const CONTRACT_POSTURE_SQL = `
SELECT session_user::text AS session_user,
       current_user::text AS current_user,
       r.rolcanlogin, r.rolsuper, r.rolbypassrls, r.rolinherit, r.rolcreatedb, r.rolcreaterole, r.rolreplication,
       (SELECT count(*)::int FROM pg_auth_members m WHERE m.member = r.oid) AS memberships,
       (SELECT count(*)::int FROM pg_class c WHERE c.relowner = r.oid) AS owned_relations,
       (SELECT count(*)::int FROM pg_namespace n WHERE n.nspowner = r.oid) AS owned_schemas,
       (SELECT count(*)::int FROM pg_proc p WHERE p.proowner = r.oid) AS owned_functions,
       (SELECT count(*)::int FROM pg_database d WHERE d.datdba = r.oid AND d.datname = current_database()) AS owned_database,
       has_database_privilege(current_database(), 'CONNECT') AS can_connect,
       has_schema_privilege('public', 'USAGE') AS schema_usage,
       has_schema_privilege('public', 'CREATE') AS schema_create,
       (SELECT coalesce(string_agg(p, ',' ORDER BY p), '')
          FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER']) AS p
         WHERE has_table_privilege('public.connectors', p)) AS connector_table_privileges,
       (SELECT coalesce(string_agg(a.attname, ',' ORDER BY a.attname), '')
          FROM pg_attribute a
         WHERE a.attrelid = 'public.connectors'::regclass AND a.attnum > 0 AND NOT a.attisdropped
           AND has_column_privilege('public.connectors', a.attname, 'SELECT')) AS readable_connector_columns,
       (SELECT count(*)::int
          FROM pg_attribute a
         WHERE a.attrelid = 'public.connectors'::regclass AND a.attnum > 0 AND NOT a.attisdropped
           AND (has_column_privilege('public.connectors', a.attname, 'INSERT')
                OR has_column_privilege('public.connectors', a.attname, 'UPDATE')
                OR has_column_privilege('public.connectors', a.attname, 'REFERENCES'))) AS writable_connector_columns,
       (SELECT count(*)::int
          FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'f') AND c.relname <> 'connectors'
           AND (has_any_column_privilege(c.oid, 'SELECT') OR has_any_column_privilege(c.oid, 'INSERT')
                OR has_any_column_privilege(c.oid, 'UPDATE') OR has_any_column_privilege(c.oid, 'REFERENCES')
                OR has_table_privilege(c.oid, 'DELETE') OR has_table_privilege(c.oid, 'TRUNCATE')
                OR has_table_privilege(c.oid, 'TRIGGER'))) AS other_relation_privileges,
       (SELECT count(*)::int
          FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind = 'S'
           AND (has_sequence_privilege(c.oid, 'USAGE') OR has_sequence_privilege(c.oid, 'SELECT')
                OR has_sequence_privilege(c.oid, 'UPDATE'))) AS sequence_privileges,
       (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class
         WHERE oid = 'public.connectors'::regclass) AS connectors_rls_forced
  FROM pg_roles r
 WHERE r.rolname = current_user`;

/** The minimal query surface the check needs, so a test can drive it without a server. */
export interface PostureQueryable {
  query(text: string): Promise<{ rows: Array<Record<string, unknown>> }>;
}

/**
 * Refuses to start unless PostgreSQL ITSELF reports the approved E1 posture for this connection.
 *
 * Catalog and privilege inspection only. It never broadens, repairs or re-applies a grant. A refusal names the failed
 * PROPERTY, never a value, and the database's own error text is never surfaced.
 */
export async function assertContractDatabasePosture(db: PostureQueryable): Promise<void> {
  let row: Record<string, unknown> | undefined;
  try {
    ({ rows: [row] } = await db.query(CONTRACT_POSTURE_SQL));
  } catch {
    throw new ValidateStartupError('orqentra-validate could not verify its database posture (connection or query failed).');
  }
  if (!row) {
    throw new ValidateStartupError('orqentra-validate could not verify its database posture (no role row).');
  }

  const failures: string[] = [];
  if (row.session_user !== VALIDATE_DATABASE_ROLE) failures.push('session_user');
  if (row.current_user !== VALIDATE_DATABASE_ROLE) failures.push('current_user');
  if (row.rolcanlogin !== true) failures.push('LOGIN');
  if (row.rolsuper !== false) failures.push('NOSUPERUSER');
  if (row.rolbypassrls !== false) failures.push('NOBYPASSRLS');
  if (row.rolinherit !== false) failures.push('NOINHERIT');
  if (row.rolcreatedb !== false) failures.push('NOCREATEDB');
  if (row.rolcreaterole !== false) failures.push('NOCREATEROLE');
  if (row.rolreplication !== false) failures.push('NOREPLICATION');
  if (row.memberships !== 0) failures.push('no role memberships');
  if (row.owned_relations !== 0 || row.owned_schemas !== 0 || row.owned_functions !== 0 || row.owned_database !== 0) {
    failures.push('owns nothing');
  }
  if (row.can_connect !== true) failures.push('CONNECT on the database');
  if (row.schema_usage !== true) failures.push('USAGE on public');
  if (row.schema_create !== false) failures.push('no CREATE on public');
  if (row.connector_table_privileges !== '') failures.push('no table-level privilege on connectors');
  if (row.readable_connector_columns !== APPROVED_CONNECTOR_COLUMNS.join(',')) {
    failures.push('SELECT on exactly the four approved connectors columns');
  }
  if (row.writable_connector_columns !== 0) failures.push('no column write on connectors');
  if (row.other_relation_privileges !== 0) failures.push('no privilege on any other relation');
  if (row.sequence_privileges !== 0) failures.push('no sequence privilege');
  if (row.connectors_rls_forced !== true) failures.push('connectors RLS enabled and forced');

  if (failures.length > 0) {
    throw new ValidateStartupError(
      `orqentra-validate refuses its database connection; required posture not met: ${failures.join(', ')}.`,
    );
  }
}
