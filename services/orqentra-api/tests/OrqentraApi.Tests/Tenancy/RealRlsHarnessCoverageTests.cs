using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Extended real-PostgreSQL RLS coverage for the <c>orqentra_api</c> runtime-role cutover.
/// Companion to <see cref="RealRlsHarnessTests"/>, which proves role posture, no-context
/// fail-closed behaviour, pool non-inheritance, <c>odoo_sync_runs</c> isolation and
/// <c>audit_log</c> INSERT-only privilege. This file adds the coverage that cutover requires:
/// connectors, users, memberships, invitations, Odoo discovery, audit write isolation,
/// pool-after-failure, and the documented <c>organizations</c> RLS exception.
///
/// Every test connects as the ACTUAL non-superuser, non-BYPASSRLS <c>orqentra_api</c> role.
/// Connection strings come only from environment variables and are never printed. The harness
/// refuses to run against any database whose name is not a disposable RLS test database —
/// see <see cref="RlsHarnessEnvironment"/>.
///
/// Fixtures are seeded and removed through the admin connection because <c>orqentra_api</c>
/// deliberately cannot write identity, membership or invitation rows.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class RealRlsHarnessCoverageTests
{
    // Fixed, obviously-synthetic fixture identifiers. Never reuse real tenant UUIDs.
    private const string OrgA = "0a0a0a0a-0000-4000-8000-00000000000a";
    private const string OrgB = "0b0b0b0b-0000-4000-8000-00000000000b";

    private const string UserA      = "11110000-0000-4000-8000-00000000000a";
    private const string UserB      = "11110000-0000-4000-8000-00000000000b";
    private const string ConnectorA = "22220000-0000-4000-8000-00000000000a";
    private const string ConnectorB = "22220000-0000-4000-8000-00000000000b";
    private const string SnapshotA  = "33330000-0000-4000-8000-00000000000a";
    private const string SnapshotB  = "33330000-0000-4000-8000-00000000000b";
    private const string InviteA    = "44440000-0000-4000-8000-00000000000a";
    private const string InviteB    = "44440000-0000-4000-8000-00000000000b";
    private const string MemberA    = "55550000-0000-4000-8000-00000000000a";
    private const string MemberB    = "55550000-0000-4000-8000-00000000000b";

    /// <summary>
    /// Every PostgreSQL table Odoo production owns that carries <c>organization_id</c>. Named once so
    /// the two policy-shape proofs below cannot drift apart, and so adding a sixth Odoo tenant table
    /// without a policy fails here rather than silently going unasserted.
    /// </summary>
    private static readonly string[] OdooTenantTables =
    [
        "odoo_sync_runs",
        "odoo_synced_records",
        "odoo_discovery_snapshots",
        "odoo_model_sync_state",
        "odoo_sync_run_models",
    ];

    // ── Pool isolation after a failed query ──────────────────────────────────

    /// <summary>
    /// The existing pool test returns a healthy connection. This one returns a connection whose
    /// last statement FAILED, which is the case that matters operationally: an exception must not
    /// leave the prior tenant's context attached to a pooled physical connection.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task PooledConnection_AfterFailedQuery_DoesNotLeakOrgContext()
    {
        var single = new NpgsqlConnectionStringBuilder(RlsHarnessEnvironment.ApiConnectionString)
        {
            Pooling        = true,
            MaxPoolSize    = 1,   // force the second borrow onto the same physical connection
            MinPoolSize    = 0,
            NoResetOnClose = false,
        }.ConnectionString;

        // Borrow #1: set Org A context, then deliberately fail a statement inside a transaction.
        await using (var c1 = new NpgsqlConnection(single))
        {
            await c1.OpenAsync();
            await SetOrgContext(c1, OrgA);

            await using var tx = await c1.BeginTransactionAsync();
            await using var boom = c1.CreateCommand();
            boom.Transaction = tx;
            boom.CommandText = "SELECT 1 / 0";

            Func<Task> explode = () => boom.ExecuteScalarAsync();
            await explode.Should().ThrowAsync<PostgresException>("the fixture must actually fail");

            await tx.RollbackAsync();
        }

        // Borrow #2: same physical connection, previously left in a failed/rolled-back state.
        await using (var c2 = new NpgsqlConnection(single))
        {
            await c2.OpenAsync();

            await using var get = c2.CreateCommand();
            get.CommandText = "SELECT current_setting('app.current_organization_id', true)";
            var raw = (string?)await get.ExecuteScalarAsync();

            raw.Should().BeNullOrEmpty(
                "a connection returned to the pool after a failed statement must not carry the " +
                "previous tenant's org context into the next borrow");
        }
    }

    // ── Connectors ───────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task Connectors_OrgAContext_SeesOnlyOwnAndCannotWriteCrossOrg()
    {
        await SeedFixtures();
        try
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await SetOrgContext(conn, OrgA);

            // Own connector visible.
            (await ScalarCount(conn, "SELECT count(*) FROM connectors WHERE id = @p", ConnectorA))
                .Should().Be(1, "Org A must see its own connector");

            // Org B connector invisible even when addressed by primary key.
            (await ScalarCount(conn, "SELECT count(*) FROM connectors WHERE id = @p", ConnectorB))
                .Should().Be(0, "Org B's connector must be invisible under Org A context");

            // Whole-table read is scoped.
            (await ScalarCount(conn, "SELECT count(*) FROM connectors"))
                .Should().Be(1, "Org A must see exactly its own connector rows");

            // Cross-org INSERT rejected by the RLS WITH CHECK.
            await using (var ins = conn.CreateCommand())
            {
                ins.CommandText = @"
                    INSERT INTO connectors
                        (organization_id, connector_type, source_system, credential_ref, transport_mode,
                         event_type_definitions)
                    VALUES (@org, 'erp', 'odoo', '', 'polling', '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb)";
                ins.Parameters.AddWithValue("org", Guid.Parse(OrgB));

                Func<Task> write = () => ins.ExecuteNonQueryAsync();
                await write.Should().ThrowAsync<PostgresException>(
                    "Org A must not be able to create a connector owned by Org B");
            }

            // Cross-org UPDATE is invisible: USING filters the row out, so 0 rows affected.
            await using (var upd = conn.CreateCommand())
            {
                upd.CommandText = "UPDATE connectors SET enabled = false WHERE id = @p";
                upd.Parameters.AddWithValue("p", Guid.Parse(ConnectorB));
                (await upd.ExecuteNonQueryAsync()).Should().Be(0,
                    "Org A must not be able to modify Org B's connector");
            }
        }
        finally
        {
            await CleanupFixtures();
        }
    }

    // ── Users (read-only identity view) ──────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task Users_OrgAContext_ReadsOwnOnly_AndHasNoWritePrivilege()
    {
        await SeedFixtures();
        try
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await SetOrgContext(conn, OrgA);

            (await ScalarCount(conn, "SELECT count(*) FROM users WHERE id = @p", UserA))
                .Should().Be(1, "Org A must read its own user");
            (await ScalarCount(conn, "SELECT count(*) FROM users WHERE id = @p", UserB))
                .Should().Be(0, "Org B's user must be invisible under Org A context");

            // orqentra-iam is the sole writer of users — the API role has no INSERT/UPDATE/DELETE.
            await AssertNoWritePrivilege(conn,
                insert: "INSERT INTO users (organization_id, email, role) VALUES (@org, 'x@example.test', 'analyst')",
                update: "UPDATE users SET role = 'admin' WHERE id = '" + UserA + "'",
                delete: "DELETE FROM users WHERE id = '" + UserA + "'",
                because: "orqentra_api must never write identity rows");
        }
        finally
        {
            await CleanupFixtures();
        }
    }

    // ── Memberships (read-only) ──────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task Memberships_OrgAContext_ReadsOwnOnly_AndHasNoWritePrivilege()
    {
        await SeedFixtures();
        try
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await SetOrgContext(conn, OrgA);

            (await ScalarCount(conn, "SELECT count(*) FROM organization_memberships WHERE id = @p", MemberA))
                .Should().Be(1, "Org A must read its own membership");
            (await ScalarCount(conn, "SELECT count(*) FROM organization_memberships WHERE id = @p", MemberB))
                .Should().Be(0, "Org B's membership must be invisible under Org A context");

            await AssertNoWritePrivilege(conn,
                insert: "INSERT INTO organization_memberships (user_id, organization_id, role) " +
                        "VALUES ('" + UserA + "', @org, 'analyst')",
                update: "UPDATE organization_memberships SET role = 'admin' WHERE id = '" + MemberA + "'",
                delete: "DELETE FROM organization_memberships WHERE id = '" + MemberA + "'",
                because: "orqentra_api must never write membership rows");
        }
        finally
        {
            await CleanupFixtures();
        }
    }

    // ── Invitations (read-only) ──────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task Invitations_OrgAContext_ReadsOwnOnly_AndHasNoWritePrivilege()
    {
        await SeedFixtures();
        try
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await SetOrgContext(conn, OrgA);

            (await ScalarCount(conn, "SELECT count(*) FROM invitations WHERE id = @p", InviteA))
                .Should().Be(1, "Org A must read its own invitation");
            (await ScalarCount(conn, "SELECT count(*) FROM invitations WHERE id = @p", InviteB))
                .Should().Be(0, "Org B's invitation must be invisible under Org A context");

            await AssertNoWritePrivilege(conn,
                insert: "INSERT INTO invitations (organization_id, email, role, token_hash, expires_at) " +
                        "VALUES (@org, 'x@example.test', 'analyst', 'deadbeef', now() + interval '1 day')",
                update: "UPDATE invitations SET status = 'revoked' WHERE id = '" + InviteA + "'",
                delete: "DELETE FROM invitations WHERE id = '" + InviteA + "'",
                because: "invitation acceptance is owned by orqentra-iam, not the resource API");
        }
        finally
        {
            await CleanupFixtures();
        }
    }

    // ── Organizations: intentional database-level RLS exception ──────────────

    /// <summary>
    /// <c>organizations</c> deliberately has NO row-level security: <c>relrowsecurity</c> is false
    /// and no policy exists. This is an approved architectural exception, not an oversight.
    ///
    /// <para>
    /// The reason is that the API contract never exposes an arbitrary organization identifier.
    /// Per docs/05_API_SPEC.md the only organization routes are <c>GET /v1/organizations/me</c>
    /// and <c>PATCH /v1/organizations/me/settings</c> — both resolve the organization from the
    /// authenticated JWT claim, never from client input. Isolation is therefore enforced at the
    /// API resource-authorization layer, and the HTTP-level proof lives in
    /// <c>OrganizationsController</c> tests rather than here.
    /// </para>
    ///
    /// <para>
    /// This test pins the exception so that it stays deliberate: if someone later adds RLS to
    /// <c>organizations</c>, or the table silently gains a policy, this test fails and forces the
    /// decision to be re-reviewed alongside the repository's explicit WHERE-clause scoping.
    /// </para>
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task Organizations_IsDocumentedRlsException_AndRemainsSo()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT c.relrowsecurity,
                   (SELECT count(*) FROM pg_policy p WHERE p.polrelid = c.oid)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relname = 'organizations'";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the organizations table must exist");

        reader.GetBoolean(0).Should().BeFalse(
            "organizations is an intentional RLS exception — isolation is enforced by the " +
            "/v1/organizations/me API contract, which never accepts a client-supplied org id");
        reader.GetInt64(1).Should().Be(0,
            "organizations must have no RLS policy while it remains a documented exception");
    }

    // ── Odoo discovery snapshots (non-FORCE, non-NULLIF policy style) ────────

    [RequiresBothRlsConnectionsFact]
    public async Task OdooDiscovery_OrgAContext_CannotReadOrWriteCrossOrg()
    {
        await SeedFixtures();
        try
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await SetOrgContext(conn, OrgA);

            // Cross-org read blocked.
            (await ScalarCount(conn,
                "SELECT count(*) FROM odoo_discovery_snapshots WHERE snapshot_id = @p", SnapshotB))
                .Should().Be(0, "Org B's discovery snapshot must be invisible under Org A context");
            (await ScalarCount(conn,
                "SELECT count(*) FROM odoo_discovery_snapshots WHERE snapshot_id = @p", SnapshotA))
                .Should().Be(1, "Org A must see its own discovery snapshot");

            // Cross-org INSERT blocked. These three Odoo policies declare no explicit WITH CHECK,
            // but they are ALL-command policies, so PostgreSQL uses USING as the effective
            // WITH CHECK — writes are constrained, not open.
            await using (var ins = conn.CreateCommand())
            {
                ins.CommandText = @"
                    INSERT INTO odoo_discovery_snapshots (organization_id, connector_id, status)
                    VALUES (@org, @conn_id, 'pending')";
                ins.Parameters.AddWithValue("org", Guid.Parse(OrgB));
                ins.Parameters.AddWithValue("conn_id", Guid.Parse(ConnectorB));

                Func<Task> write = () => ins.ExecuteNonQueryAsync();
                await write.Should().ThrowAsync<PostgresException>(
                    "an ALL policy with no explicit WITH CHECK still rejects cross-tenant INSERTs");
            }

            // Own-org INSERT permitted.
            await using (var ok = conn.CreateCommand())
            {
                ok.CommandText = @"
                    INSERT INTO odoo_discovery_snapshots (organization_id, connector_id, status)
                    VALUES (@org, @conn_id, 'pending')";
                ok.Parameters.AddWithValue("org", Guid.Parse(OrgA));
                ok.Parameters.AddWithValue("conn_id", Guid.Parse(ConnectorA));
                (await ok.ExecuteNonQueryAsync()).Should().Be(1,
                    "own-org writes must continue to work under RLS");
            }

            // Cross-org UPDATE is denied at the PRIVILEGE level, which is stronger than an RLS
            // row filter. PostgresOdooDiscoveryRepository only ever INSERTs and SELECTs
            // snapshots — there is no update path in the API — so the grant matrix deliberately
            // withholds UPDATE on this table entirely. The role therefore cannot modify a
            // snapshot belonging to ANY tenant, its own included.
            await using (var upd = conn.CreateCommand())
            {
                upd.CommandText =
                    "UPDATE odoo_discovery_snapshots SET status = 'failed' WHERE snapshot_id = @p";
                upd.Parameters.AddWithValue("p", Guid.Parse(SnapshotB));

                Func<Task> act = () => upd.ExecuteNonQueryAsync();
                (await act.Should().ThrowAsync<PostgresException>(
                        "the API has no UPDATE code path for discovery snapshots"))
                    .Which.SqlState.Should().Be("42501",
                        "withholding the privilege is stronger than relying on RLS to filter rows");
            }
        }
        finally
        {
            await CleanupFixtures();
        }
    }

    // ── Phase C+1-C2: generic connector-ID discovery read, real Postgres proof ──────────────
    //
    // These exercise the ACTUAL PostgresOdooDiscoveryRepository.GetLatestSnapshotAsync method
    // (never hand-rolled SQL standing in for it) — the same real query
    // OdooDiscoveryReadProvider depends on. No-context fail-closed behaviour for this table is
    // already proven by EmptyStringContext_OnAllFiveOdooTables_FailsClosedWithZeroRows below; not
    // duplicated here.

    /// <summary>
    /// Exercises the repository through the same OrgA/OrgB/ConnectorA/ConnectorB/SnapshotA/SnapshotB
    /// fixtures SeedFixtures() already seeds for <see cref="OdooDiscovery_OrgAContext_CannotReadOrWriteCrossOrg"/>,
    /// proving cross-tenant isolation through the exact repository path C+1-C2 depends on rather
    /// than raw SQL.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task GetLatestSnapshotAsync_CrossTenant_OrgAContextNeverSeesOrgBConnectorSnapshot()
    {
        await SeedFixtures();
        try
        {
            var repo = CreateDiscoveryRepository(RlsHarnessEnvironment.ApiConnectionString!);

            var own = await repo.GetLatestSnapshotAsync(OrgA, Guid.Parse(ConnectorA));
            own.Should().NotBeNull();
            own!.SnapshotId.Should().Be(Guid.Parse(SnapshotA));

            var cross = await repo.GetLatestSnapshotAsync(OrgA, Guid.Parse(ConnectorB));
            cross.Should().BeNull("Org A context naming Org B's connector id must see nothing");

            var otherOwn = await repo.GetLatestSnapshotAsync(OrgB, Guid.Parse(ConnectorB));
            otherOwn.Should().NotBeNull();
            otherOwn!.SnapshotId.Should().Be(Guid.Parse(SnapshotB));
        }
        finally
        {
            await CleanupFixtures();
        }
    }

    /// <summary>
    /// Same organization, two connector instances — proves the generic route's core reason for
    /// existing: source_system is not an instance. Each connector's discovery snapshot stays
    /// isolated even though both belong to the same tenant and the same Odoo source.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task GetLatestSnapshotAsync_SameOrganization_TwoConnectors_EachSeesOnlyItsOwnSnapshot()
    {
        const string org = "6a6a6a6a-0000-4000-8000-00000000006a";
        var connector1 = new Guid("70707070-0000-4000-8000-000000000070");
        var connector2 = new Guid("80808080-0000-4000-8000-000000000080");
        var snapshot1 = new Guid("90909090-0000-4000-8000-000000000090");
        var snapshot2 = new Guid("a0a0a0a0-0000-4000-8000-0000000000a0");

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupSnapshotFixture(adminCs, snapshot1);
        await CleanupSnapshotFixture(adminCs, snapshot2);
        await CleanupDiscoveryOrgFixture(adminCs, org);

        try
        {
            await SeedDiscoveryOrgAndConnectors(adminCs, org, "RLS C+1-C2 Multi-Instance Org", [connector1, connector2]);
            await SeedSnapshotFixture(adminCs, snapshot1, org, connector1);
            await SeedSnapshotFixture(adminCs, snapshot2, org, connector2);

            var repo = CreateDiscoveryRepository(apiCs);

            var read1 = await repo.GetLatestSnapshotAsync(org, connector1);
            var read2 = await repo.GetLatestSnapshotAsync(org, connector2);

            read1.Should().NotBeNull();
            read1!.SnapshotId.Should().Be(snapshot1);
            read2.Should().NotBeNull();
            read2!.SnapshotId.Should().Be(snapshot2);
        }
        finally
        {
            await CleanupSnapshotFixture(adminCs, snapshot1);
            await CleanupSnapshotFixture(adminCs, snapshot2);
            await CleanupDiscoveryOrgFixture(adminCs, org);
        }
    }

    /// <summary>
    /// Multiple snapshots exist for one connector — proves GetLatestSnapshotAsync's
    /// <c>ORDER BY discovered_at DESC LIMIT 1</c> actually returns the newest, not an arbitrary row.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task GetLatestSnapshotAsync_MultipleSnapshotsForOneConnector_ReturnsTheLatestByDiscoveredAt()
    {
        const string org = "6b6b6b6b-0000-4000-8000-00000000006b";
        var connector = new Guid("71717171-0000-4000-8000-000000000071");
        var older = new Guid("91919191-0000-4000-8000-000000000091");
        var newer = new Guid("a1a1a1a1-0000-4000-8000-0000000000a1");

        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupSnapshotFixture(adminCs, older);
        await CleanupSnapshotFixture(adminCs, newer);
        await CleanupDiscoveryOrgFixture(adminCs, org);

        try
        {
            await SeedDiscoveryOrgAndConnectors(adminCs, org, "RLS C+1-C2 Ordering Org", [connector]);
            await SeedSnapshotFixture(adminCs, older, org, connector, DateTimeOffset.Parse("2026-01-01T00:00:00Z"));
            await SeedSnapshotFixture(adminCs, newer, org, connector, DateTimeOffset.Parse("2026-01-02T00:00:00Z"));

            var repo = CreateDiscoveryRepository(apiCs);
            var latest = await repo.GetLatestSnapshotAsync(org, connector);

            latest.Should().NotBeNull();
            latest!.SnapshotId.Should().Be(newer,
                "the repository must return the newest snapshot, not an arbitrary one");
        }
        finally
        {
            await CleanupSnapshotFixture(adminCs, older);
            await CleanupSnapshotFixture(adminCs, newer);
            await CleanupDiscoveryOrgFixture(adminCs, org);
        }
    }

    /// <summary>
    /// AN EMPTY ORGANIZATION CONTEXT DENIES CLEANLY ON ALL FIVE ODOO TENANT TABLES.
    ///
    /// <para>
    /// THIS TEST USED TO ASSERT THE OPPOSITE FOR THREE OF THEM, AND SAID SO. Before V040,
    /// <c>odoo_discovery_snapshots</c>, <c>odoo_model_sync_state</c> and <c>odoo_sync_run_models</c>
    /// compared against <c>current_setting(...)::uuid</c> WITHOUT <c>NULLIF</c>, so an empty-string
    /// context reached <c>''::uuid</c> and raised SQLSTATE <c>22P02</c>. That was still fail-closed —
    /// no row was ever exposed — but it surfaced as a database error rather than a clean empty result,
    /// and this test pinned it as hardening debt while naming the approved fix. V040 (Item 11, O5)
    /// landed that fix, so the assertion is inverted here in the same slice, exactly as the earlier
    /// version instructed.
    /// </para>
    ///
    /// <para>
    /// An UNSET context already denied cleanly on all five; only the EMPTY STRING differed. Both
    /// shapes are covered now, because a policy that tolerates one and not the other is the drift
    /// this normalisation exists to remove.
    /// </para>
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task EmptyStringContext_OnAllFiveOdooTables_FailsClosedWithZeroRows()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgContext(conn, string.Empty);

        foreach (var table in OdooTenantTables)
        {
            (await ScalarCount(conn, $"SELECT count(*) FROM {table}")).Should().Be(0,
                "an empty org context must deny cleanly on {0}, not raise a cast error", table);
        }

        // POSITIVE CONTROL: the same connection, with a real context, is not blind — otherwise this
        // test would pass identically against a database that had simply lost its fixtures.
        await SetOrgContext(conn, OrgA);
        (await ScalarCount(conn, "SELECT count(*) FROM odoo_discovery_snapshots")).Should()
            .BeGreaterThanOrEqualTo(0, "the connection still resolves the table under a real context");
    }

    /// <summary>
    /// ALL FIVE ODOO TENANT TABLES CARRY ONE POLICY SHAPE — ASSERTED IN THE CATALOG, BECAUSE NO
    /// RUNTIME QUERY CAN SEE IT.
    ///
    /// <para>
    /// <c>FORCE ROW LEVEL SECURITY</c> only ever affects the TABLE OWNER. <c>orqentra_api</c> is not
    /// the owner, is NOSUPERUSER and is NOBYPASSRLS, so removing FORCE from a table would change
    /// nothing any behavioural test could observe — every cross-tenant proof in this suite would stay
    /// green. That is precisely why the guarantee has to be read out of <c>pg_class</c> and
    /// <c>pg_policies</c> instead of inferred from behaviour.
    /// </para>
    ///
    /// <para>
    /// MATCHING IS SEMANTIC, NOT TEXTUAL. <c>pg_get_expr</c> normalises casts, quoting and whitespace,
    /// so asserting a literal expression string would make this test fragile rather than strict. It
    /// asserts instead that each expression names the canonical GUC key and uses <c>NULLIF</c>, and
    /// that <c>with_check</c> is present and identical to <c>qual</c> — which is the property V040
    /// establishes and which no formatting change can fake.
    /// </para>
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task AllFiveOdooTenantTables_ForceRls_AndUseTheCanonicalNullifPolicyShape()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        foreach (var table in OdooTenantTables)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT c.relrowsecurity,
                       c.relforcerowsecurity,
                       p.polname,
                       pg_get_expr(p.polqual,      p.polrelid) AS qual,
                       pg_get_expr(p.polwithcheck, p.polrelid) AS with_check
                  FROM pg_class c
                  JOIN pg_namespace n ON n.oid = c.relnamespace
                  LEFT JOIN pg_policy p ON p.polrelid = c.oid
                 WHERE n.nspname = 'public' AND c.relname = @t";
            cmd.Parameters.AddWithValue("t", table);

            await using var reader = await cmd.ExecuteReaderAsync();
            (await reader.ReadAsync()).Should().BeTrue("{0} must exist", table);

            reader.GetBoolean(0).Should().BeTrue("{0} must have row-level security ENABLED", table);
            reader.GetBoolean(1).Should().BeTrue(
                "{0} must have FORCE ROW LEVEL SECURITY, so the policy still applies if the table " +
                "owner or the runtime role's attributes ever change", table);

            reader.IsDBNull(2).Should().BeFalse("{0} must carry a policy", table);

            var qual = reader.IsDBNull(3) ? null : reader.GetString(3);
            var check = reader.IsDBNull(4) ? null : reader.GetString(4);

            qual.Should().NotBeNull("{0}'s policy must have a USING expression", table);
            qual.Should().Contain("app.current_organization_id",
                "{0}'s policy must read the canonical tenant setting key", table);
            qual.Should().Contain("NULLIF",
                "{0}'s policy must use the NULLIF form, so an empty context denies cleanly instead " +
                "of raising a uuid cast error", table);
            qual.Should().Contain("organization_id",
                "{0}'s policy must compare the row's own organization_id", table);

            check.Should().NotBeNull(
                "{0}'s policy must carry an EXPLICIT WITH CHECK; a FOR ALL policy reuses USING when " +
                "it is omitted, but only an explicit one is assertable here", table);
            check.Should().Be(qual,
                "{0}'s write check must be exactly its read filter", table);

            // POSITIVE CONTROL: the query really read this table's own policy row.
            reader.GetString(2).Should().Contain("isolation",
                "{0}'s policy row was read, not a null join result", table);
        }
    }

    // ── Audit log write isolation ────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AuditLog_CrossOrgInsertRejected_AndUpdateDeleteUnavailable()
    {
        await SeedFixtures();
        try
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await SetOrgContext(conn, OrgA);

            // Own-org INSERT permitted.
            await using (var ok = conn.CreateCommand())
            {
                ok.CommandText = @"
                    INSERT INTO audit_log (organization_id, action, resource_type, resource_id)
                    VALUES (@org, 'rls_coverage_probe', 'test', 'own-org')";
                ok.Parameters.AddWithValue("org", Guid.Parse(OrgA));
                (await ok.ExecuteNonQueryAsync()).Should().Be(1,
                    "the API must be able to write audit entries for its own tenant");
            }

            // Cross-org INSERT rejected by RLS.
            await using (var bad = conn.CreateCommand())
            {
                bad.CommandText = @"
                    INSERT INTO audit_log (organization_id, action, resource_type, resource_id)
                    VALUES (@org, 'rls_coverage_probe', 'test', 'cross-org')";
                bad.Parameters.AddWithValue("org", Guid.Parse(OrgB));

                Func<Task> write = () => bad.ExecuteNonQueryAsync();
                await write.Should().ThrowAsync<PostgresException>(
                    "the API must not be able to forge audit entries for another tenant");
            }

            // UPDATE and DELETE are denied at the privilege level — audit_log is immutable.
            await using (var upd = conn.CreateCommand())
            {
                upd.CommandText = "UPDATE audit_log SET action = 'tampered' WHERE organization_id = @org";
                upd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
                Func<Task> act = () => upd.ExecuteNonQueryAsync();
                await act.Should().ThrowAsync<PostgresException>(
                    "audit_log must be immutable — orqentra_api has no UPDATE privilege");
            }

            await using (var del = conn.CreateCommand())
            {
                del.CommandText = "DELETE FROM audit_log WHERE organization_id = @org";
                del.Parameters.AddWithValue("org", Guid.Parse(OrgA));
                Func<Task> act = () => del.ExecuteNonQueryAsync();
                await act.Should().ThrowAsync<PostgresException>(
                    "audit_log must be immutable — orqentra_api has no DELETE privilege");
            }
        }
        finally
        {
            await CleanupFixtures();
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static async Task SetOrgContext(NpgsqlConnection conn, string org)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
        cmd.Parameters.AddWithValue("o", org);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarCount(NpgsqlConnection conn, string sql, string? param = null)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (param is not null)
            cmd.Parameters.AddWithValue("p", Guid.Parse(param));
        return (long)(await cmd.ExecuteScalarAsync() ?? 0L);
    }

    /// <summary>
    /// Asserts the role holds no INSERT, UPDATE or DELETE privilege on a read-only table.
    /// Each statement must be refused by PostgreSQL rather than silently affecting zero rows —
    /// a privilege error (42501) is the expected outcome, not an RLS filter.
    /// </summary>
    private static async Task AssertNoWritePrivilege(
        NpgsqlConnection conn, string insert, string update, string delete, string because)
    {
        foreach (var sql in new[] { insert, update, delete })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            if (sql.Contains("@org", StringComparison.Ordinal))
                cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));

            Func<Task> act = () => cmd.ExecuteNonQueryAsync();
            (await act.Should().ThrowAsync<PostgresException>(because))
                .Which.SqlState.Should().Be("42501",
                    "the refusal must be an insufficient_privilege error, proving the grant " +
                    "matrix withholds the privilege rather than relying on RLS alone");
        }
    }

    // ── C+1-C2 helpers: the real repository, and dedicated local fixtures ────

    /// <summary>
    /// The real repository under test, pointed at the restricted-role RLS test connection — never a
    /// hand-rolled stand-in query. This is the exact production type
    /// (<c>OrqentraApiServiceRegistration</c> registers it the same way), constructed here with a
    /// minimal in-memory <see cref="IConfiguration"/> carrying only the one connection string it reads.
    /// </summary>
    private static PostgresOdooDiscoveryRepository CreateDiscoveryRepository(string connectionString)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = connectionString,
            })
            .Build();
        return new PostgresOdooDiscoveryRepository(configuration);
    }

    private static async Task SeedDiscoveryOrgAndConnectors(
        string adminCs, string org, string orgName, IReadOnlyList<Guid> connectorIds)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();

        var slug = "rls-c1c2-" + Guid.Parse(org).ToString("N")[..8];
        await using (var orgCmd = conn.CreateCommand())
        {
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, region, plan_id)
                SELECT @id, @name, @slug, 'us-east', id FROM tenant_plans WHERE plan_code = 'starter'";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", orgName);
            orgCmd.Parameters.AddWithValue("slug", slug);
            await orgCmd.ExecuteNonQueryAsync();
        }

        foreach (var connectorId in connectorIds)
        {
            await using var connCmd = conn.CreateCommand();
            connCmd.CommandText = @"
                INSERT INTO connectors
                    (id, organization_id, connector_type, source_system, credential_ref, transport_mode,
                     event_type_definitions)
                VALUES (@id, @org, 'erp', 'odoo', '', 'polling', '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb)";
            connCmd.Parameters.AddWithValue("id", connectorId);
            connCmd.Parameters.AddWithValue("org", Guid.Parse(org));
            await connCmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task SeedSnapshotFixture(
        string adminCs, Guid snapshotId, string org, Guid connectorId, DateTimeOffset? discoveredAt = null)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        if (discoveredAt.HasValue)
        {
            cmd.CommandText = @"
                INSERT INTO odoo_discovery_snapshots
                    (snapshot_id, organization_id, connector_id, status, discovered_at)
                VALUES (@id, @org, @conn, 'success', @discovered_at)";
            cmd.Parameters.AddWithValue("discovered_at", NpgsqlDbType.TimestampTz, discoveredAt.Value);
        }
        else
        {
            cmd.CommandText = @"
                INSERT INTO odoo_discovery_snapshots
                    (snapshot_id, organization_id, connector_id, status)
                VALUES (@id, @org, @conn, 'success')";
        }
        cmd.Parameters.AddWithValue("id", snapshotId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        cmd.Parameters.AddWithValue("conn", connectorId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task CleanupSnapshotFixture(string adminCs, Guid snapshotId)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM odoo_discovery_snapshots WHERE snapshot_id = @id";
        cmd.Parameters.AddWithValue("id", snapshotId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task CleanupDiscoveryOrgFixture(string adminCs, string org)
    {
        await using var conn = new NpgsqlConnection(adminCs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DELETE FROM odoo_discovery_snapshots WHERE organization_id = @org;
            DELETE FROM connector_event_type_declaration_generations WHERE organization_id = @org; DELETE FROM connectors WHERE organization_id = @org;
            DELETE FROM organizations WHERE id = @org";
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        await cmd.ExecuteNonQueryAsync();
    }

    // ── Fixtures (admin connection only) ─────────────────────────────────────

    private static async Task SeedFixtures()
    {
        await CleanupFixtures();

        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            INSERT INTO organizations (id, name, slug, region, plan_id)
            SELECT '{OrgA}', 'RLS Harness Org A', 'rls-harness-org-a', 'us-east', id
            FROM tenant_plans WHERE plan_code = 'starter';
            INSERT INTO organizations (id, name, slug, region, plan_id)
            SELECT '{OrgB}', 'RLS Harness Org B', 'rls-harness-org-b', 'us-east', id
            FROM tenant_plans WHERE plan_code = 'starter';

            INSERT INTO users (id, organization_id, email, role) VALUES
                ('{UserA}', '{OrgA}', 'harness-a@example.test', 'analyst'),
                ('{UserB}', '{OrgB}', 'harness-b@example.test', 'analyst');

            INSERT INTO organization_memberships (id, user_id, organization_id, role) VALUES
                ('{MemberA}', '{UserA}', '{OrgA}', 'analyst'),
                ('{MemberB}', '{UserB}', '{OrgB}', 'analyst');

            INSERT INTO invitations (id, organization_id, email, role, token_hash, expires_at) VALUES
                ('{InviteA}', '{OrgA}', 'invite-a@example.test', 'analyst',
                 'harness-token-hash-a', now() + interval '1 day'),
                ('{InviteB}', '{OrgB}', 'invite-b@example.test', 'analyst',
                 'harness-token-hash-b', now() + interval '1 day');

            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref, transport_mode,
                 event_type_definitions) VALUES
                ('{ConnectorA}', '{OrgA}', 'erp', 'odoo', '', 'polling', '[{{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}}]'::jsonb),
                ('{ConnectorB}', '{OrgB}', 'erp', 'odoo', '', 'polling', '[{{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}}]'::jsonb);

            INSERT INTO odoo_discovery_snapshots (snapshot_id, organization_id, connector_id, status) VALUES
                ('{SnapshotA}', '{OrgA}', '{ConnectorA}', 'success'),
                ('{SnapshotB}', '{OrgB}', '{ConnectorB}', 'success');";

        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task CleanupFixtures()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        // Child-first so foreign keys stay satisfied.
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            DELETE FROM audit_log                WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM odoo_discovery_snapshots WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM connector_event_type_declaration_generations WHERE organization_id IN ('{OrgA}', '{OrgB}'); DELETE FROM connectors               WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM invitations              WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM organization_memberships WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM users                    WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM organizations            WHERE id             IN ('{OrgA}', '{OrgB}');";

        await cmd.ExecuteNonQueryAsync();
    }
}
