namespace OrqentraApi.Connectors.Scheduling;

/// <summary>
/// THE SCHEDULER DATABASE CONTRACT (Connector Scheduler Identity, SI-3) — every server-owned constant the scheduler's
/// dedicated identity uses, in one place, in the SAME vocabulary as SI-1 (operator bootstrap, V043, grant script) and
/// SI-2 (<c>scripts/scheduler-db-credential.ps1</c>).
///
/// NOTHING HERE IS CALLER-CONTROLLED. The role, the source-system filter, the lock key and every statement are
/// constants: no request, configuration value, connector column or candidate row can change what the fleet query
/// filters on or which lock is taken.
/// </summary>
public static class SchedulerDatabaseContract
{
    /// <summary>The ONLY database identity the scheduler connects as. Never a fallback, never configurable.</summary>
    public const string Role = "orqentra_scheduler";

    /// <summary><c>ConnectionStrings:Scheduler</c> — read ONLY when <c>Odoo:PollingEnabled</c> is true.</summary>
    public const string ConnectionStringName = "Scheduler";

    /// <summary>
    /// The Odoo scheduler's server-owned source-system filter. The scheduler never enumerates any other adapter
    /// (Business Central has no scheduler).
    /// </summary>
    public const string OdooSourceSystem = "odoo";

    /// <summary>
    /// SESSION-LEVEL LEADER LOCK — the two-int <c>pg_try_advisory_lock(namespace, key)</c> form, held on the tick's ONE
    /// dedicated scheduler connection. 1_330_795_859 = 0x4F525153 ("ORQS"). The only other advisory namespace in the
    /// repository is the organization-name lock (<c>PostgresOrganizationRepository.NameLockNamespace</c> =
    /// 1_869_573_998, transaction-scoped); two-int keys never share a slot with one-bigint keys (objsubid 2 vs 1).
    /// </summary>
    public const int LeaderLockNamespace = 1_330_795_859;

    /// <summary>The Odoo scheduler's key within <see cref="LeaderLockNamespace"/>.</summary>
    public const int OdooLeaderLockKey = 1;

    /// <summary>
    /// THE FLEET QUERY. Identities only — never configuration, credential_ref, declarations, health, discovery or
    /// fence generation (the role cannot read them anyway: SI-1 grants exactly four columns). The source system is a
    /// bound parameter whose ONLY value is <see cref="OdooSourceSystem"/>; <c>enabled = true</c> keeps candidate
    /// discovery cheap. NOT authority: H1b re-reads every candidate under its own tenant.
    /// </summary>
    public const string FleetCandidatesSql =
        "SELECT c.organization_id, c.id FROM public.connectors c " +
        "WHERE c.source_system = @source_system AND c.enabled = true " +
        "ORDER BY c.organization_id, c.id";

    public const string TryLeaderLockSql = "SELECT pg_try_advisory_lock(@ns, @key)";

    public const string LeaderUnlockSql = "SELECT pg_advisory_unlock(@ns, @key)";

    /// <summary>Whether THIS session still holds the leader lock (pg_locks is readable by every role).</summary>
    public const string LeaderHeldSql =
        "SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_locks l WHERE l.locktype = 'advisory' AND l.pid = pg_backend_pid() " +
        "AND l.classid::bigint = @ns AND l.objid::bigint = @key AND l.objsubid = 2 AND l.granted)";

    public const string IdentitySql = "SELECT session_user::text, current_user::text";

    /// <summary>The four granted columns, read for real (a missing grant or policy fails or proves nothing here).</summary>
    public const string FourColumnProbeSql =
        "SELECT count(c.id), count(c.organization_id), count(c.source_system), count(c.enabled) FROM public.connectors c";

    /// <summary>
    /// THE SI-1 POSTURE, byte-for-byte the statement <c>scripts/scheduler-db-credential.ps1</c> runs (verify-login runs
    /// it AS orqentra_scheduler, exactly as here). Every function takes the role as an argument and every catalog it
    /// reads is readable by any role, so no owner credential is needed at runtime.
    /// </summary>
    public const string PostureSql = """
        SELECT r.rolcanlogin, r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication, r.rolbypassrls, r.rolinherit,
               (SELECT count(*) FROM pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid),
               (SELECT count(*) FROM pg_class c WHERE c.relowner = r.oid)
                 + (SELECT count(*) FROM pg_namespace n WHERE n.nspowner = r.oid)
                 + (SELECT count(*) FROM pg_proc p WHERE p.proowner = r.oid)
                 + (SELECT count(*) FROM pg_type t WHERE t.typowner = r.oid)
                 + (SELECT count(*) FROM pg_database d WHERE d.datdba = r.oid),
               has_database_privilege(r.oid, current_database(), 'CONNECT'),
               has_schema_privilege(r.oid, 'public', 'USAGE'),
               has_schema_privilege(r.oid, 'public', 'CREATE'),
               coalesce(has_table_privilege(r.oid, c.oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER'), true),
               (SELECT coalesce(string_agg(a.attname, ',' ORDER BY a.attname), '') FROM pg_attribute a
                 WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
                   AND has_column_privilege(r.oid, c.oid, a.attnum, 'SELECT')),
               (SELECT count(*) FROM pg_attribute a
                 WHERE a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
                   AND (has_column_privilege(r.oid, c.oid, a.attnum, 'INSERT')
                        OR has_column_privilege(r.oid, c.oid, a.attnum, 'UPDATE')
                        OR has_column_privilege(r.oid, c.oid, a.attnum, 'REFERENCES'))),
               (SELECT count(*) FROM pg_class o JOIN pg_namespace n ON n.oid = o.relnamespace
                 WHERE n.nspname = 'public' AND o.relkind IN ('r', 'p', 'v', 'm', 'f') AND o.oid IS DISTINCT FROM c.oid
                   AND (has_any_column_privilege(r.oid, o.oid, 'SELECT') OR has_any_column_privilege(r.oid, o.oid, 'INSERT')
                        OR has_any_column_privilege(r.oid, o.oid, 'UPDATE') OR has_any_column_privilege(r.oid, o.oid, 'REFERENCES')
                        OR has_table_privilege(r.oid, o.oid, 'DELETE') OR has_table_privilege(r.oid, o.oid, 'TRUNCATE')
                        OR has_table_privilege(r.oid, o.oid, 'TRIGGER'))),
               (SELECT count(*) FROM pg_class s JOIN pg_namespace n ON n.oid = s.relnamespace
                 WHERE n.nspname = 'public' AND s.relkind = 'S'
                   AND (has_sequence_privilege(r.oid, s.oid, 'USAGE') OR has_sequence_privilege(r.oid, s.oid, 'SELECT')
                        OR has_sequence_privilege(r.oid, s.oid, 'UPDATE'))),
               coalesce((SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = c.oid), false),
               EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'orqentra_scheduler_fleet_select'
                         AND p.polcmd = 'r' AND p.polpermissive AND p.polroles = ARRAY[r.oid]
                         AND pg_get_expr(p.polqual, p.polrelid) = 'true' AND p.polwithcheck IS NULL),
               EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'tenant_isolation'
                         AND p.polcmd = '*' AND p.polpermissive AND p.polroles = ARRAY[0::oid]
                         AND pg_get_expr(p.polqual, p.polrelid)
                             = '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)'),
               (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid)
        FROM pg_roles r, (SELECT to_regclass('public.connectors') AS oid) c
        WHERE r.rolname = 'orqentra_scheduler';
        """;

    /// <summary>The exact SI-1 posture, in the SI-2 tool's rendering (booleans t/f, pipe-separated).</summary>
    public const string ExpectedPosture = "t|f|f|f|f|f|f|0|0|t|t|f|f|enabled,id,organization_id,source_system|0|0|0|t|t|t|2";
}
