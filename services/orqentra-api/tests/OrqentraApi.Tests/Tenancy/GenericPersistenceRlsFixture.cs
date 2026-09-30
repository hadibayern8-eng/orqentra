using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Shared fixture for the four V038 suites: two organizations, three connectors (two in the same
/// organization so connector-level isolation can be tested where RLS cannot help), and factory methods
/// that build the REAL repositories against the restricted orqentra_api connection.
///
/// Seeding runs as the ADMIN connection because the fixture creates other tenants' rows, which is
/// exactly what the restricted role must not be able to do. Every assertion afterwards runs as
/// orqentra_api.
///
/// UUIDs are namespaced to this fixture so the suites can run alongside every other RLS suite in the
/// same disposable database without colliding.
/// </summary>
internal static class GenericPersistenceRlsFixture
{
    public const string OrgA = "f0a10000-0000-4000-8000-0000000000a1";
    public const string OrgB = "f0b20000-0000-4000-8000-0000000000b2";

    /// <summary>Org A's primary connector.</summary>
    public static readonly Guid ConnectorA1 = new("f0c10000-0000-4000-8000-0000000000a1");

    /// <summary>Org A's SECOND connector — the one RLS cannot separate from the first.</summary>
    public static readonly Guid ConnectorA2 = new("f0c10000-0000-4000-8000-0000000000a2");

    /// <summary>Org B's connector.</summary>
    public static readonly Guid ConnectorB1 = new("f0c20000-0000-4000-8000-0000000000b1");

    public const long SeededRevision = 7;

    public static IConfiguration ApiConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            })
            .Build();

    /// <summary>A FRESH instance each call, so a concurrency test really gets a second connection.</summary>
    public static PostgresConnectorSyncStateRepository NewSyncState() => new(ApiConfiguration());

    public static PostgresConnectorDiscoverySnapshotRepository NewDiscovery() => new(ApiConfiguration());

    public static async Task<NpgsqlConnection> OpenApiAsync(string? organizationId = null)
    {
        var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        if (organizationId is not null) await SetContextAsync(conn, organizationId);
        return conn;
    }

    public static async Task<NpgsqlConnection> OpenAdminAsync()
    {
        var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        return conn;
    }

    public static async Task SetContextAsync(NpgsqlConnection conn, string organizationId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET app.current_organization_id = '{Guid.Parse(organizationId)}'";
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Creates the organizations and connectors, then clears every V038 row belonging to them so each
    /// test starts from a known state. Deleting runs as ADMIN on purpose: the runtime role holds no
    /// DELETE on these tables, which is itself asserted elsewhere.
    /// </summary>
    public static async Task ResetAsync()
    {
        await using var conn = await OpenAdminAsync();

        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var orgCmd = conn.CreateCommand();
            // plan_id is NOT NULL with no default, so it is borrowed from an existing row rather than
            // invented — the fixture must not care which plans this database happens to hold.
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", $"V038 Fixture Org {org[..8]}");
            // The two organization GUIDs share their first eight characters, so the slug uses the LAST
            // four to stay unique against organizations_slug_key.
            orgCmd.Parameters.AddWithValue("slug", $"v038-fixture-{org[^4..]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        await InsertConnectorAsync(conn, OrgA, ConnectorA1);
        await InsertConnectorAsync(conn, OrgA, ConnectorA2);
        await InsertConnectorAsync(conn, OrgB, ConnectorB1);

        // TOTAL, not scoped to this fixture's organizations. These four tables are new in V038 and no
        // other suite writes to them, so clearing them completely is safe — and it removes the whole
        // class of cross-run residue, which is otherwise invisible until a deterministic idempotency
        // key from an earlier run collides with a fresh one and a test silently starts from a state
        // its author never wrote. The database is disposable and refuses to be anything else.
        //
        // Children first: the claim and checkpoint foreign keys point at runs, and nothing cascades.
        foreach (var table in new[]
                 {
                     "connector_dispatch_claims", "connector_sync_checkpoints",
                     "connector_discovery_snapshots", "connector_sync_runs",
                 })
        {
            await using var del = conn.CreateCommand();
            del.CommandText = $"DELETE FROM {table}";
            await del.ExecuteNonQueryAsync();
        }
    }

    private static async Task InsertConnectorAsync(
        NpgsqlConnection conn, string organizationId, Guid connectorId)
    {
        await using var cmd = conn.CreateCommand();
        // configuration_schema_version is 1, not NULL: V035's
        // connectors_configuration_revision_has_schema CHECK requires an authoritative revision
        // (> 0) to record WHICH adapter schema it conforms to.
        cmd.CommandText = @"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref,
                 auth_method, transport_mode, event_type_definitions, ues_mapping,
                 retry_policy, rate_limit_policy, version, enabled,
                 configuration, configuration_schema_version, configuration_revision,
                 verified_configuration_revision, health_status, consecutive_failures)
            VALUES
                (@id, @org, 'erp', 'dynamics365_business_central', @cref,
                 'oauth2', 'polling', '[{""event_type"":""sales_order_upserted"",""default_category"":""commercial"",""default_subcategory"":""sales_order"",""default_severity"":""info""},{""event_type"":""inventory_ledger_entry_upserted"",""default_category"":""inventory"",""default_subcategory"":""item_ledger_entry"",""default_severity"":""info""}]'::jsonb, '{}'::jsonb,
                 '{}'::jsonb, '{}'::jsonb, '', true,
                 '{}'::jsonb, 1, @revision, @revision, 'healthy', 0)
            ON CONFLICT (id) DO NOTHING";

        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        // A REFERENCE, never a credential value, and this is a disposable database.
        cmd.Parameters.AddWithValue("cref",
            CredentialReference.Create("development", Guid.Parse(organizationId), connectorId).ToString());
        cmd.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint) { Value = SeededRevision });

        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// A run to hang children off. Uses the repository rather than raw SQL so the suites exercise the
    /// production write path even when they are really testing something else.
    /// </summary>
    public static Task<Guid> BeginRunAsync(string organizationId, Guid connectorId)
        => NewSyncState().BeginRunAsync(
            organizationId, connectorId, ConnectorSyncTrigger.Manual, SeededRevision);

    /// <summary>A 64-character lowercase hex key, deterministic per label so tests can re-address a row.</summary>
    public static string Key(string label)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"v038-fixture:{label}"));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>Asserts the harness really is subject to RLS, so nothing below passes vacuously.</summary>
    public static async Task AssertRestrictedRoleAsync()
    {
        await using var conn = await OpenApiAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT current_user, session_user, r.rolsuper, r.rolbypassrls
              FROM pg_roles r WHERE r.rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetString(0).Should().Be("orqentra_api");
        reader.GetString(1).Should().Be("orqentra_api",
            "a SET ROLE would make every isolation claim below prove something about the wrong role");
        reader.GetBoolean(2).Should().BeFalse("a superuser is not subject to RLS");
        reader.GetBoolean(3).Should().BeFalse("a BYPASSRLS role is not subject to RLS");
    }
}
