using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Real-PostgreSQL RLS harness. These tests connect as the ACTUAL non-superuser,
/// non-BYPASSRLS <c>orqentra_api</c> role and assert true Row-Level Security behavior.
///
/// Connection strings are supplied ONLY through environment variables and are never stored in
/// source, appsettings, tests, or printed. The harness refuses to run unless the target
/// database name clearly identifies a disposable RLS test database; it never falls back to the
/// ordinary development database.
///
/// Environment variables (values are never echoed):
///   ORQENTRA_RLS_TEST_API_CONNSTRING    connection as the orqentra_api role (required)
///   ORQENTRA_RLS_TEST_ADMIN_CONNSTRING  admin/seed connection for fixtures (required for fixture tests)
///
/// When the environment is absent or unsafe, every test is reported as Skipped with a reason.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class RealRlsHarnessTests
{
    // ── Role posture ──────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task ApiRole_IsNonSuperuser_AndNoBypassRls()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("current_user must exist in pg_roles");

        reader.GetBoolean(0).Should().BeFalse("the API runtime role must not be SUPERUSER");
        reader.GetBoolean(1).Should().BeFalse("the API runtime role must not have BYPASSRLS");
    }

    // ── Fail-closed behavior ──────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task NoOrgContext_ForcedTenantTable_FailsClosed()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        // No app.current_organization_id set → the NULLIF-based policy yields NULL → zero rows.
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM users";

        var count = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
        count.Should().Be(0, "RLS must fail closed when no tenant context is set");
    }

    // ── Pool isolation ────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task PooledConnection_DoesNotInheritOrgContext()
    {
        // Force exactly one physical connection so the second borrow reuses the first.
        var single = new NpgsqlConnectionStringBuilder(RlsHarnessEnvironment.ApiConnectionString)
        {
            Pooling        = true,   // pool must be active — this test proves context does not leak across borrows
            MaxPoolSize    = 1,
            MinPoolSize    = 0,
            NoResetOnClose = false,  // Npgsql must reset session GUCs on connection return (the default; stated explicitly)
        }.ConnectionString;

        const string orgA = "00000000-0000-0000-0000-000000000001";
        const string orgB = "00000000-0000-0000-0000-000000000002";

        // Borrow #1: set Org A context, then return the connection to the pool.
        await using (var c1 = new NpgsqlConnection(single))
        {
            await c1.OpenAsync();
            await using var set = c1.CreateCommand();
            set.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
            set.Parameters.AddWithValue("o", orgA);
            await set.ExecuteNonQueryAsync();
        }

        // Borrow #2: same physical connection — Org A context must not have leaked across.
        await using (var c2 = new NpgsqlConnection(single))
        {
            await c2.OpenAsync();

            // First confirm the raw context is empty/null (Org A did not persist across borrows).
            await using (var getRaw = c2.CreateCommand())
            {
                getRaw.CommandText = "SELECT current_setting('app.current_organization_id', true)";
                var raw = (string?)await getRaw.ExecuteScalarAsync();
                raw.Should().BeNullOrEmpty(
                    "a reused pooled connection must not carry forward the prior borrow's org context");
            }

            // Now set Org B — the session must adopt Org B, not retain Org A.
            await using (var setB = c2.CreateCommand())
            {
                setB.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
                setB.Parameters.AddWithValue("o", orgB);
                await setB.ExecuteNonQueryAsync();
            }

            await using (var getB = c2.CreateCommand())
            {
                getB.CommandText = "SELECT current_setting('app.current_organization_id', true)";
                var ctx = (string?)await getB.ExecuteScalarAsync();
                ctx.Should().Be(orgB,
                    "after setting Org B context on a reused connection, it must read back as Org B not Org A");
            }
        }
    }

    // ── Cross-tenant isolation with seeded fixtures ───────────────────────────

    /// <summary>
    /// Seeds one <c>odoo_sync_runs</c> row per org via the admin connection, then queries and
    /// attempts writes as the actual <c>orqentra_api</c> role to prove:
    /// <list type="bullet">
    ///   <item>Org A context reads only Org A rows.</item>
    ///   <item>Org B context reads only Org B rows.</item>
    ///   <item>Org A context cannot insert a row belonging to Org B (WITH CHECK rejection).</item>
    /// </list>
    /// Uses <c>odoo_sync_runs</c> because: (a) <c>orqentra_api</c> has SELECT, INSERT, and UPDATE
    /// on it; (b) <c>organization_id</c> has no FK so no org seed is required; (c) the table has
    /// FORCE RLS with the standard tenant_isolation WITH CHECK policy.
    ///
    /// <c>audit_log</c> is intentionally INSERT-only for <c>orqentra_api</c> — it is not used
    /// for read assertions here. See <see cref="AuditLog_InsertSucceedsUnderOwnContext_SelectIsDenied"/>.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task CrossTenantIsolation_OrgAContextCannotReadOrModifyOrgBData()
    {
        // Stable UUIDs that do not conflict with real data in any environment.
        const string orgA     = "a1a1a1a1-0000-4000-8000-000000000001";
        const string orgB     = "b2b2b2b2-0000-4000-8000-000000000002";
        var          orgARunId  = new Guid("e5e5e5e5-0000-4000-8000-000000000005");
        var          orgBRunId  = new Guid("f6f6f6f6-0000-4000-8000-000000000006");
        var          attackRunId = new Guid("99999999-0000-4000-8000-000000000099");
        var          connId    = new Guid("c0c0c0c0-0000-4000-8000-000000000007");

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs   = RlsHarnessEnvironment.ApiConnectionString!;

        // Clean up any debris from a prior interrupted run.
        await CleanupSyncRunFixture(adminCs, orgARunId);
        await CleanupSyncRunFixture(adminCs, orgBRunId);
        await CleanupSyncRunFixture(adminCs, attackRunId);

        // Seed one odoo_sync_runs row per org via the admin connection.
        await using (var conn = new NpgsqlConnection(adminCs))
        {
            await conn.OpenAsync();
            foreach (var (org, runId) in new[] { (orgA, orgARunId), (orgB, orgBRunId) })
            {
                await using var ins = conn.CreateCommand();
                ins.CommandText = @"
                    INSERT INTO odoo_sync_runs
                        (sync_run_id, connector_id, organization_id, mode, status)
                    VALUES
                        (@run_id, @conn_id, @org, 'real', 'running')";
                ins.Parameters.AddWithValue("run_id",  runId);
                ins.Parameters.AddWithValue("conn_id", connId);
                ins.Parameters.AddWithValue("org",     Guid.Parse(org));
                await ins.ExecuteNonQueryAsync();
            }
        }

        try
        {
            // ── READ: Org A context sees only Org A row ───────────────────────
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgContext(conn, orgA);

                (await CountSyncRunRow(conn, orgARunId)).Should().Be(1,
                    "Org A context must see its own sync run row");
                (await CountSyncRunRow(conn, orgBRunId)).Should().Be(0,
                    "Org A context must not see Org B sync run row");
            }

            // ── READ: Org B context sees only Org B row ───────────────────────
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgContext(conn, orgB);

                (await CountSyncRunRow(conn, orgBRunId)).Should().Be(1,
                    "Org B context must see its own sync run row");
                (await CountSyncRunRow(conn, orgARunId)).Should().Be(0,
                    "Org B context must not see Org A sync run row");
            }

            // ── WRITE: Org A context cannot insert a row for Org B ────────────
            // RLS tenant_isolation WITH CHECK rejects organization_id != current org context.
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgContext(conn, orgA);

                await using var crossInsert = conn.CreateCommand();
                crossInsert.CommandText = @"
                    INSERT INTO odoo_sync_runs
                        (sync_run_id, connector_id, organization_id, mode, status)
                    VALUES
                        (@run_id, @conn_id, @org, 'real', 'running')";
                crossInsert.Parameters.AddWithValue("run_id",  attackRunId);
                crossInsert.Parameters.AddWithValue("conn_id", connId);
                crossInsert.Parameters.AddWithValue("org",     Guid.Parse(orgB));

                Func<Task> crossWrite = () => crossInsert.ExecuteNonQueryAsync();
                await crossWrite.Should().ThrowAsync<PostgresException>(
                    "RLS WITH CHECK must reject cross-tenant inserts into odoo_sync_runs");
            }
        }
        finally
        {
            await CleanupSyncRunFixture(adminCs, orgARunId);
            await CleanupSyncRunFixture(adminCs, orgBRunId);
            await CleanupSyncRunFixture(adminCs, attackRunId);
        }
    }

    /// <summary>
    /// Seeds an <c>odoo_sync_runs</c> row for Org B via the admin connection, then attempts to
    /// UPDATE it as <c>orqentra_api</c> under Org A context.
    ///
    /// <para>
    /// RLS behavior for UPDATE differs from INSERT: the <c>USING</c> clause silently filters
    /// which rows the UPDATE can target. With Org A context the Org B row is invisible to the
    /// UPDATE — it affects 0 rows and throws no exception. The test then verifies through the
    /// admin connection that the Org B row is unchanged.
    /// </para>
    ///
    /// <para>
    /// <c>odoo_sync_runs</c> is chosen because: (a) it has no FK on <c>organization_id</c> so
    /// no <c>organizations</c> seed is required; (b) it has <c>FORCE ROW LEVEL SECURITY</c> and
    /// the standard <c>tenant_isolation</c> WITH CHECK policy; (c) the API's
    /// <c>PostgresOdooSyncHistoryRepository.FinishRunAsync</c> explicitly UPDATEs this table
    /// after setting the RLS context, confirming UPDATE is in the target privilege matrix.
    /// </para>
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task CrossTenantUpdate_OrgAContextCannotUpdateOrgBRow()
    {
        // Stable UUIDs that do not conflict with real organizations in any environment.
        const string orgA  = "a1a1a1a1-0000-4000-8000-000000000001";
        const string orgB  = "b2b2b2b2-0000-4000-8000-000000000002";
        var          runId = new Guid("c3c3c3c3-0000-4000-8000-000000000003");
        var          connId = new Guid("d4d4d4d4-0000-4000-8000-000000000004");

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs   = RlsHarnessEnvironment.ApiConnectionString!;

        const string initialStatus = "running";
        const string attackStatus  = "success";

        // Cleanup any debris from a prior interrupted run.
        await CleanupSyncRunFixture(adminCs, runId);

        // Seed one odoo_sync_runs row for Org B via the admin connection.
        await using (var conn = new NpgsqlConnection(adminCs))
        {
            await conn.OpenAsync();
            await using var ins = conn.CreateCommand();
            ins.CommandText = @"
                INSERT INTO odoo_sync_runs
                    (sync_run_id, connector_id, organization_id, mode, status)
                VALUES
                    (@run_id, @conn_id, @org, 'real', @status)";
            ins.Parameters.AddWithValue("run_id",  runId);
            ins.Parameters.AddWithValue("conn_id", connId);
            ins.Parameters.AddWithValue("org",     Guid.Parse(orgB));
            ins.Parameters.AddWithValue("status",  initialStatus);
            await ins.ExecuteNonQueryAsync();
        }

        try
        {
            // ── UPDATE attempt under Org A context ────────────────────────────
            // The UPDATE targets the row by its PK (sync_run_id) with no explicit org filter —
            // only RLS USING (organization_id = OrgA) determines visibility. Since the row
            // belongs to OrgB the USING predicate is false; the row is invisible and 0 rows
            // are affected. No exception is raised (UPDATE non-match is silent under RLS).
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgContext(conn, orgA);

                await using var upd = conn.CreateCommand();
                upd.CommandText = @"
                    UPDATE odoo_sync_runs
                    SET status = @new_status, error_message = 'cross-tenant-attack'
                    WHERE sync_run_id = @run_id";
                upd.Parameters.AddWithValue("new_status", attackStatus);
                upd.Parameters.AddWithValue("run_id",     runId);

                var rowsAffected = await upd.ExecuteNonQueryAsync();
                rowsAffected.Should().Be(0,
                    "RLS USING clause must prevent Org A from targeting Org B rows in UPDATE");
            }

            // ── Verify via admin that Org B row is unchanged ──────────────────
            await using (var conn = new NpgsqlConnection(adminCs))
            {
                await conn.OpenAsync();
                await using var chk = conn.CreateCommand();
                chk.CommandText = @"
                    SELECT status, error_message
                    FROM odoo_sync_runs
                    WHERE sync_run_id = @run_id";
                chk.Parameters.AddWithValue("run_id", runId);

                await using var reader = await chk.ExecuteReaderAsync();
                (await reader.ReadAsync()).Should().BeTrue("seeded Org B row must still exist");

                reader.GetString(0).Should().Be(initialStatus,
                    "Org B row status must be unchanged after the cross-tenant UPDATE attempt");
                reader.IsDBNull(1).Should().BeTrue(
                    "Org B row error_message must still be NULL (cross-tenant write did not land)");
            }
        }
        finally
        {
            await CleanupSyncRunFixture(adminCs, runId);
        }
    }

    // ── Phase C+1-C1: generic connector-ID history read, real Postgres proof ─────────────────
    //
    // Role posture (case A of the C+1-C1 RLS requirements) is already proven above by
    // ApiRole_IsNonSuperuser_AndNoBypassRls — not duplicated here. These tests exercise the ACTUAL
    // PostgresOdooSyncHistoryRepository.GetHistoryPageAsync method (never hand-rolled SQL standing
    // in for it), the real keyset query the generic sync-history route depends on.

    /// <summary>
    /// Same organization, two connector instances — proves the generic route's core reason for
    /// existing: source_system is not an instance. Each connector's history stays isolated even
    /// though both belong to the same tenant and the same Odoo source.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task GetHistoryPageAsync_SameOrganization_TwoConnectors_HistoryStaysInstanceIsolated()
    {
        const string org = "a1a1a1a1-0000-4000-8000-000000000001";
        var connector1 = new Guid("10101010-0000-4000-8000-000000000001");
        var connector2 = new Guid("20202020-0000-4000-8000-000000000002");
        var run1 = new Guid("30303030-0000-4000-8000-000000000003");
        var run2 = new Guid("40404040-0000-4000-8000-000000000004");

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs   = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupSyncRunFixture(adminCs, run1);
        await CleanupSyncRunFixture(adminCs, run2);

        try
        {
            var startedAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
            await SeedSyncRunAsync(adminCs, run1, connector1, org, startedAt);
            await SeedSyncRunAsync(adminCs, run2, connector2, org, startedAt);

            var repo = CreateHistoryRepository(apiCs);

            (await repo.GetHistoryPageAsync(org, connector1, fetchLimit: 10, null, null))
                .Select(r => r.SyncRunId).Should().Equal(run1);
            (await repo.GetHistoryPageAsync(org, connector2, fetchLimit: 10, null, null))
                .Select(r => r.SyncRunId).Should().Equal(run2);
        }
        finally
        {
            await CleanupSyncRunFixture(adminCs, run1);
            await CleanupSyncRunFixture(adminCs, run2);
        }
    }

    /// <summary>
    /// Cross-tenant proof through the ACTUAL repository method (not raw SQL): Org A context reading
    /// its own connector sees its row; Org A context naming Org B's connector id sees nothing (RLS
    /// and the method's own organization_id predicate agree); Org B context reading its own
    /// connector sees its row.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task GetHistoryPageAsync_CrossTenant_OrgAContextNeverSeesOrgBConnectorHistory()
    {
        const string orgA = "a1a1a1a1-0000-4000-8000-000000000001";
        const string orgB = "b2b2b2b2-0000-4000-8000-000000000002";
        var connectorA = new Guid("50505050-0000-4000-8000-000000000005");
        var connectorB = new Guid("60606060-0000-4000-8000-000000000006");
        var runA = new Guid("70707070-0000-4000-8000-000000000007");
        var runB = new Guid("80808080-0000-4000-8000-000000000008");

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs   = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupSyncRunFixture(adminCs, runA);
        await CleanupSyncRunFixture(adminCs, runB);

        try
        {
            var startedAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
            await SeedSyncRunAsync(adminCs, runA, connectorA, orgA, startedAt);
            await SeedSyncRunAsync(adminCs, runB, connectorB, orgB, startedAt);

            var repo = CreateHistoryRepository(apiCs);

            (await repo.GetHistoryPageAsync(orgA, connectorA, 10, null, null))
                .Select(r => r.SyncRunId).Should().Equal(runA);

            (await repo.GetHistoryPageAsync(orgA, connectorB, 10, null, null))
                .Should().BeEmpty("Org A context naming Org B's connector id must see nothing");

            (await repo.GetHistoryPageAsync(orgB, connectorB, 10, null, null))
                .Select(r => r.SyncRunId).Should().Equal(runB);
        }
        finally
        {
            await CleanupSyncRunFixture(adminCs, runA);
            await CleanupSyncRunFixture(adminCs, runB);
        }
    }

    /// <summary>
    /// Proves the real keyset SQL's ordering and tiebreak under the actual restricted role: two rows
    /// share an IDENTICAL <c>started_at</c>, so only PostgreSQL's own <c>sync_run_id DESC</c>
    /// tiebreak (via the row-value comparison in the WHERE clause) can order them deterministically.
    /// The chosen ids differ only in their final byte so the expected order follows directly from
    /// PostgreSQL's own uuid byte-order comparison, not from .NET <see cref="Guid"/> semantics — this
    /// is the reason this case is proven against the real database rather than the in-memory fake
    /// (see <c>InMemoryOdooSyncHistoryRepository.GetHistoryPageAsync</c>'s own doc comment on why the
    /// two orderings are not guaranteed to agree). A decoy row on a DIFFERENT connector, interleaved
    /// in time between the two pages, proves the cursor transition never crosses an instance boundary
    /// (case H of the C+1-C1 RLS requirements).
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task GetHistoryPageAsync_KeysetPagination_TiebreaksOnSyncRunId_PageTransitionNeverCrossesInstanceBoundary()
    {
        const string org = "a1a1a1a1-0000-4000-8000-000000000001";
        var connectorId      = new Guid("90909090-0000-4000-8000-000000000009");
        var decoyConnectorId = new Guid("b0b0b0b0-0000-4000-8000-000000000001");

        var t0    = DateTimeOffset.Parse("2026-01-01T00:03:00Z");
        var tTie  = DateTimeOffset.Parse("2026-01-01T00:02:00Z");
        var tDecoy = DateTimeOffset.Parse("2026-01-01T00:01:30Z");
        var t2    = DateTimeOffset.Parse("2026-01-01T00:01:00Z");

        var runNewest  = new Guid("a0000000-0000-4000-8000-000000000001");
        var runTieHigh = new Guid("a0000000-0000-4000-8000-0000000000ff"); // higher final byte
        var runTieLow  = new Guid("a0000000-0000-4000-8000-000000000002"); // lower final byte
        var runOldest  = new Guid("a0000000-0000-4000-8000-000000000003");
        var runDecoy   = new Guid("b0000000-0000-4000-8000-000000000009");

        var allIds = new[] { runNewest, runTieHigh, runTieLow, runOldest, runDecoy };

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs   = RlsHarnessEnvironment.ApiConnectionString!;

        foreach (var id in allIds) await CleanupSyncRunFixture(adminCs, id);

        try
        {
            await SeedSyncRunAsync(adminCs, runNewest,  connectorId, org, t0);
            await SeedSyncRunAsync(adminCs, runTieHigh, connectorId, org, tTie);
            await SeedSyncRunAsync(adminCs, runTieLow,  connectorId, org, tTie);
            await SeedSyncRunAsync(adminCs, runOldest,  connectorId, org, t2);
            // Decoy: a DIFFERENT connector, timestamped between the tie and the oldest row — would
            // land inside either page if the connector_id filter were ever lost.
            await SeedSyncRunAsync(adminCs, runDecoy, decoyConnectorId, org, tDecoy);

            var repo = CreateHistoryRepository(apiCs);

            // Page 1: fetchLimit 3 (requested limit 2 + 1) -> newest, then the tie broken
            // DESCENDING by sync_run_id — 0x..ff sorts after 0x..02 in PostgreSQL's uuid ordering.
            var page1 = await repo.GetHistoryPageAsync(org, connectorId, fetchLimit: 3, null, null);
            page1.Select(r => r.SyncRunId).Should().Equal(runNewest, runTieHigh, runTieLow);

            // A real caller with requested limit=2 derives its cursor from the last RETURNED row,
            // i.e. index (limit - 1) = 1 -> runTieHigh, not the 3rd fetched row.
            var cursorRow = page1[1];
            cursorRow.SyncRunId.Should().Be(runTieHigh);

            var page2 = await repo.GetHistoryPageAsync(
                org, connectorId, fetchLimit: 3, cursorRow.StartedAt, cursorRow.SyncRunId);

            page2.Select(r => r.SyncRunId).Should().Equal(runTieLow, runOldest);
            page2.Should().NotContain(r => r.SyncRunId == runNewest || r.SyncRunId == runTieHigh);

            // The decoy (a different connector) is never returned by either page.
            page1.Should().NotContain(r => r.SyncRunId == runDecoy);
            page2.Should().NotContain(r => r.SyncRunId == runDecoy);
        }
        finally
        {
            foreach (var id in allIds) await CleanupSyncRunFixture(adminCs, id);
        }
    }

    /// <summary>
    /// odoo_sync_runs specifically (not just the generic <c>users</c> table already proven by
    /// <see cref="NoOrgContext_ForcedTenantTable_FailsClosed"/>) fails closed with no tenant context
    /// set — confirming the exact table this route reads from carries the stronger, hardened RLS
    /// posture the architecture record assumes (unlike the three still-deferred Odoo tables).
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task NoOrgContext_OdooSyncRunsForcedTenantTable_FailsClosed()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM odoo_sync_runs";

        var count = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
        count.Should().Be(0, "RLS must fail closed on odoo_sync_runs when no tenant context is set");
    }

    // ── Audit log least-privilege ─────────────────────────────────────────────

    /// <summary>
    /// Proves that <c>orqentra_api</c> has INSERT but not SELECT on <c>audit_log</c>.
    /// INSERT succeeds when the organization context matches. SELECT is denied at the privilege
    /// level (not RLS), confirming the intended INSERT-only posture.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AuditLog_InsertSucceedsUnderOwnContext_SelectIsDenied()
    {
        const string orgA = "a1a1a1a1-0000-4000-8000-000000000001";

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs   = RlsHarnessEnvironment.ApiConnectionString!;

        try
        {
            // ── INSERT succeeds when organization context matches ──────────────
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgContext(conn, orgA);

                await using var ins = conn.CreateCommand();
                ins.CommandText = @"
                    INSERT INTO audit_log
                        (organization_id, action, resource_type, resource_id)
                    VALUES
                        (@org, 'rls_harness_audit_check', 'test', 'least-privilege-probe')";
                ins.Parameters.AddWithValue("org", Guid.Parse(orgA));

                var rowsAffected = await ins.ExecuteNonQueryAsync();
                rowsAffected.Should().Be(1,
                    "INSERT into audit_log must succeed when the org context matches");
            }

            // ── SELECT is denied — INSERT-only least-privilege confirmed ──────
            await using (var conn = new NpgsqlConnection(apiCs))
            {
                await conn.OpenAsync();
                await SetOrgContext(conn, orgA);

                await using var sel = conn.CreateCommand();
                sel.CommandText = "SELECT count(*) FROM audit_log";

                Func<Task> read = () => sel.ExecuteScalarAsync();
                await read.Should().ThrowAsync<PostgresException>(
                    "orqentra_api must not have SELECT on audit_log — INSERT-only least privilege");
            }
        }
        finally
        {
            // Admin cleanup of the probe row.
            await using var conn = new NpgsqlConnection(adminCs);
            await conn.OpenAsync();
            await using var del = conn.CreateCommand();
            del.CommandText = @"
                DELETE FROM audit_log
                WHERE organization_id = @org AND action = 'rls_harness_audit_check'";
            del.Parameters.AddWithValue("org", Guid.Parse(orgA));
            await del.ExecuteNonQueryAsync();
        }
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private static async Task SetOrgContext(NpgsqlConnection conn, string org)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
        cmd.Parameters.AddWithValue("o", org);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountSyncRunRow(NpgsqlConnection conn, Guid runId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM odoo_sync_runs WHERE sync_run_id = @run_id";
        cmd.Parameters.AddWithValue("run_id", runId);
        return (long)(await cmd.ExecuteScalarAsync() ?? 0L);
    }

    private static async Task CleanupSyncRunFixture(string adminCs, Guid runId)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var del = conn.CreateCommand();
        del.CommandText = "DELETE FROM odoo_sync_runs WHERE sync_run_id = @run_id";
        del.Parameters.AddWithValue("run_id", runId);
        await del.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// The real repository under test, pointed at the restricted-role RLS test connection — never a
    /// hand-rolled stand-in query. This is the exact production type
    /// (<c>OrqentraApiServiceRegistration</c> registers it the same way), constructed here with a
    /// minimal in-memory <see cref="IConfiguration"/> carrying only the one connection string it reads.
    /// </summary>
    private static PostgresOdooSyncHistoryRepository CreateHistoryRepository(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = connectionString,
            })
            .Build();
        return new PostgresOdooSyncHistoryRepository(configuration);
    }

    /// <summary>Seeds one odoo_sync_runs row with an explicit started_at, via the admin connection —
    /// the fixed-columns seed helper above always relies on the column default and cannot express
    /// the deterministic timestamps the C+1-C1 pagination proofs need.</summary>
    private static async Task SeedSyncRunAsync(
        string adminCs, Guid runId, Guid connectorId, string organizationId, DateTimeOffset startedAt,
        string status = "success")
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var ins = conn.CreateCommand();
        ins.CommandText = @"
            INSERT INTO odoo_sync_runs
                (sync_run_id, connector_id, organization_id, mode, status, started_at)
            VALUES
                (@run_id, @conn_id, @org, 'real', @status, @started_at)";
        ins.Parameters.AddWithValue("run_id",  runId);
        ins.Parameters.AddWithValue("conn_id", connectorId);
        ins.Parameters.AddWithValue("org",     Guid.Parse(organizationId));
        ins.Parameters.AddWithValue("status",  status);
        ins.Parameters.AddWithValue("started_at", NpgsqlDbType.TimestampTz, startedAt);
        await ins.ExecuteNonQueryAsync();
    }
}
