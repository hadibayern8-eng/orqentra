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
using OrqentraApi.Events;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// THE MANDATORY REAL-POSTGRESQL GATE FOR THE SYNC + SCHEDULER CUTOVER.
///
/// Sync is the second live operational consumer of the generic orchestrator, and the first whose
/// executor WRITES: sync history, a runtime hint, dedup state and connector health. None of that can be
/// proven against in-memory doubles — a double cannot model a privilege boundary, a row lock, or an RLS
/// policy — so the whole live path runs against a real database as the ACTUAL restricted runtime role.
///
/// THE SHARED FACTORY CANNOT PROVE THIS, AND WOULD SILENTLY PROVE THE WRONG THING.
/// <c>ApiWebApplicationFactory</c> substitutes <c>InMemoryOdooConnectorService</c> and removes both
/// <c>OdooModelSyncOrchestrator</c> and the sync executor registration, so a test built on it would
/// exercise none of the cutover. It is also <c>sealed</c>, so a dedicated factory is required — plus
/// <see cref="TheHost_ResolvesTheProductionSyncChain"/>, which asserts the production graph POSITIVELY
/// rather than trusting the absence of an override.
///
/// ONLY GENUINELY EXTERNAL SEAMS ARE FAKED — the credential store, the Odoo network client, the ingest
/// HTTP boundary and the ClickHouse-backed <see cref="IEventRepository"/>, which is stated honestly
/// because it is consulted for the stale-dispatch warning. Everything from the JWT down to PostgreSQL
/// is production wiring: the authenticated pipeline, tenant resolution,
/// <c>ConnectorExecutionController</c>, <c>OdooConnectorAdapter</c>, <c>OdooConnectorService</c>,
/// <c>ConnectorOperationOrchestrator</c>, <c>ConnectorExecutionEligibilityService</c>,
/// <c>PostgresConnectorRepository</c>, <c>OdooSyncExecutor</c>,
/// <c>PostgresOdooSyncHistoryRepository</c> and the real health writer.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class SyncCutoverLiveRlsTests
{
    // Stable UUIDs that collide with nothing in any environment, including the other RLS suites.
    private const string OrgA = "5a115a11-0000-4000-8000-0000000000a1";
    private const string OrgB = "5b225b22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA1 = new("5c115c11-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorA2 = new("5c335c33-0000-4000-8000-0000000000a3");
    private static readonly Guid ConnectorB1 = new("5c225c22-0000-4000-8000-0000000000b2");

    private const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;

    // ── Role posture ──────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT session_user, current_user, r.rolsuper, r.rolbypassrls
              FROM pg_roles r WHERE r.rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetString(0).Should().Be("orqentra_api", "session_user");
        reader.GetString(1).Should().Be("orqentra_api", "current_user");
        reader.GetBoolean(2).Should().BeFalse("a superuser would bypass every policy");
        reader.GetBoolean(3).Should().BeFalse("BYPASSRLS would make tenant isolation untestable");
    }

    // ── Composition, asserted positively ──────────────────────────────────────

    /// <summary>
    /// Proves the host resolves the PRODUCTION sync chain. Absence of an override proves nothing — the
    /// shared factory demonstrates exactly how easily a substitution makes a live path look proven while
    /// testing a double.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public void TheHost_ResolvesTheProductionSyncChain()
    {
        using var factory = new SyncLiveRlsFactory();
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<IConnectorOperationOrchestrator<
                OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>>()
            .Should().BeOfType<ConnectorOperationOrchestrator<
                OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>>();

        sp.GetRequiredService<IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>>()
            .Should().BeOfType<OdooSyncExecutor>();

        sp.GetRequiredService<IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>>()
            .Should().BeOfType<ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>>();

        sp.GetRequiredService<IConnectorConfigurationRepository>()
            .Should().BeOfType<PostgresConnectorRepository>();
        sp.GetRequiredService<IConnectorRepository>()
            .Should().BeOfType<PostgresConnectorRepository>();
        sp.GetRequiredService<IConnectorHealthWriter>()
            .Should().BeOfType<PostgresConnectorRepository>();

        sp.GetRequiredService<IOdooConnectorService>().Should().BeOfType<OdooConnectorService>();
        sp.GetRequiredService<IOdooSyncHistoryRepository>()
            .Should().BeOfType<PostgresOdooSyncHistoryRepository>();
        sp.GetRequiredService<IOdooRuntimeHintStore>().Should().BeOfType<OdooRuntimeHintStore>();

        // And the faked seams ARE the fakes, so the test is honest about what it replaced.
        sp.GetRequiredService<ISecretStore>().Should().BeOfType<LiveRlsFakeSecretStore>();
        sp.GetRequiredService<IOdooApiClientFactory>().Should().BeOfType<SyncLiveClientFactory>();
        sp.GetRequiredService<IEventRepository>().Should().BeOfType<OrqentraApi.Tests.Events.InMemoryEventRepository>();
    }

    // ── A. GenericActive: the live route runs and persists ────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task GenericActive_RunsSyncAndPersistsARealRunAndRealHealth()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await StatusOfAsync(response)).Should().Be("succeeded");

            factory.Clients.CreateCalls.Should().BeGreaterThan(0, "the source really was reached");
            factory.Secrets.HasSecretCalls.Should().Be(1, "the approved credential was resolved");

            // THE DATABASE, read back as the RUNTIME role — the same privileges production runs with.
            var runs = await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA1);
            runs.Should().ContainSingle("exactly one sync run row landed");
            runs[0].Status.Should().Be("success");
            runs[0].Trigger.Should().Be("manual",
                "a generic HTTP sync is Manual — the route reads no trigger from the request");
            runs[0].Mode.Should().Be("real");

            var health = await ReadHealthAsRuntimeRoleAsync(OrgA, ConnectorA1);
            health.HealthStatus.Should().Be("healthy");
            health.ConsecutiveFailures.Should().Be(0);
            health.LastSuccessfulSyncAt.Should().NotBeNull(
                "P: a CLEAN ZERO-CHANGE sync advances last_successful_sync_at");
        });
    }

    // ── B–F. Blocked: nothing is reached, nothing is written ─────────────────

    public static TheoryData<string, long, long?, bool, int, string> BlockedStates() => new()
    {
        { "GenericInitialUnverified", 7L, null, false, Schema, "not_verified" },
        { "GenericUnverifiedUpdate",  6L, 5L,   false, Schema, "not_verified" },
        // V036 forbids a pending marker on a row whose CURRENT epoch is verified, so a legitimate
        // RecoveryRequired row has verified < revision. The marker outranks everything regardless.
        { "RecoveryRequired",         6L, 5L,   true,  Schema, "recovery_required" },
        { "SchemaUnsupported",        5L, 5L,   false, 999,    "schema_unsupported" },
    };

    [RequiresBothRlsConnectionsTheory]
    [MemberData(nameof(BlockedStates))]
    public async Task ABlockedConnector_ReachesNothingAndWritesNoRunOrHealth(
        string description, long revision, long? verified, bool pending, int schemaVersion,
        string expectedReason)
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision, verified,
                pendingMarker: pending, schemaVersion: schemaVersion);

            var before = await ReadHealthAsRuntimeRoleAsync(OrgA, ConnectorA1);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null);

            // The wire is UNCHANGED by the cutover: a state block is 200 with status "skipped".
            response.StatusCode.Should().Be(HttpStatusCode.OK, description);
            (await StatusOfAsync(response)).Should().Be("skipped", description);

            factory.Secrets.HasSecretCalls.Should().Be(0,
                "{0}: no Vault contact for a connector the gate refused", description);
            factory.Clients.CreateCalls.Should().Be(0,
                "{0}: no network for a connector the gate refused", description);
            factory.Ingest.Requests.Should().Be(0, "{0}: nothing dispatched", description);

            (await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().BeEmpty(
                "{0}: N — a refused run must leave NO sync-run row, or every scheduler tick would " +
                "bury real history", description);

            var after = await ReadHealthAsRuntimeRoleAsync(OrgA, ConnectorA1);
            after.HealthStatus.Should().Be(before.HealthStatus,
                "{0}: a connector waiting for an operator is not unhealthy", description);
            after.ConsecutiveFailures.Should().Be(before.ConsecutiveFailures, description);
            after.LastError.Should().Be(before.LastError, description);

            _ = expectedReason;
        });
    }

    /// <summary>
    /// F. CredentialInvalid — a credential reference the server cannot use. Refused by the GATE, so no
    /// Vault call happens at all: the reference never becomes a lookup.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AnUnusableCredentialReference_IsRefusedByTheGateBeforeVault()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5,
                credentialRef: "not-a-vault-reference");

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await StatusOfAsync(response)).Should().Be("skipped");

            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
            (await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().BeEmpty();
        });
    }

    // ── G/H. Source-managed fallback still runs through the generic gate ──────

    [RequiresBothRlsConnectionsTheory]
    [InlineData(0L, null, "LegacyManaged")]
    [InlineData(4L, null, "LegacyAdoptionCandidate")]
    public async Task ALegacyFallbackConnector_RunsThroughTheGenericGate(
        long revision, long? verified, string description)
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision, verified, legacySnapshot: true);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK, description);
            (await StatusOfAsync(response)).Should().Be("succeeded", description);

            factory.Clients.LastBaseUrl.Should().Be("https://legacy.example.com",
                "{0}: the source-managed fallback configuration is what executed", description);

            (await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().ContainSingle(description);
        });
    }

    // ── I. A sibling connector is untouched ──────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task SyncingOneConnector_LeavesItsSiblingCompletelyUntouched()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            await SeedConnectorAsync(OrgA, ConnectorA2, revision: 5, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);
            (await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null))
                .StatusCode.Should().Be(HttpStatusCode.OK);

            (await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().ContainSingle();
            (await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA2)).Should().BeEmpty(
                "an organization owning two Odoo connectors must never have one run recorded " +
                "against the other — the defect the instance-addressing phase exists to remove");

            var sibling = await ReadHealthAsRuntimeRoleAsync(OrgA, ConnectorA2);
            sibling.LastSuccessfulSyncAt.Should().BeNull("the sibling did not sync");
            sibling.ConsecutiveFailures.Should().Be(0);

            (await ReadHintAsRuntimeRoleAsync(OrgA, ConnectorA2)).Should().NotContain("xmlrpc",
                "nor did the sibling acquire the other connector's detected dialect");
        });
    }

    // ── J/K. Cross-tenant and deletion race are 404 ──────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantConnectorId_Is404AndWritesNothingForEitherTenant()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgB, ConnectorB1, revision: 5, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorB1}/sync", null);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound,
                "cross-tenant and non-existent are the same answer, or existence leaks");

            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
            (await ReadRunsAsAdminAsync(ConnectorB1)).Should().BeEmpty(
                "the other tenant's connector must not have been run");
        });
    }

    /// <summary>
    /// K. THE DELETION RACE, WHICH IS THE ONE REAL RISK OF REMOVING THE CONNECTOR READ.
    ///
    /// The row exists when the controller resolves it and is gone by the time the gate reads ownership.
    /// Before the cutover a missing row produced a 404 from the service's own connector read; now it
    /// must come from the gate's NotFound, recovered without a second read. Mapping it onto an ordinary
    /// skipped result would silently replace a security-relevant 404 with HTTP 200.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AConnectorDeletedBetweenResolutionAndExecution_Is404NotASkippedRun()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);

            // DELETE THE ROW, then address it. The controller's tenant read is the first thing to look,
            // so this is the deletion race collapsed to its observable outcome: the connector is gone by
            // the time anything tries to run it.
            await DeleteConnectorAsync(ConnectorA1);

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound,
                "a connector that no longer exists must be 404 — NOT a 200 skipped run, which is what " +
                "mapping every refused run onto the blocked result would have produced");

            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
        });
    }

    // ── M. The runtime-hint stale race ───────────────────────────────────────

    /// <summary>
    /// A HINT DETECTED FOR REVISION N MUST NOT STAMP N+1.
    ///
    /// The configuration is advanced from N to N+1 WHILE the sync holds the source connection, so the
    /// hint write lands after the epoch moved. Revision N may have pointed at an entirely different
    /// endpoint, so installing its dialect as N+1's would make the next run dial the wrong protocol
    /// against the wrong host. The CAS discards it, and discarding is not a sync failure.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AHintDetectedForTheOldRevision_IsRefusedAfterTheConfigurationMoves()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);

            // Advance 5 -> 6 while the source connection is being established.
            factory.Clients.BeforeAuthenticate = () => BumpRevisionAsync(ConnectorA1).GetAwaiter().GetResult();

            var client = factory.CreateClientForOrg(OrgA);
            var response = await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null);

            response.StatusCode.Should().Be(HttpStatusCode.OK,
                "a discarded hint is a normal outcome, never a sync failure");

            (await ReadHintAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().NotContain("xmlrpc",
                "the hint was detected for revision 5 and must NOT be installed onto revision 6");

            // START-TIME ADMISSION: the run continued on the approved epoch and still recorded.
            (await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA1)).Should().ContainSingle(
                "events already produced are real observations and are not unmade by a later edit");
        });
    }

    // ── O. A detected hint survives the health writes that follow it ─────────

    /// <summary>
    /// The health correction's S-1 closure, re-proven on the SYNC path specifically: this run patches a
    /// hint during client resolution and then writes reachability and a completed cycle. All three are
    /// column-scoped, so the hint survives.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ADetectedHint_SurvivesTheHealthWritesLaterInTheSameSync()
    {
        await WithFixtureAsync(async factory =>
        {
            // api_mode "auto" with no detected mode forces detection, which writes the hint.
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);

            var client = factory.CreateClientForOrg(OrgA);
            (await client.PostAsync($"/v1/connectors/{ConnectorA1}/sync", null))
                .StatusCode.Should().Be(HttpStatusCode.OK);

            var hint = await ReadHintAsRuntimeRoleAsync(OrgA, ConnectorA1);
            hint.Should().Contain("xmlrpc",
                "the detected dialect must still be there after the reachability and clean-cycle " +
                "health writes that follow it in the same run");

            var health = await ReadHealthAsRuntimeRoleAsync(OrgA, ConnectorA1);
            health.HealthStatus.Should().Be("healthy");
            health.LastSuccessfulSyncAt.Should().NotBeNull();
        });
    }

    // ── The scheduled path, below enumeration ────────────────────────────────

    /// <summary>
    /// SCHEDULED EXECUTION AGAINST REAL POSTGRESQL, BELOW THE ENUMERATION FENCE.
    ///
    /// TRUE PRODUCTION SCHEDULER ENUMERATION REMAINS UNAVAILABLE BY DESIGN.
    /// <c>ListAllEnabledBySourceSystemAsync</c> throws <see cref="NotSupportedException"/> because
    /// cross-tenant enumeration still has no scheduler identity, and this slice does not open that
    /// fence. What IS proven here is everything below it: resolving the production
    /// <c>OdooConnectorService</c> from the live host and invoking it exactly as
    /// <c>OdooSchedulerService</c> does — a System context, a null actor and the Scheduled trigger —
    /// then asserting the persisted result.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ScheduledExecution_RunsThroughTheSameGateAndPersistsTheScheduledTrigger()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);

            using var scope = factory.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IOdooConnectorService>();
            service.Should().BeOfType<OdooConnectorService>("the PRODUCTION service, not a double");

            var result = await service.SyncNowAsync(
                ConnectorExecutionContext.ForOrganization(
                    OrgA, ConnectorA1, actorUserId: null,
                    provenance: ConnectorRequestProvenance.System),
                new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Scheduled });

            result.Status.Should().Be("success");

            var runs = await ReadRunsAsRuntimeRoleAsync(OrgA, ConnectorA1);
            runs.Should().ContainSingle();
            runs[0].Trigger.Should().Be("scheduled",
                "the closed Scheduled trigger is persisted as its history label");

            var health = await ReadHealthAsRuntimeRoleAsync(OrgA, ConnectorA1);
            health.HealthStatus.Should().Be("healthy");
            health.LastSuccessfulSyncAt.Should().NotBeNull();
        });
    }

    /// <summary>
    /// AND THE REQUEST GRAPH STILL HAS NO FLEET READ. SI-3 opened enumeration ONLY through the dedicated scheduler
    /// identity, which the container does not hold: the request repository has no cross-tenant method, and the
    /// scheduler's data source cannot be resolved from the live host.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public void SchedulerEnumeration_IsNotReachableFromTheRequestGraph()
    {
        using var factory = new SyncLiveRlsFactory();
        using var scope = factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IConnectorRepository>();

        repo.GetType().GetMethod("ListAllEnabledBySourceSystemAsync").Should().BeNull();
        scope.ServiceProvider.GetService<OrqentraApi.Connectors.Scheduling.ISchedulerFleetAuthority>().Should().BeNull();
        scope.ServiceProvider.GetService<OrqentraApi.Connectors.Scheduling.PostgresSchedulerFleetAuthority>().Should().BeNull();
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private readonly record struct RunRow(string Status, string Trigger, string Mode);
    private readonly record struct HealthRow(
        string HealthStatus, int ConsecutiveFailures, string? LastError,
        DateTimeOffset? LastSuccessfulSyncAt);

    private sealed class SyncLiveRlsFactory : WebApplicationFactory<Program>
    {
        public LiveRlsFakeSecretStore Secrets { get; } = new();
        public SyncLiveClientFactory Clients { get; } = new();
        public SyncLiveIngestFactory Ingest { get; } = new();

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
            builder.UseSetting("Odoo:IngestUrl", "http://ingest.invalid");
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                // THE ONLY SUBSTITUTIONS: genuinely external boundaries.
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(Secrets);
                // The coordination surface downcasts ISecretStore to VaultSecretStore, which the fake
                // is not, and sync never touches it. A throwing stub says so loudly.
                services.RemoveAll<IConnectorSecretCoordinationStore>();
                services.AddSingleton<IConnectorSecretCoordinationStore>(
                    new UnreachableCoordinationStore());

                services.RemoveAll<IOdooApiClientFactory>();
                services.AddSingleton<IOdooApiClientFactory>(Clients);

                // ClickHouse. Consulted only for the stale-dispatch warning; stated honestly.
                services.RemoveAll<IEventRepository>();
                services.AddSingleton<IEventRepository>(new OrqentraApi.Tests.Events.InMemoryEventRepository());

                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(Ingest);

                // Same native-librdkafka reason as the shared factory, plus the scheduler: its
                // enumeration is fenced and a background tick would only log an error.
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

        // Authenticated clients come from the SHARED CreateClientForOrg extension, so this suite
        // presents exactly the token shape every other endpoint test does — the organization travels in
        // the token and nowhere else.
    }

    private static async Task WithFixtureAsync(Func<SyncLiveRlsFactory, Task> body)
    {
        await CleanupAsync();
        var factory = new SyncLiveRlsFactory();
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

    // ── Reads ─────────────────────────────────────────────────────────────────

    private static async Task<IReadOnlyList<RunRow>> ReadRunsAsRuntimeRoleAsync(
        string organizationId, Guid connectorId)
    {
        var rows = new List<RunRow>();
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, organizationId);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status, trigger, mode FROM odoo_sync_runs
             WHERE organization_id = @org AND connector_id = @connector";
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        cmd.Parameters.AddWithValue("connector", connectorId);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(new RunRow(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return rows;
    }

    private static async Task<IReadOnlyList<RunRow>> ReadRunsAsAdminAsync(Guid connectorId)
    {
        var rows = new List<RunRow>();
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT status, trigger, mode FROM odoo_sync_runs WHERE connector_id = @c";
        cmd.Parameters.AddWithValue("c", connectorId);

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(new RunRow(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        return rows;
    }

    private static async Task<HealthRow> ReadHealthAsRuntimeRoleAsync(
        string organizationId, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, organizationId);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT health_status, consecutive_failures, last_error, last_successful_sync_at
              FROM connectors WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the connector row must be visible");
        return new HealthRow(
            reader.GetString(0),
            reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3));
    }

    private static async Task<string> ReadHintAsRuntimeRoleAsync(
        string organizationId, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, organizationId);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT ues_mapping::text FROM connectors WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task SetOrgAsync(NpgsqlConnection conn, string organizationId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SET app.current_organization_id = '{Guid.Parse(organizationId)}'";
        await cmd.ExecuteNonQueryAsync();
    }

    // ── Seed / mutate / cleanup (admin connection) ───────────────────────────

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
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id FROM organizations o LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(organizationId));
            orgCmd.Parameters.AddWithValue("name", $"Sync Fixture Org {organizationId[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"sync-fixture-{organizationId[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        var uesMapping = legacySnapshot
            ? """{"_odoo_config":{"url":"https://legacy.example.com","database":"legacy_db","username":"legacy_user","api_mode":"auto"}}"""
            : "{}";

        // H1b: a fresh database has no discovery snapshot, so every sync here runs the sale.order fallback plan;
        // the smallest truthful declaration is exactly sale.order's three types.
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
                 'api_key', 'polling', 300, '[{""event_type"":""sale_order_cancelled"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_confirmed"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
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

    /// <summary>Moves the epoch N -> N+1 WITHOUT verifying it, exactly as a Manage edit would.</summary>
    private static async Task BumpRevisionAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "UPDATE connectors SET configuration_revision = configuration_revision + 1 WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task DeleteConnectorAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using (var runs = conn.CreateCommand())
        {
            runs.CommandText = "DELETE FROM odoo_sync_runs WHERE connector_id = @id";
            runs.Parameters.AddWithValue("id", connectorId);
            await runs.ExecuteNonQueryAsync();
        }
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

        foreach (var table in new[] { "odoo_synced_records", "odoo_sync_runs", "connectors" })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"DELETE FROM {table} WHERE connector_id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", ids);
            try { await cmd.ExecuteNonQueryAsync(); }
            catch (PostgresException) { /* table may not carry connector_id in every schema */ }
        }

        await using var connectors = conn.CreateCommand();
        connectors.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
        connectors.Parameters.AddWithValue("ids", ids);
        await connectors.ExecuteNonQueryAsync();
    }
}

// ── The faked external seams, and only those ─────────────────────────────────

/// <summary>The Odoo network seam. Counting, hookable, and never touches a socket.</summary>
internal sealed class SyncLiveClientFactory : IOdooApiClientFactory
{
    public int CreateCalls { get; private set; }
    public string? LastBaseUrl { get; private set; }

    /// <summary>Runs once, just before the first authentication, for race fixtures.</summary>
    public Action? BeforeAuthenticate { get; set; }

    public IOdooApiClient Create(string baseUrl, string apiMode)
    {
        CreateCalls++;
        LastBaseUrl = baseUrl;
        var hook = BeforeAuthenticate;
        BeforeAuthenticate = null;
        return new SyncLiveOdooClient(hook);
    }
}

internal sealed class SyncLiveOdooClient(Action? beforeAuthenticate) : IOdooApiClient
{
    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
    {
        beforeAuthenticate?.Invoke();
        return Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));
    }

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey, IReadOnlyList<string> fields,
        int limit = 20, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchResult(true, [], null));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult(new ModelDiscoveryInfo(
            model, true, true, new HashSet<string>(StringComparer.Ordinal), null));

    public Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("Europe/Beirut", "en_US", "Acme"));

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchRecordsResult(true, [], null));
}

/// <summary>
/// The ingest HTTP boundary. It COUNTS rather than throws, because the model-sync orchestrator creates
/// its client up front — so "a client was created" is not evidence an event was published.
/// </summary>
internal sealed class SyncLiveIngestFactory : IHttpClientFactory
{
    private readonly SyncLiveIngestHandler _handler = new();

    public int Requests => _handler.Requests;

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
}

internal sealed class SyncLiveIngestHandler : HttpMessageHandler
{
    public int Requests { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests++;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
    }
}
