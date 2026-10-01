using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// THE MANDATORY REAL-POSTGRESQL GATE FOR THE DISCOVERY CUTOVER.
///
/// Discovery is the first live operational consumer to move onto the generic operational
/// orchestrator, so the whole live path must be proven against a real database as the ACTUAL
/// restricted runtime role — not against in-memory doubles that cannot model a privilege boundary.
///
/// THE SHARED FACTORY CANNOT PROVE THIS, AND WOULD SILENTLY PROVE THE WRONG THING.
/// <c>ApiWebApplicationFactory</c> substitutes <c>InMemoryOdooDiscoveryService</c>,
/// <c>InMemoryConnectorRepository</c>, a singleton discovery repository and a no-op Odoo client
/// factory. A test built on it would exercise none of the cutover. It is also <c>sealed</c>, and its
/// <c>CreateHost</c> runs AFTER <c>WithWebHostBuilder</c>, so deriving from it would inherit those
/// swaps regardless. Hence a dedicated factory, plus
/// <see cref="TheHost_ResolvesTheProductionDiscoveryChain"/>, which asserts the production graph
/// POSITIVELY rather than trusting the absence of an override.
///
/// ONLY THE TWO EXTERNAL SEAMS ARE FAKED — the credential store and the Odoo network client.
/// Everything from the JWT down to PostgreSQL is production wiring: the authenticated HTTP pipeline,
/// tenant resolution, <c>ConnectorExecutionController</c>, <c>OdooConnectorAdapter</c>,
/// <c>OdooDiscoveryService</c>, <c>ConnectorOperationOrchestrator</c>,
/// <c>ConnectorExecutionEligibilityService</c>, <c>PostgresConnectorRepository</c>,
/// <c>OdooDiscoveryExecutor</c> and <c>PostgresOdooDiscoveryRepository</c>.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class DiscoveryCutoverLiveRlsTests
{
    private const string OrgA = "dc11dc11-0000-4000-8000-0000000000a1";
    private const string OrgB = "dc22dc22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA1 = new("dc33dc33-0000-4000-8000-0000000000a3");
    private static readonly Guid ConnectorA2 = new("dc44dc44-0000-4000-8000-0000000000a4");
    private static readonly Guid ConnectorB1 = new("dc55dc55-0000-4000-8000-0000000000b5");

    private const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;

    // ── A. ELIGIBLE: the live route runs and persists ─────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task GenericActive_RunsDiscoveryAndPersistsTheSnapshotUnderTheExactConnector()
    {
        await WithFixtureAsync(async factory =>
        {
            // GenericActive: epoch 5, verified 5.
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/discovery", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await StatusOfAsync(response)).Should().Be("succeeded");

            factory.Clients.CreateCalls.Should().BeGreaterThan(0, "the source really was reached");
            factory.Secrets.HasSecretCalls.Should().Be(1, "the approved credential was resolved");

            // THE DATABASE. Read back as the RUNTIME role, which holds SELECT on this table — so
            // this is proof under the same privileges production runs with.
            var snapshots = await ReadSnapshotsAsRuntimeRoleAsync(OrgA, ConnectorA1);
            snapshots.Should().HaveCount(1, "exactly one snapshot row landed");
            snapshots[0].Status.Should().Be("success");
            snapshots[0].OdooVersion.Should().Be("17.0");
        });
    }

    // ── B/C/D/K/L. BLOCKED: nothing is reached, nothing is written ────────────

    public static TheoryData<string, long, long?, bool, int> BlockedStates() => new()
    {
        // description, revision, verified, pendingMarker, schemaVersion
        { "GenericInitialUnverified", 7L, null, false, Schema },
        { "GenericUnverifiedUpdate", 6L, 5L, false, Schema },
        // V036 forbids a pending marker on a row whose CURRENT epoch is verified
        // (connectors_pending_secret_mutation_not_verified), so a legitimate RecoveryRequired row
        // has verified < revision. The marker outranks everything regardless.
        { "RecoveryRequired (pending secret mutation)", 6L, 5L, true, Schema },
        { "SchemaUnsupported", 5L, 5L, false, 999 },
    };

    [RequiresBothRlsConnectionsTheory]
    [MemberData(nameof(BlockedStates))]
    public async Task ABlockedConnector_ReachesNoVaultNoNetworkAndWritesNoSnapshot(
        string description, long revision, long? verified, bool pending, int schemaVersion)
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision, verified,
                pendingMarker: pending, schemaVersion: schemaVersion);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/discovery", null);

            // The wire is UNCHANGED by the cutover: a state block is 200 with status "failed".
            response.StatusCode.Should().Be(HttpStatusCode.OK, description);
            (await StatusOfAsync(response)).Should().Be("failed", description);

            factory.Secrets.HasSecretCalls.Should().Be(0,
                "{0}: no Vault contact for a connector the gate refused", description);
            factory.Clients.CreateCalls.Should().Be(0,
                "{0}: no network for a connector the gate refused", description);

            var snapshots = await ReadSnapshotsAsRuntimeRoleAsync(OrgA, ConnectorA1);
            snapshots.Should().BeEmpty("{0}: a refused run persists nothing", description);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ACredentialReferenceThatCannotBeResolved_IsBlockedBeforeTheExecutor()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5,
                credentialRef: "not-a-canonical-reference");

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/discovery", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await StatusOfAsync(response)).Should().Be("failed");

            // THE DISTINCTION THAT MUST NOT COLLAPSE: a structurally invalid reference is refused
            // by eligibility and never asks the credential store. A VALID reference whose secret is
            // absent is admitted and does ask — that case is covered in the focused suite.
            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
            (await ReadSnapshotsAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().BeEmpty();
        });
    }

    // ── E/F. LEGACY FALLBACK through the generic gate ─────────────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData(0L, "LegacyManaged")]
    [InlineData(1L, "LegacyAdoptionCandidate")]
    public async Task ASourceManagedFallback_RunsThroughTheGenericGate(
        long revision, string description)
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision, verified: null,
                legacySnapshot: true);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/discovery", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK, description);
            (await StatusOfAsync(response)).Should().Be("succeeded", description);

            factory.Clients.LastBaseUrl.Should().Be("https://legacy.example.com",
                "{0}: the executor received the FALLBACK configuration and cannot tell it is one",
                description);

            (await ReadSnapshotsAsRuntimeRoleAsync(OrgA, ConnectorA1))
                .Should().HaveCount(1, description);
        });
    }

    // ── G. Two connectors in one organization ─────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task DiscoveryForOneConnector_LeavesTheSiblingUntouched()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            await SeedConnectorAsync(OrgA, ConnectorA2, revision: 5, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/discovery", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            (await ReadSnapshotsAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().HaveCount(1);
            (await ReadSnapshotsAsRuntimeRoleAsync(OrgA, ConnectorA2)).Should().BeEmpty(
                "source_system selects CODE; connector_id selects DATA");
        });
    }

    // ── H. Cross-tenant ───────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantConnectorId_Is404_AndWritesNothingForEitherTenant()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgB, ConnectorB1, revision: 5, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);   // authenticated as the WRONG tenant
            var response = await client.PostAsync($"/v1/connectors/{ConnectorB1}/discovery", null);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound,
                "another tenant's connector is indistinguishable from one that does not exist");

            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
            (await ReadSnapshotsAsAdminAsync(ConnectorB1)).Should().BeEmpty();
        });
    }

    // ── J. Deletion race → 404, not a failed snapshot ─────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ADeletionRaceAfterIdResolution_Is404_NotAFailedSnapshot()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);

            // The row is removed before the request, so the controller's own tenant lookup misses
            // too. The point of the assertion is the OUTCOME: the cutover must not have converted
            // a not-found into HTTP 200 with a failure body anywhere on the path.
            await DeleteConnectorAsync(ConnectorA1);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/discovery", null);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
            (await ReadSnapshotsAsAdminAsync(ConnectorA1)).Should().BeEmpty();
        });
    }

    // ── I. Runtime role posture, from the database's own answer ───────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheRuntimeRole_IsTheRestrictedOrqentraApiRole()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT session_user, current_user, r.rolsuper, r.rolbypassrls
              FROM pg_roles r
             WHERE r.rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetString(0).Should().Be("orqentra_api", "session_user");
        reader.GetString(1).Should().Be("orqentra_api", "current_user");
        reader.GetBoolean(2).Should().BeFalse("a superuser would bypass every policy");
        reader.GetBoolean(3).Should().BeFalse("BYPASSRLS would make tenant isolation untestable");
    }

    // ── Composition, asserted positively ──────────────────────────────────────

    /// <summary>
    /// Proves the host resolves the PRODUCTION discovery chain. Absence of an override proves
    /// nothing — the shared factory demonstrates exactly how easily a substitution can make a live
    /// path look proven while testing a double.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public void TheHost_ResolvesTheProductionDiscoveryChain()
    {
        using var factory = new DiscoveryLiveRlsFactory();
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<IConnectorOperationOrchestrator<
                OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>>()
            .Should().BeOfType<ConnectorOperationOrchestrator<
                OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>>();

        sp.GetRequiredService<IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>>()
            .Should().BeOfType<OdooDiscoveryExecutor>();

        sp.GetRequiredService<IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>>()
            .Should().BeOfType<ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>>();

        sp.GetRequiredService<IConnectorConfigurationRepository>()
            .Should().BeOfType<PostgresConnectorRepository>();
        sp.GetRequiredService<IConnectorRepository>()
            .Should().BeOfType<PostgresConnectorRepository>();

        sp.GetRequiredService<IOdooDiscoveryService>().Should().BeOfType<OdooDiscoveryService>();
        sp.GetRequiredService<IOdooDiscoveryRepository>()
            .Should().BeOfType<PostgresOdooDiscoveryRepository>();

        // And the two permitted seams ARE the fakes, so the test is honest about what it replaced.
        sp.GetRequiredService<ISecretStore>().Should().BeOfType<LiveRlsFakeSecretStore>();
        sp.GetRequiredService<IOdooApiClientFactory>()
            .Should().BeOfType<LiveRlsFakeClientFactory>();
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A host on the DISPOSABLE database as the restricted role, with only the external Odoo/Vault
    /// boundary replaced.
    /// </summary>
    private sealed class DiscoveryLiveRlsFactory : WebApplicationFactory<Program>
    {
        public LiveRlsFakeSecretStore Secrets { get; } = new();
        public LiveRlsFakeClientFactory Clients { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Jwt:PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
            builder.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
            builder.UseSetting("ConnectionStrings:Postgres", RlsHarnessEnvironment.ApiConnectionString!);
            // The ingest destination is required configuration with no repository default. It is
            // deliberately unroutable here: this host never dispatches a connector event.
            builder.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            ApiWebApplicationFactory.UseTestIamServiceToken(builder);
            builder.UseSetting("Vault:EnvironmentSegment", "development");
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                // THE ONLY SUBSTITUTIONS: the two genuinely external seams.
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(Secrets);
                // The coordination surface is NOT on the discovery path. Its production factory
                // downcasts ISecretStore to VaultSecretStore, which the fake is not — so it is
                // replaced by a stub that THROWS. If discovery ever reached secret coordination,
                // this host would say so loudly instead of quietly succeeding.
                services.RemoveAll<IConnectorSecretCoordinationStore>();
                services.AddSingleton<IConnectorSecretCoordinationStore>(
                    new UnreachableCoordinationStore());

                services.RemoveAll<IOdooApiClientFactory>();
                services.AddSingleton<IOdooApiClientFactory>(Clients);

                // Same native-librdkafka reason as the shared factory: every extra host builds an
                // AdminClient, and past ~100 hosts the process dies in native memory mid-run.
                foreach (var descriptor in services
                             .Where(d => d.ServiceType == typeof(IHostedService)
                                      && d.ImplementationType is not null
                                      && (d.ImplementationType.Name == "KafkaTelemetryWarmup"
                                       || d.ImplementationType == typeof(OdooSchedulerService)))
                             .ToList())
                {
                    services.Remove(descriptor);
                }
            });

            return base.CreateHost(builder);
        }
    }

    private static async Task WithFixtureAsync(Func<DiscoveryLiveRlsFactory, Task> body)
    {
        await CleanupAsync();
        var factory = new DiscoveryLiveRlsFactory();
        try
        {
            await body(factory);
        }
        finally
        {
            factory.Dispose();
            await CleanupAsync();
        }
    }

    private static async Task<string?> StatusOfAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("status").GetString();
    }

    private readonly record struct SnapshotRow(string Status, string? OdooVersion);

    /// <summary>
    /// Reads snapshots as the RUNTIME role. It holds SELECT on this table, so proving persistence
    /// under the same privileges production uses is stronger than borrowing the admin connection.
    /// </summary>
    private static async Task<IReadOnlyList<SnapshotRow>> ReadSnapshotsAsRuntimeRoleAsync(
        string organizationId, Guid connectorId)
    {
        var rows = new List<SnapshotRow>();

        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        // RLS requires the tenant context on the SAME physical connection as the query.
        await using (var ctx = conn.CreateCommand())
        {
            ctx.CommandText = $"SET app.current_organization_id = '{Guid.Parse(organizationId)}'";
            await ctx.ExecuteNonQueryAsync();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status, odoo_version
              FROM odoo_discovery_snapshots
             WHERE organization_id = @org AND connector_id = @connector";
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        cmd.Parameters.AddWithValue("connector", connectorId);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new SnapshotRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    /// <summary>
    /// Cross-tenant assertions need to see rows the caller's tenant context would hide, which is
    /// exactly when the admin fixture is the right tool.
    /// </summary>
    private static async Task<IReadOnlyList<SnapshotRow>> ReadSnapshotsAsAdminAsync(Guid connectorId)
    {
        var rows = new List<SnapshotRow>();

        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status, odoo_version FROM odoo_discovery_snapshots WHERE connector_id = @connector";
        cmd.Parameters.AddWithValue("connector", connectorId);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new SnapshotRow(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1)));
        }

        return rows;
    }

    private static async Task SeedConnectorAsync(
        string organizationId, Guid connectorId, long revision, long? verified,
        bool pendingMarker = false, int schemaVersion = Schema,
        string? credentialRef = null, bool legacySnapshot = false)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using (var orgCmd = conn.CreateCommand())
        {
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o
                 LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(organizationId));
            orgCmd.Parameters.AddWithValue("name", $"Discovery Fixture Org {organizationId[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"discovery-fixture-{organizationId[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        var uesMapping = legacySnapshot
            ? """{"_odoo_config":{"url":"https://legacy.example.com","database":"legacy_db","username":"legacy_user","api_mode":"auto"}}"""
            : "{}";

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref,
                 auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                 ues_mapping, retry_policy, rate_limit_policy, version, enabled,
                 configuration, configuration_schema_version, configuration_revision,
                 verified_configuration_revision, pending_secret_mutation_id,
                 pending_secret_mutation_started_at)
            VALUES
                (@id, @org, 'erp', 'odoo', @cref,
                 'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                 @ues::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true,
                 @configuration::jsonb, @schema, @revision, @verified, @pending, @pending_at)";

        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        // A REFERENCE, never a credential value — and this is a disposable test database.
        cmd.Parameters.AddWithValue("cref", credentialRef
            ?? $"vault:secret/orqentra/development/organizations/{organizationId}/connectors/{connectorId}");
        cmd.Parameters.AddWithValue("ues", uesMapping);
        cmd.Parameters.AddWithValue("configuration", revision > 0
            ? """{"url":"https://generic.example.com","database":"generic_db","username":"generic_user","api_mode":"auto"}"""
            : "{}");
        cmd.Parameters.Add(new NpgsqlParameter("schema", NpgsqlDbType.Integer)
        {
            Value = revision > 0 ? schemaVersion : DBNull.Value,
        });
        cmd.Parameters.AddWithValue("revision", revision);
        cmd.Parameters.Add(new NpgsqlParameter("verified", NpgsqlDbType.Bigint)
        {
            Value = (object?)verified ?? DBNull.Value,
        });
        cmd.Parameters.Add(new NpgsqlParameter("pending", NpgsqlDbType.Uuid)
        {
            Value = pendingMarker ? Guid.NewGuid() : DBNull.Value,
        });
        cmd.Parameters.Add(new NpgsqlParameter("pending_at", NpgsqlDbType.TimestampTz)
        {
            Value = pendingMarker ? DateTimeOffset.UtcNow : DBNull.Value,
        });

        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task DeleteConnectorAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = @id; DELETE FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task CleanupAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        var ids = new[] { ConnectorA1, ConnectorA2, ConnectorB1 };

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM odoo_discovery_snapshots WHERE connector_id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", ids);
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", ids);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>
/// The Vault seam. Answers for any canonical reference without a network, and COUNTS, so
/// "no Vault contact" is a measurement rather than an assertion.
/// </summary>
internal sealed class LiveRlsFakeSecretStore : ISecretStore
{
    public int HasSecretCalls { get; private set; }
    public int GetSecretCalls { get; private set; }

    public Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName, CancellationToken ct = default)
    {
        HasSecretCalls++;
        return Task.FromResult(true);
    }

    public Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName, CancellationToken ct = default)
    {
        GetSecretCalls++;
        return Task.FromResult<string?>("live-rls-fixture-key");
    }

    public Task StoreSecretAsync(
        CredentialReference reference, string secretName, string secretValue,
        CancellationToken ct = default) => Task.CompletedTask;

    public Task ApplySecretChangesAsync(
        CredentialReference reference, IReadOnlyList<SecretFieldChange> changes,
        CancellationToken ct = default) => Task.CompletedTask;

    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
        CredentialReference reference, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(
            new HashSet<string>(StringComparer.Ordinal) { "api_key" });
}

/// <summary>The Odoo network seam. Deterministic, counting, and never touches a socket.</summary>
internal sealed class LiveRlsFakeClientFactory : IOdooApiClientFactory
{
    public int CreateCalls { get; private set; }
    public string? LastBaseUrl { get; private set; }

    public IOdooApiClient Create(string baseUrl, string apiMode)
    {
        CreateCalls++;
        LastBaseUrl = baseUrl;
        return new LiveRlsFakeOdooClient();
    }
}

internal sealed class LiveRlsFakeOdooClient : IOdooApiClient
{
    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));

    public Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("Europe/Beirut", "en_US", "Acme"));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult(new ModelDiscoveryInfo(
            model, true, true,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "id", "name", "state", "date_order", "partner_id", "amount_total", "email", "tz",
                "symbol", "code", "sequence", "move_type", "body", "res_model", "res_id",
                "message_type", "order_id", "product_id", "price_unit", "product_uom_qty",
                "expected_revenue", "stage_id",
            },
            null));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey, IReadOnlyList<string> fields,
        int limit = 20, CancellationToken ct = default)
        => throw new NotSupportedException("discovery never fetches records");

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
        => throw new NotSupportedException("discovery never fetches records");
}

/// <summary>
/// Secret coordination is not part of discovery. Every member throws, so a path that unexpectedly
/// reached it fails the test rather than passing on a silent no-op.
/// </summary>
internal sealed class UnreachableCoordinationStore : IConnectorSecretCoordinationStore
{
    private static Exception Unreachable()
        => new InvalidOperationException(
            "Discovery must not reach connector secret coordination.");

    public Task<ConnectorSecretMutationBaseline> ReadMutationBaselineAsync(
        CredentialReference reference, CancellationToken ct = default) => throw Unreachable();

    public Task ApplyConditionalSecretChangesAsync(
        CredentialReference reference, ConnectorSecretMutationBaseline baseline,
        IReadOnlyList<SecretFieldChange> changes, string mutationId,
        CancellationToken ct = default) => throw Unreachable();

    public Task FenceAsync(
        CredentialReference reference, ConnectorSecretMutationBaseline baseline,
        string mutationId, CancellationToken ct = default) => throw Unreachable();

    public Task<string?> ReadCoordinationTokenAsync(
        CredentialReference reference, CancellationToken ct = default) => throw Unreachable();
}
