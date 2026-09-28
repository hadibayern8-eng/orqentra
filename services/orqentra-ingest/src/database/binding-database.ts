import { Pool } from 'pg';
import { INGEST_DATABASE_ROLE, IngestDatabaseConfig, IngestStartupError } from '../config/ingest-env';

/**
 * ITEM 12, S5a — the S3b binding pool and the startup posture check.
 *
 * <h3>The pool</h3>
 * A direct login as orqentra_ingest, nothing else. Its waits are bounded so a binding fits well inside the
 * dispatcher's 15-second deadline: at most 3 s to obtain a connection (pg `connectionTimeoutMillis`) and a
 * 3 s server-side `statement_timeout` on every statement, including the tenant set_config and the
 * connector SELECT. At most 10 connections. An idle-connection error is swallowed with a fixed message —
 * pg would otherwise crash the process on it, and its text can name the server.
 */
export const BINDING_POOL_LIMITS = Object.freeze({
  max: 10,
  connectionTimeoutMillis: 3000,
  statementTimeoutMillis: 3000,
  idleTimeoutMillis: 30_000,
});

export function createBindingPool(
  database: IngestDatabaseConfig,
  onIdleError: () => void = () => undefined,
): Pool {
  const pool = new Pool({
    host: database.host,
    port: database.port,
    database: database.database,
    user: database.user,
    password: database.password,
    max: BINDING_POOL_LIMITS.max,
    connectionTimeoutMillis: BINDING_POOL_LIMITS.connectionTimeoutMillis,
    statement_timeout: BINDING_POOL_LIMITS.statementTimeoutMillis,
    idleTimeoutMillis: BINDING_POOL_LIMITS.idleTimeoutMillis,
    application_name: 'orqentra-ingest',
  });
  pool.on('error', () => onIdleError());
  return pool;
}

/** The one read-only catalog query the posture check runs. Exported so a test can pin it. */
export const POSTURE_SQL = `
SELECT session_user::text                       AS session_user,
       current_user::text                       AS current_user,
       r.rolcanlogin, r.rolsuper, r.rolbypassrls, r.rolinherit,
       r.rolcreatedb, r.rolcreaterole, r.rolreplication,
       (SELECT count(*)::int FROM pg_auth_members m WHERE m.member = r.oid)   AS memberships,
       (SELECT count(*)::int FROM pg_class c      WHERE c.relowner = r.oid)   AS owned_relations,
       (SELECT count(*)::int FROM pg_namespace n  WHERE n.nspowner = r.oid)   AS owned_schemas,
       (SELECT count(*)::int FROM pg_proc p       WHERE p.proowner = r.oid)   AS owned_functions,
       has_table_privilege('public.connectors', 'SELECT')   AS can_select,
       has_table_privilege('public.connectors', 'INSERT')   AS can_insert,
       has_table_privilege('public.connectors', 'UPDATE')   AS can_update,
       has_table_privilege('public.connectors', 'DELETE')   AS can_delete,
       has_table_privilege('public.connectors', 'TRUNCATE') AS can_truncate
  FROM pg_roles r
 WHERE r.rolname = current_user`;

/** The minimal query surface the check needs, so a test can drive it without a server. */
export interface PostureQueryable {
  query(text: string): Promise<{ rows: Array<Record<string, unknown>> }>;
}

/**
 * Refuses to start unless PostgreSQL ITSELF reports the approved S2 posture for this connection.
 *
 * Catalog and privilege inspection only — nothing destructive runs at startup; the executed-denial proofs
 * live in the disposable harness. It does not broaden or re-apply grants; it only refuses a connection that
 * is not the least-privilege direct login S2 defines. A refusal names the failed property, never a value,
 * and the database's own error text is never surfaced.
 */
export async function assertBindingDatabasePosture(db: PostureQueryable): Promise<void> {
  let row: Record<string, unknown> | undefined;
  try {
    ({ rows: [row] } = await db.query(POSTURE_SQL));
  } catch {
    throw new IngestStartupError('orqentra-ingest could not verify its database posture (connection or query failed).');
  }
  if (!row) {
    throw new IngestStartupError('orqentra-ingest could not verify its database posture (no role row).');
  }

  const failures: string[] = [];
  if (row.session_user !== INGEST_DATABASE_ROLE) failures.push('session_user');
  if (row.current_user !== INGEST_DATABASE_ROLE) failures.push('current_user');
  if (row.rolcanlogin !== true) failures.push('LOGIN');
  if (row.rolsuper !== false) failures.push('NOSUPERUSER');
  if (row.rolbypassrls !== false) failures.push('NOBYPASSRLS');
  if (row.rolinherit !== false) failures.push('NOINHERIT');
  if (row.rolcreatedb !== false) failures.push('NOCREATEDB');
  if (row.rolcreaterole !== false) failures.push('NOCREATEROLE');
  if (row.rolreplication !== false) failures.push('NOREPLICATION');
  if (row.memberships !== 0) failures.push('no role memberships');
  if (row.owned_relations !== 0 || row.owned_schemas !== 0 || row.owned_functions !== 0) {
    failures.push('owns nothing');
  }
  if (row.can_select !== true) failures.push('SELECT on connectors');
  if (row.can_insert !== false || row.can_update !== false || row.can_delete !== false || row.can_truncate !== false) {
    failures.push('no write on connectors');
  }

  if (failures.length > 0) {
    throw new IngestStartupError(
      `orqentra-ingest refuses its database connection; required posture not met: ${failures.join(', ')}.`,
    );
  }
}
