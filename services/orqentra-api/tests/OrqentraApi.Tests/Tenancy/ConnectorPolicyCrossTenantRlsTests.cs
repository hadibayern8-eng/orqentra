using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OrqentraApi.Connectors;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Phase D3D — real-PostgreSQL proof that adding role authorization did NOT weaken tenant isolation,
/// as the actual non-superuser, non-BYPASSRLS <c>orqentra_api</c> role.
///
/// THE HAZARD D3D COULD HAVE INTRODUCED
///
/// A role check is a new gate in front of the tenant lookup, and a careless one changes what a
/// caller can infer. If authorization ran AFTER the lookup — or if the lookup resolved a connector
/// globally before checking ownership — then "403 you don't own this" and "404 no such connector"
/// would differ, and the difference would be an existence oracle for other tenants' connectors.
///
/// The design avoids that by ordering: policy first, tenant lookup second. An insufficient role is
/// refused identically for every id, and a SUFFICIENT role still cannot see across the boundary
/// because the lookup itself is tenant-scoped. This suite proves the second half against the real
/// database, for each policy class, WITH POSITIVE CONTROLS — without them an empty result proves
/// nothing about isolation.
///
/// Runs only against the disposable RLS test database; connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorPolicyCrossTenantRlsTests
{
    private const string OrgA = "d4a1d4a1-0000-4000-8000-0000000000a1";
    private const string OrgB = "d4b2d4b2-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("d4c1d4c1-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorB = new("d4c2d4c2-0000-4000-8000-0000000000b2");

    // ── READ-class data access ────────────────────────────────────────────────

    /// <summary>
    /// The lookup behind every ConnectorRead route. Each tenant sees exactly its own connector; the
    /// other's is indistinguishable from absent.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ReadClassLookup_IsTenantScopedWithPositiveControls()
    {
        await WithFixtureAsync(async repo =>
        {
            // POSITIVE CONTROLS: each tenant can genuinely reach its own row, so the negatives below
            // are isolation rather than a broken query.
            (await repo.FindAsync(ConnectorA, OrgA)).Should().NotBeNull(
                "Org A must be able to read its own connector");
            (await repo.FindAsync(ConnectorB, OrgB)).Should().NotBeNull(
                "Org B must be able to read its own connector");

            (await repo.FindAsync(ConnectorB, OrgA)).Should().BeNull(
                "Org B's connector must read as absent under Org A's context");
            (await repo.FindAsync(ConnectorA, OrgB)).Should().BeNull();

            // A cross-tenant id and a wholly invented id are the same answer.
            (await repo.FindAsync(Guid.NewGuid(), OrgA)).Should().BeNull();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ReadClassList_ReturnsOnlyTheCallersOwnTenant()
    {
        await WithFixtureAsync(async repo =>
        {
            var a = await repo.ListByOrgAsync(OrgA);
            var b = await repo.ListByOrgAsync(OrgB);

            a.Should().ContainSingle().Which.ConnectorId.Should().Be(ConnectorA);
            b.Should().ContainSingle().Which.ConnectorId.Should().Be(ConnectorB);

            a.Should().NotContain(x => x.ConnectorId == ConnectorB);
            b.Should().NotContain(x => x.ConnectorId == ConnectorA);
        });
    }

    // ── OPERATE-class data access ─────────────────────────────────────────────

    /// <summary>
    /// Operate routes resolve the connector before touching a credential or an external system. A
    /// manager in Org A holds the Operate role, yet must still be unable to operate Org B's
    /// connector — authorization and tenancy are independent controls, and this proves the second
    /// still holds once the first passes.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task OperateClassResolution_CannotReachAnotherTenantsConnector()
    {
        await WithFixtureAsync(async repo =>
        {
            (await repo.FindAsync(ConnectorA, OrgA)).Should().NotBeNull("positive control");

            var crossTenant = await repo.FindAsync(ConnectorB, OrgA);
            crossTenant.Should().BeNull(
                "an Operate-authorized caller in Org A must not resolve Org B's connector, so no " +
                "credential of Org B's can ever be exercised");
        });
    }

    // ── MANAGE-class data access ──────────────────────────────────────────────

    /// <summary>
    /// The write path. An admin of Org A must not be able to mutate Org B's connector row even
    /// though the admin role satisfies ConnectorManage everywhere.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ManageClassWrite_CannotMutateAnotherTenantsConnector()
    {
        await WithFixtureAsync(async repo =>
        {
            var before = await ReadPollingIntervalAsync(ConnectorB);

            // A direct UPDATE as the runtime role, under Org A's context, targeting Org B's row.
            var affected = await RawUpdateAsync(
                OrgA, ConnectorB, "polling_interval_sec = 999");

            affected.Should().Be(0, "RLS must refuse a cross-tenant write outright");
            (await ReadPollingIntervalAsync(ConnectorB)).Should().Be(before,
                "Org B's connector must be byte-for-byte untouched");

            // POSITIVE CONTROL: the same statement against the caller's OWN row succeeds, proving
            // the zero above is isolation and not a malformed statement.
            var own = await RawUpdateAsync(OrgA, ConnectorA, "polling_interval_sec = 777");
            own.Should().Be(1, "the identical write must succeed within the caller's own tenant");
            (await ReadPollingIntervalAsync(ConnectorA)).Should().Be(777);
        });
    }

    /// <summary>
    /// With no tenant context on the connection, RLS must yield nothing at all. This is the
    /// fail-closed floor beneath every policy: even a correctly authorized role reaches no data if
    /// the tenant context was never established.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task WithoutTenantContext_NoConnectorIsVisibleToAnyRole()
    {
        await WithFixtureAsync(async _ =>
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM connectors";
            var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());

            count.Should().Be(0, "a missing tenant context must fail closed, never fall open");
        });
    }

    /// <summary>
    /// The runtime role posture every one of these proofs depends on. If it were SUPERUSER or
    /// BYPASSRLS, every isolation assertion above would pass for the wrong reason.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheRuntimeRole_IsNonSuperuserAndNonBypassRls()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetBoolean(0).Should().BeFalse("the runtime role must not be SUPERUSER");
        reader.GetBoolean(1).Should().BeFalse("the runtime role must not have BYPASSRLS");
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static async Task WithFixtureAsync(Func<PostgresConnectorRepository, Task> body)
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        await CleanupAsync(adminCs);
        await SeedAsync(adminCs);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            })
            .Build();

        try { await body(new PostgresConnectorRepository(config)); }
        finally { await CleanupAsync(adminCs); }
    }

    private static async Task<int> RawUpdateAsync(string org, Guid connectorId, string setClause)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using (var ctx = conn.CreateCommand())
        {
            ctx.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
            ctx.Parameters.AddWithValue("o", org);
            await ctx.ExecuteNonQueryAsync();
        }

        await using var cmd = conn.CreateCommand();
        // Deliberately WITHOUT an organization predicate: this asks RLS alone to refuse, which is
        // what makes the zero meaningful rather than a WHERE clause filtering the row out.
        cmd.CommandText = $"UPDATE connectors SET {setClause} WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        return await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<int> ReadPollingIntervalAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT polling_interval_sec FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync());
    }

    private static async Task SeedAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var orgCmd = conn.CreateCommand();
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o
                 LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", $"D3D Fixture Org {org[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"d3d-fixture-{org[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        foreach (var (connectorId, org) in new[] { (ConnectorA, OrgA), (ConnectorB, OrgB) })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO connectors
                    (id, organization_id, connector_type, source_system, credential_ref,
                     auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                     ues_mapping, retry_policy, rate_limit_policy, version, enabled)
                VALUES
                    (@id, @org, 'erp', 'odoo', @cref,
                     'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                     '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true)";
            cmd.Parameters.AddWithValue("id", connectorId);
            cmd.Parameters.AddWithValue("org", Guid.Parse(org));
            cmd.Parameters.AddWithValue("cref",
                $"vault:secret/orqentra/development/organizations/{org}/connectors/{connectorId}");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { ConnectorA, ConnectorB });
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM organizations WHERE id = ANY(@orgs)";
            cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
