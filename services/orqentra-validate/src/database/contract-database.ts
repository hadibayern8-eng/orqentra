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


/**
 * The three connectors columns the F5 grant script grants, and the only ones the posture may expose. Since H1c-F5 the
 * declaration is read from the generation history, so the E1 `event_type_definitions` grant is GONE: a role that can
 * still read the connector's current declaration is refused.
 */
export const APPROVED_CONNECTOR_COLUMNS = Object.freeze(['id', 'organization_id', 'source_system']);

/** The history table the generation-bound lookup reads (V042). */
export const DECLARATION_HISTORY_TABLE = 'public.connector_event_type_declaration_generations';

/**
 * The four history columns the F5 grant script grants, and the only ones the posture may expose — never the hash, the
 * timestamps or any future column.
 */
export const APPROVED_HISTORY_COLUMNS = Object.freeze([
  'connector_id',
  'event_type_definitions',
  'fence_generation',
  'organization_id',
]);

/**
 * The one read-only catalog query the posture check runs. Exported so a test can pin it.
 *
 * It asks PostgreSQL for the EFFECTIVE privilege of the connected role by any route (direct, PUBLIC or membership),
 * exactly as the F5 grant script's own verification block does — the grant contract is the authority, not a weaker
 * reading of it. The history table is resolved with to_regclass, so a database WITHOUT V042 answers "history absent"
 * as a closed property instead of failing the query.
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
       h.oid IS NOT NULL AS history_present,
       (SELECT coalesce(string_agg(p, ',' ORDER BY p), '')
          FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER']) AS p
         WHERE has_table_privilege(h.oid, p)) AS history_table_privileges,
       (SELECT coalesce(string_agg(a.attname, ',' ORDER BY a.attname), '')
          FROM pg_attribute a
         WHERE a.attrelid = h.oid AND a.attnum > 0 AND NOT a.attisdropped
           AND has_column_privilege(h.oid, a.attnum, 'SELECT')) AS readable_history_columns,
       (SELECT count(*)::int
          FROM pg_attribute a
         WHERE a.attrelid = h.oid AND a.attnum > 0 AND NOT a.attisdropped
           AND (has_column_privilege(h.oid, a.attnum, 'INSERT')
                OR has_column_privilege(h.oid, a.attnum, 'UPDATE')
                OR has_column_privilege(h.oid, a.attnum, 'REFERENCES'))) AS writable_history_columns,
       (SELECT count(*)::int
          FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
           AND c.oid <> 'public.connectors'::regclass AND c.oid IS DISTINCT FROM h.oid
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
         WHERE oid = 'public.connectors'::regclass) AS connectors_rls_forced,
       coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = h.oid), false) AS history_rls_forced
  FROM pg_roles r,
       (SELECT to_regclass('${DECLARATION_HISTORY_TABLE}') AS oid) h
 WHERE r.rolname = current_user`;

/** The minimal query surface the check needs, so a test can drive it without a server. */
export interface PostureQueryable {
  query(text: string): Promise<{ rows: Array<Record<string, unknown>> }>;
}

/**
 * Refuses to start unless PostgreSQL ITSELF reports the approved F5 posture for this connection — the E1 role
 * attributes, plus exactly the generation-bound read authority (H1c-F5). A database without V042, the old E1 grant
 * (current declaration readable, no history), an overbroad or table-level grant, or a missing history column all fail.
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
    failures.push('SELECT on exactly the three approved connectors columns');
  }
  if (row.writable_connector_columns !== 0) failures.push('no column write on connectors');
  if (row.history_present !== true) failures.push('declaration history table present (V042)');
  if (row.history_table_privileges !== '') failures.push('no table-level privilege on the declaration history');
  if (row.readable_history_columns !== APPROVED_HISTORY_COLUMNS.join(',')) {
    failures.push('SELECT on exactly the four approved declaration history columns');
  }
  if (row.writable_history_columns !== 0) failures.push('no column write on the declaration history');
  if (row.other_relation_privileges !== 0) failures.push('no privilege on any other relation');
  if (row.sequence_privileges !== 0) failures.push('no sequence privilege');
  if (row.connectors_rls_forced !== true) failures.push('connectors RLS enabled and forced');
  if (row.history_rls_forced !== true) failures.push('declaration history RLS enabled and forced');

  if (failures.length > 0) {
    throw new ValidateStartupError(
      `orqentra-validate refuses its database connection; required posture not met: ${failures.join(', ')}.`,
    );
  }
}
