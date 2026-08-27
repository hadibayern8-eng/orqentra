using FluentAssertions;
using Npgsql;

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
                        (organization_id, connector_type, source_system, credential_ref, transport_mode)
                    VALUES (@org, 'erp', 'odoo', '', 'polling')";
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

    /// <summary>
    /// Pins the CURRENT empty-string behaviour of the three Odoo policies that use
    /// <c>current_setting(...)::uuid</c> without <c>NULLIF</c>.
    ///
    /// <para>
    /// An unset context yields NULL and denies cleanly. An EMPTY-STRING context instead reaches
    /// <c>''::uuid</c> and raises SQLSTATE <c>22P02</c> (invalid_text_representation). That is
    /// still fail-closed — no row is ever exposed — but it surfaces as a database error rather
    /// than a clean empty result.
    /// </para>
    ///
    /// <para>
    /// This is recorded as hardening debt, NOT a cutover blocker. The approved fix is a future
    /// forward migration normalising these three policies to the
    /// <c>NULLIF(current_setting(...), '')::uuid</c> form used by every other tenant table and
    /// adding FORCE ROW LEVEL SECURITY. That migration is deliberately not part of the runtime
    /// role cutover. When it lands, this test must be updated to expect zero rows.
    /// </para>
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task EmptyStringContext_NonNullifOdooPolicies_FailClosedWith22P02()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgContext(conn, string.Empty);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM odoo_discovery_snapshots";

        var act = () => cmd.ExecuteScalarAsync();
        (await act.Should().ThrowAsync<PostgresException>(
                "an empty org context must never return tenant rows"))
            .Which.SqlState.Should().Be("22P02",
                "current behaviour is a uuid cast failure; this is fail-closed hardening debt " +
                "to be resolved by a future NULLIF + FORCE migration, not by this cutover");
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
                (id, organization_id, connector_type, source_system, credential_ref, transport_mode) VALUES
                ('{ConnectorA}', '{OrgA}', 'erp', 'odoo', '', 'polling'),
                ('{ConnectorB}', '{OrgB}', 'erp', 'odoo', '', 'polling');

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
            DELETE FROM connectors               WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM invitations              WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM organization_memberships WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM users                    WHERE organization_id IN ('{OrgA}', '{OrgB}');
            DELETE FROM organizations            WHERE id             IN ('{OrgA}', '{OrgB}');";

        await cmd.ExecuteNonQueryAsync();
    }
}
