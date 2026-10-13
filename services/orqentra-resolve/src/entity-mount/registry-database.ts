import { Pool } from 'pg';
import { RESOLVE_DATABASE_ROLE, ResolveDatabaseConfig, ResolveStartupError } from '../config/resolve-env';

/**
 * BUILD ORDER STEP 13, S13-4 — the entity-registry pool and its startup verification. Created ONLY when the persistent
 * registry is explicitly enabled (bootstrap.ts); the disabled default never constructs a pool.
 *
 * <h3>The pool</h3>
 * A direct login as orqentra_resolve, nothing else. Bounded: at most 5 connections, 3 s to obtain one, a 5 s
 * server-side statement_timeout. A wait that exceeds either THROWS, so the record is redelivered — never resolved by
 * the legacy path. An idle-connection error is swallowed with a fixed callback (pg would otherwise crash the process
 * on it, and its text can name the server).
 */
export const REGISTRY_POOL_LIMITS = Object.freeze({
  max: 5,
  connectionTimeoutMillis: 3000,
  statementTimeoutMillis: 5000,
  idleTimeoutMillis: 30_000,
});

export function createRegistryPool(database: ResolveDatabaseConfig, onIdleError: () => void = () => undefined): Pool {
  const pool = new Pool({
    host: database.host,
    port: database.port,
    database: database.database,
    user: database.user,
    password: database.password,
    max: REGISTRY_POOL_LIMITS.max,
    connectionTimeoutMillis: REGISTRY_POOL_LIMITS.connectionTimeoutMillis,
    statement_timeout: REGISTRY_POOL_LIMITS.statementTimeoutMillis,
    idleTimeoutMillis: REGISTRY_POOL_LIMITS.idleTimeoutMillis,
    application_name: 'orqentra-resolve',
  });
  pool.on('error', () => onIdleError());
  return pool;
}

/**
 * The RESOLVER COLUMN MATRIX the S13-2 grant script grants (`orqentra_resolve_grants.sql`, pinned equal by
 * registry-database.spec.ts) as `table.privilege:sorted,columns`. The role's EFFECTIVE column privileges must equal it
 * exactly — no more (overbroad drift) and no less (V044 / V045 or the grants not applied). S12-G3 added the read-only
 * graph route: SELECT on organization_graph_routing (organization_id, effective_engine, routing_state), nothing else.
 */
export const RESOLVER_COLUMN_MATRIX = Object.freeze([
  'entity_aliases.INSERT:canonical_id,confidence_score,connector_id,founding_canonical_id,id,link_method,organization_id,source_id,source_model,source_system,subject_evidence_digest',
  'entity_aliases.SELECT:canonical_id,connector_id,id,organization_id,source_id,source_model,subject_evidence_digest',
  'entity_aliases.UPDATE:subject_evidence_digest',
  'entity_canonical.INSERT:id,name,name_key,organization_id,type',
  'entity_canonical.SELECT:id,merged_into_id,name,name_key,organization_id,status,type',
  'entity_merge_proposals.INSERT:confidence_score,evidence_fingerprint,evidence_type,organization_id,origin,proposed_by,source_entity_id,subject_alias_id,target_entity_id',
  'entity_merge_proposals.SELECT:evidence_fingerprint,id,organization_id,source_entity_id,status,subject_alias_id,target_entity_id',
  'entity_merge_proposals.UPDATE:status,superseded_at,superseded_reason',
  'organization_graph_routing.SELECT:effective_engine,organization_id,routing_state',
]);

/** The fourteen columns V044 adds — all must exist (a V043 database has none of them). */
export const V044_COLUMNS = Object.freeze([
  'entity_canonical.name_key', 'entity_canonical.status', 'entity_canonical.merged_into_id',
  'entity_aliases.connector_id', 'entity_aliases.source_model', 'entity_aliases.founding_canonical_id',
  'entity_aliases.link_method', 'entity_aliases.subject_evidence_digest',
  'entity_merge_proposals.subject_alias_id', 'entity_merge_proposals.evidence_type',
  'entity_merge_proposals.evidence_fingerprint', 'entity_merge_proposals.origin',
  'entity_merge_proposals.superseded_at', 'entity_merge_proposals.superseded_reason',
]);

/** The V044 indexes the core relies on: the trigram candidate index and U1 / U2 / U3. */
export const V044_INDEXES = Object.freeze([
  'entity_canonical_name_key_trgm_idx',
  'entity_merge_proposals_evidence_key',
  'entity_merge_proposals_pending_alias_key',
  'entity_merge_proposals_pending_pair_key',
]);

/**
 * The one read-only catalog query the startup check runs. Exported so a test pins it.
 *
 * S12-G3: the same query proves the V045 routing authority — organization_graph_routing is one of the tables whose
 * column privileges must equal the matrix, it must FORCE row level security, and both V045 triggers (the SECURITY
 * INVOKER route guard and the organization-creation route trigger) must be present.
 *
 * Catalog and privilege inspection only — every relation it names is a catalog the least-privilege role can read.
 * It deliberately does NOT read flyway_schema_history: the S13-2 grant design gives orqentra_resolve no privilege
 * outside the three entity tables, so the frozen V044 contract is proved from what V044 itself creates (columns, the
 * alias identity key, U1 / U2 / U3, the trigram index, the invoker transition guard, pg_trgm, FORCE RLS). A V043-only
 * database fails every one of those properties.
 */
export const REGISTRY_POSTURE_SQL = `
WITH entity_tables(t) AS (VALUES ('entity_canonical'), ('entity_aliases'), ('entity_merge_proposals'),
                               ('organization_graph_routing')),
     privs(p) AS (VALUES ('SELECT'), ('INSERT'), ('UPDATE'))
SELECT session_user::text AS session_user,
       current_user::text AS current_user,
       r.rolcanlogin, r.rolsuper, r.rolbypassrls, r.rolinherit, r.rolcreatedb, r.rolcreaterole, r.rolreplication,
       (SELECT count(*)::int FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid) AS memberships,
       has_schema_privilege('public', 'CREATE') AS schema_create,
       (SELECT coalesce(string_agg(x, ';' ORDER BY x COLLATE "C"), '') FROM (
          SELECT et.t || '.' || pr.p || ':' || string_agg(a.attname::text, ',' ORDER BY a.attname::text COLLATE "C") AS x
            FROM entity_tables et CROSS JOIN privs pr
            JOIN pg_attribute a ON a.attrelid = to_regclass('public.' || et.t) AND a.attnum > 0 AND NOT a.attisdropped
           WHERE has_column_privilege(a.attrelid, a.attnum, pr.p)
           GROUP BY et.t, pr.p) s) AS column_privileges,
       (SELECT count(*)::int FROM entity_tables et,
               (VALUES ('DELETE'), ('TRUNCATE'), ('TRIGGER'), ('REFERENCES')) AS d(p)
         WHERE to_regclass('public.' || et.t) IS NOT NULL AND has_table_privilege(to_regclass('public.' || et.t), d.p))
         AS destructive_privileges,
       (SELECT count(*)::int
          FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
           AND c.relname NOT IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals',
                                 'organization_graph_routing')
           AND (has_any_column_privilege(c.oid, 'SELECT') OR has_any_column_privilege(c.oid, 'INSERT')
                OR has_any_column_privilege(c.oid, 'UPDATE') OR has_table_privilege(c.oid, 'DELETE')
                OR has_table_privilege(c.oid, 'TRUNCATE'))) AS other_relation_privileges,
       (SELECT count(*)::int FROM unnest($1::text[]) AS col(qualified)
         WHERE EXISTS (SELECT 1 FROM pg_attribute a
                        WHERE a.attrelid = to_regclass('public.' || split_part(col.qualified, '.', 1))
                          AND a.attname = split_part(col.qualified, '.', 2) AND a.attnum > 0 AND NOT a.attisdropped))
         AS v044_columns,
       EXISTS (SELECT 1 FROM pg_constraint
                WHERE conname = 'entity_aliases_source_identity_key' AND contype = 'u'
                  AND conrelid = to_regclass('public.entity_aliases')) AS alias_identity_key,
       (SELECT count(*)::int FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
         WHERE n.nspname = 'public' AND c.relkind = 'i' AND c.relname = ANY($2::text[])) AS v044_indexes,
       EXISTS (SELECT 1 FROM pg_trigger tg JOIN pg_proc p ON p.oid = tg.tgfoid
                WHERE tg.tgrelid = to_regclass('public.entity_merge_proposals') AND NOT tg.tgisinternal
                  AND tg.tgname = 'entity_merge_proposal_guard_transition' AND NOT p.prosecdef) AS transition_guard,
       EXISTS (SELECT 1 FROM pg_extension e WHERE e.extname = 'pg_trgm') AS pg_trgm,
       (EXISTS (SELECT 1 FROM pg_trigger tg JOIN pg_proc p ON p.oid = tg.tgfoid
                 WHERE tg.tgrelid = to_regclass('public.organization_graph_routing') AND NOT tg.tgisinternal
                   AND tg.tgname = 'organization_graph_routing_guard' AND NOT p.prosecdef)
        AND EXISTS (SELECT 1 FROM pg_trigger tg JOIN pg_proc p ON p.oid = tg.tgfoid
                     WHERE tg.tgrelid = to_regclass('public.organizations') AND NOT tg.tgisinternal
                       AND tg.tgname = 'organization_graph_routing_establish' AND NOT p.prosecdef)) AS routing_authority,
       (SELECT count(*)::int FROM entity_tables et JOIN pg_class c ON c.oid = to_regclass('public.' || et.t)
         WHERE c.relrowsecurity AND c.relforcerowsecurity) AS rls_forced_tables
  FROM pg_roles r
 WHERE r.rolname = current_user`;

/** The minimal query surface the check needs, so a test can drive it without a server. */
export interface PostureQueryable {
  query(text: string, values?: unknown[]): Promise<{ rows: Array<Record<string, unknown>> }>;
}

/**
 * Refuses to start unless PostgreSQL ITSELF reports the approved orqentra_resolve posture and the frozen V044 contract
 * for this connection. Never broadens, repairs, migrates or grants anything — the resolver never runs Flyway. A
 * refusal names the failed PROPERTY, never a value; the database's own error text is never surfaced.
 */
export async function assertRegistryDatabasePosture(db: PostureQueryable): Promise<void> {
  let row: Record<string, unknown> | undefined;
  try {
    ({ rows: [row] } = await db.query(REGISTRY_POSTURE_SQL, [[...V044_COLUMNS], [...V044_INDEXES]]));
  } catch {
    throw new ResolveStartupError('orqentra-resolve could not verify its entity-registry database (connection or query failed).');
  }
  if (!row) throw new ResolveStartupError('orqentra-resolve could not verify its entity-registry database (no role row).');

  const failures: string[] = [];
  if (row.session_user !== RESOLVE_DATABASE_ROLE) failures.push('session_user');
  if (row.current_user !== RESOLVE_DATABASE_ROLE) failures.push('current_user');
  if (row.rolcanlogin !== true) failures.push('LOGIN');
  if (row.rolsuper !== false) failures.push('NOSUPERUSER');
  if (row.rolbypassrls !== false) failures.push('NOBYPASSRLS');
  if (row.rolinherit !== false) failures.push('NOINHERIT');
  if (row.rolcreatedb !== false) failures.push('NOCREATEDB');
  if (row.rolcreaterole !== false) failures.push('NOCREATEROLE');
  if (row.rolreplication !== false) failures.push('NOREPLICATION');
  if (row.memberships !== 0) failures.push('no role memberships');
  if (row.schema_create !== false) failures.push('no CREATE on public');
  if (row.column_privileges !== RESOLVER_COLUMN_MATRIX.join(';')) failures.push('exactly the S13-2 resolver column matrix');
  if (row.destructive_privileges !== 0) failures.push('no DELETE / TRUNCATE / TRIGGER / REFERENCES on the entity tables');
  if (row.other_relation_privileges !== 0) failures.push('no privilege on any other relation');
  if (row.v044_columns !== V044_COLUMNS.length) failures.push('V044 entity columns present');
  if (row.alias_identity_key !== true) failures.push('V044 alias identity key present');
  if (row.v044_indexes !== V044_INDEXES.length) failures.push('V044 candidate and U1 / U2 / U3 indexes present');
  if (row.transition_guard !== true) failures.push('V044 SECURITY INVOKER transition guard present');
  if (row.pg_trgm !== true) failures.push('pg_trgm present');
  if (row.routing_authority !== true) failures.push('V045 graph routing authority present');
  if (row.rls_forced_tables !== 4) failures.push('RLS enabled and forced on the three entity tables and the graph route');

  if (failures.length > 0) {
    throw new ResolveStartupError(
      `orqentra-resolve refuses its entity-registry database; required posture not met: ${failures.join(', ')}.`,
    );
  }
}
