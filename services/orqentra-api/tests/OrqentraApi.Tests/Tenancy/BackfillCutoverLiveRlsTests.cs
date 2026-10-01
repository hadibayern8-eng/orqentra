using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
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
/// THE MANDATORY REAL-POSTGRESQL GATE FOR THE BACKFILL CUTOVER — the last ordinary operation to move.
///
/// This is the suite that proves what a database-free test cannot: the <c>backfill_started</c> audit is
/// real PostgreSQL, the dedup state reset_sync_state clears is two real tables, and the approved
/// behaviour changes are only meaningful on real rows. Every scenario asserts OBSERVABLE PERSISTENCE,
/// never an invocation count alone:
///
///   * reset_sync_state is now GATED — an ineligible reset leaves both dedup tables byte-identical.
///   * the audit precedes eligibility — a refused same-tenant request still has its audit row.
///   * D-1 — a connector deleted after the audit is 404, and the audit row REMAINS.
///   * an audit that cannot be written stops everything, on a real lock, with no grant change.
///
/// Run as the ACTUAL restricted orqentra_api role against the disposable orqentra_rls_test database.
/// orqentra_api holds INSERT and nothing else on audit_log, so audit rows are VERIFIED through the admin
/// fixture — verification only, no grant changed. Audit rows are never deleted (the log is immutable);
/// assertions are scoped by connector id and a database-clock start time instead.
///
/// ONLY GENUINELY EXTERNAL SEAMS ARE FAKED: Vault, the Odoo network, the ingest HTTP boundary and the
/// ClickHouse-backed event repository. The orchestrator, the eligibility service, the executor, the
/// audit writer, the configuration repository and the dedup repository are all production, asserted
/// positively. The ONE scenario-specific decoration — D-1's deletion hook — wraps the production
/// discovery repository (not the gate, not the audit) and is confined to that test's host.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class BackfillCutoverLiveRlsTests
{
    private const string OrgA = "bf11bf11-0000-4000-8000-0000000000a1";
    private const string OrgB = "bf22bf22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA1 = new("bc11bc11-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorA2 = new("bc33bc33-0000-4000-8000-0000000000a3");
    private static readonly Guid ConnectorB1 = new("bc22bc22-0000-4000-8000-0000000000b2");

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

    [RequiresRlsTestDatabaseFact]
    public void TheHost_ResolvesTheProductionBackfillChain()
    {
        using var factory = new BackfillLiveRlsFactory();
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<IConnectorOperationOrchestrator<
                OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>>()
            .Should().BeOfType<ConnectorOperationOrchestrator<
                OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>>();

        sp.GetRequiredService<IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>>()
            .Should().BeOfType<OdooBackfillExecutor>();

        sp.GetRequiredService<IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>>()
            .Should().BeOfType<ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>>();

        sp.GetRequiredService<IConnectorConfigurationRepository>()
            .Should().BeOfType<PostgresConnectorRepository>();
        sp.GetRequiredService<IConnectorRepository>()
            .Should().BeOfType<PostgresConnectorRepository>();

        sp.GetRequiredService<IOdooBackfillService>().Should().BeOfType<OdooBackfillService>();
        sp.GetRequiredService<IOdooSyncHistoryRepository>()
            .Should().BeOfType<PostgresOdooSyncHistoryRepository>();
        sp.GetRequiredService<IOdooDiscoveryRepository>()
            .Should().BeOfType<PostgresOdooDiscoveryRepository>();

        // And the faked seams ARE the fakes, so the test is honest about what it replaced.
        sp.GetRequiredService<ISecretStore>().Should().BeOfType<LiveRlsFakeSecretStore>();
        sp.GetRequiredService<IOdooApiClientFactory>().Should().BeOfType<SyncLiveClientFactory>();
        sp.GetRequiredService<IEventRepository>()
            .Should().BeOfType<OrqentraApi.Tests.Events.InMemoryEventRepository>();
        sp.GetRequiredService<IHttpClientFactory>().Should().BeOfType<SyncLiveIngestFactory>();
    }

    // ── A. Eligible rebuild ───────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnEligibleRebuild_IsAuditedAndRunsTheExecutor()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill",
                new { mode = "rebuild_missing", entities = new[] { "sale.order" } });

            response.StatusCode.Should().Be(HttpStatusCode.OK);

            var audits = await ReadAuditsAsync(ConnectorA1, since);
            audits.Should().ContainSingle();
            audits[0].Organization.Should().Be(OrgA);
            audits[0].Changes.Should().Contain("rebuild_missing_events").And.Contain("sale.order");

            factory.Secrets.HasSecretCalls.Should().Be(1, "the approved credential was checked");
            factory.Clients.CreateCalls.Should().BeGreaterThan(0, "the source was really reached");
        });
    }

    // ── B. Eligible reset, on real rows ───────────────────────────────────────

    /// <summary>
    /// THE RESET, ON REAL TABLES. The target model's dedup rows go and its model-state row becomes a RESET
    /// TOMBSTONE (O1a: never deleted — cursor cleared, status reset, version advanced); the same
    /// connector's other model and the same-org sibling are untouched — asserted by reading the rows back.
    /// And the model the audit recorded is exactly the model that was cleared: the plan is frozen once.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AnEligibleReset_ClearsOnlyTheTargetModel_OfOnlyTheAddressedConnector()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            await SeedConnectorAsync(OrgA, ConnectorA2, revision: 5, verified: 5);
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "1");
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "2");
            await SeedDedupAsync(OrgA, ConnectorA1, "account.move", "3");
            await SeedDedupAsync(OrgA, ConnectorA2, "sale.order", "4");
            var siblingBefore = await SnapshotDedupAsync(ConnectorA2);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill",
                new { mode = "reset_sync_state", entities = new[] { "sale.order" } });

            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

            (await ReadDedupModelsAsync(ConnectorA1)).Should().Equal(
                ["account.move:3"], "only the target model's dedup rows were cleared");
            (await ReadModelStateAsync(ConnectorA1)).Should().Equal(
                ["account.move|success|2026-01-01 00:00:00|0", "sale.order|reset|<null>|1"],
                "the target model's state is a reset tombstone one version on, and the other model is untouched");
            (await SnapshotDedupAsync(ConnectorA2)).Should().Be(siblingBefore,
                "the same-org sibling is byte-for-byte untouched");

            var audits = await ReadAuditsAsync(ConnectorA1, since);
            audits.Should().ContainSingle();
            audits[0].Changes.Should().Contain("reset_sync_state");
            audits[0].Changes.Should().Contain("sale.order").And.NotContain("account.move",
                "the audited plan is exactly the executed plan");

            factory.Secrets.HasSecretCalls.Should().Be(0, "a reset never reads Vault");
            factory.Clients.CreateCalls.Should().Be(0, "a reset never contacts Odoo");
            factory.Ingest.Requests.Should().Be(0, "a reset never publishes");
        });
    }

    // ── C–H. Blocked: audited, 409, and NOTHING changes ──────────────────────

    /// <summary>
    /// AUDIT BEFORE ELIGIBILITY, AND reset_sync_state GATED — one theory, both properties, on real rows.
    /// Every refused state, for rebuild AND reset: the requested-action audit row exists, the generic
    /// route answers 409 CONFLICT, and both dedup tables are byte-identical for the addressed connector
    /// and its sibling. Before this cutover the reset rows would have been gone.
    /// </summary>
    [RequiresBothRlsConnectionsTheory]
    [InlineData("GenericInitialUnverified", 7L, null, false, Schema, null, "reset_sync_state")]
    [InlineData("GenericInitialUnverified", 7L, null, false, Schema, null, "rebuild_missing")]
    [InlineData("GenericUnverifiedUpdate", 6L, 5L, false, Schema, null, "reset_sync_state")]
    [InlineData("GenericUnverifiedUpdate", 6L, 5L, false, Schema, null, "rebuild_missing")]
    // V036 forbids a pending marker on a row whose CURRENT epoch is verified, so a legitimate
    // RecoveryRequired row has verified < revision. The marker outranks everything regardless.
    [InlineData("RecoveryRequired", 6L, 5L, true, Schema, null, "reset_sync_state")]
    [InlineData("RecoveryRequired", 6L, 5L, true, Schema, null, "rebuild_missing")]
    [InlineData("SchemaUnsupported", 5L, 5L, false, 999, null, "reset_sync_state")]
    [InlineData("SchemaUnsupported", 5L, 5L, false, 999, null, "rebuild_missing")]
    [InlineData("CredentialInvalid", 5L, 5L, false, Schema, "not-a-canonical-reference", "reset_sync_state")]
    [InlineData("CredentialInvalid", 5L, 5L, false, Schema, "not-a-canonical-reference", "rebuild_missing")]
    [InlineData("UnconfiguredGeneric", 0L, null, false, Schema, null, "reset_sync_state")]
    public async Task ABlockedConnector_IsAudited_Refused409_AndEveryRowIsUnchanged(
        string state, long revision, long? verified, bool pending, int schemaVersion,
        string? credentialRef, string mode)
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision, verified, pending, schemaVersion,
                credentialRef);
            await SeedConnectorAsync(OrgA, ConnectorA2, revision: 5, verified: 5);
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "1");
            await SeedDedupAsync(OrgA, ConnectorA2, "sale.order", "2");
            var before = await SnapshotDedupAsync(ConnectorA1);
            var siblingBefore = await SnapshotDedupAsync(ConnectorA2);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill",
                new { mode, entities = new[] { "sale.order" } });

            response.StatusCode.Should().Be(HttpStatusCode.Conflict, "{0} / {1}", state, mode);
            (await ErrorCodeOf(response)).Should().Be("CONFLICT", "{0} / {1}", state, mode);

            (await ReadAuditsAsync(ConnectorA1, since)).Should().ContainSingle(
                "{0} / {1}: the requested action is audited BEFORE the gate refuses it", state, mode);

            (await SnapshotDedupAsync(ConnectorA1)).Should().Be(before,
                "{0} / {1}: a refused connector's dedup state is byte-identical", state, mode);
            (await SnapshotDedupAsync(ConnectorA2)).Should().Be(siblingBefore, "{0} / {1}", state, mode);

            factory.Secrets.HasSecretCalls.Should().Be(0, "{0} / {1}: no Vault", state, mode);
            factory.Clients.CreateCalls.Should().Be(0, "{0} / {1}: no source", state, mode);
            factory.Ingest.Requests.Should().Be(0, "{0} / {1}: no ingest", state, mode);
        });
    }

    // ── H1b. A coverage-refused backfill: request audited, nothing executed ───

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b, ON REAL ROWS. The backfill_started REQUEST-INTENT audit is written BEFORE eligibility
    /// and coverage (the one approved exception: it records that a backfill was requested, it is not source work).
    /// Coverage then refuses — this connector declares only sale_order_created, while the frozen ["sale.order"] plan
    /// can also emit sale_order_cancelled and sale_order_confirmed — with 409 CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE:
    /// no Vault, no source, no ingest, and every dedup row byte-identical.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ACoverageRefusedBackfill_IsAudited_Refused409_AndChangesNothing()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5,
                eventTypeDefinitionsJson: """[{"event_type":"sale_order_created"}]""");
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "1");
            var before = await SnapshotDedupAsync(ConnectorA1);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill",
                new { mode = "rebuild_missing", entities = new[] { "sale.order" } });

            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await ErrorCodeOf(response)).Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE");
            (await ReadAuditsAsync(ConnectorA1, since)).Should().ContainSingle(
                "the request-intent audit precedes eligibility and coverage");
            (await SnapshotDedupAsync(ConnectorA1)).Should().Be(before, "no cursor or dedup mutation");
            factory.Secrets.HasSecretCalls.Should().Be(0, "no Vault");
            factory.Clients.CreateCalls.Should().Be(0, "no source");
            factory.Ingest.Requests.Should().Be(0, "no ingest — and so no pipeline event and no DLQ record");
        });
    }

    // ── I/J. Source-managed fallbacks run through the gate ───────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData("LegacyManaged", 0L)]
    [InlineData("LegacyAdoptionCandidate", 1L)]
    public async Task ALegacyFallbackConnector_RunsThroughTheGenericGate(string state, long revision)
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision, verified: null, legacySnapshot: true);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill",
                new { mode = "rebuild_missing", entities = new[] { "sale.order" } });

            response.StatusCode.Should().Be(HttpStatusCode.OK, state);
            factory.Clients.LastBaseUrl.Should().Be("https://legacy.example.com",
                "{0} runs on the frozen snapshot it is operationally entitled to", state);
            (await ReadAuditsAsync(ConnectorA1, since)).Should().ContainSingle(state);
        });
    }

    // ── K. Cross-tenant ───────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ACrossTenantConnectorId_Is404_IsNotAudited_AndChangesNothing()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "1");
            var before = await SnapshotDedupAsync(ConnectorA1);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgB).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill", new { mode = "reset_sync_state" });

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ReadAuditsAsync(ConnectorA1, since)).Should().BeEmpty(
                "the controller's tenant boundary refuses it before the service, so nothing is audited");
            (await SnapshotDedupAsync(ConnectorA1)).Should().Be(before);
            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
        });
    }

    // ── L. D-1: deleted after the audit ───────────────────────────────────────

    /// <summary>
    /// D-1, AS APPROVED. The request passed authorization, validation and planning, its audit row was
    /// written — and the connector is gone when the gate reads. The answer is 404, the audit row
    /// REMAINS (it records the privileged REQUEST, not proof of execution), and nothing executes.
    ///
    /// The deletion is performed from inside the plan read, which runs before the audit and before the
    /// gate. The audit reads no connector row, so it is written regardless; the gate then finds nothing.
    /// No ConnectorRecord read exists anywhere to suppress the audit — which is the point of D-1.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AConnectorDeletedBeforeTheGate_Is404_AndItsAuditRowRemains()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "1");
            var before = await SnapshotDedupAsync(ConnectorA1);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill",
                new { mode = "reset_sync_state", entities = new[] { "sale.order" } });

            response.StatusCode.Should().Be(HttpStatusCode.NotFound,
                "a deletion race must stay 404 — never an ordinary blocked 409");
            (await ErrorCodeOf(response)).Should().Be("NOT_FOUND");

            (await ReadAuditsAsync(ConnectorA1, since)).Should().ContainSingle(
                "D-1: the requested-action audit row is kept");
            (await SnapshotDedupAsync(ConnectorA1)).Should().Be(before, "no reset executed");
            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
            factory.Ingest.Requests.Should().Be(0);
        }, deleteOnPlanRead: ConnectorA1);
    }

    // ── O. The audit cannot be written ────────────────────────────────────────

    /// <summary>
    /// A REAL AUDIT FAILURE STOPS EVERYTHING. The admin fixture holds an exclusive lock on audit_log and
    /// this host's connections carry a short lock_timeout, so the audit INSERT genuinely fails in
    /// PostgreSQL. The request is a 500, and an ELIGIBLE reset deletes nothing — had the audit not gated
    /// execution, these rows would be gone. No grant, policy or role was changed to produce the failure.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task WhenTheAuditCannotBeWritten_NothingExecutes()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "1");
            var before = await SnapshotDedupAsync(ConnectorA1);
            var since = await DbNowAsync();

            HttpResponseMessage response;
            await using (var locker = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString))
            {
                await locker.OpenAsync();
                await using var tx = await locker.BeginTransactionAsync();
                await using (var lockCmd = locker.CreateCommand())
                {
                    lockCmd.Transaction = tx;
                    lockCmd.CommandText = "LOCK TABLE audit_log IN ACCESS EXCLUSIVE MODE";
                    await lockCmd.ExecuteNonQueryAsync();
                }

                response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                    $"/v1/connectors/{ConnectorA1}/backfill",
                    new { mode = "reset_sync_state", entities = new[] { "sale.order" } });

                await tx.RollbackAsync();
            }

            response.StatusCode.Should().Be(HttpStatusCode.InternalServerError,
                "an audit failure is a server fault, never a completed or degraded backfill");
            (await ErrorCodeOf(response)).Should().Be("INTERNAL_ERROR");

            (await SnapshotDedupAsync(ConnectorA1)).Should().Be(before,
                "the eligible reset never ran: the audit gates execution");
            (await ReadAuditsAsync(ConnectorA1, since)).Should().BeEmpty();
            factory.Secrets.HasSecretCalls.Should().Be(0);
            factory.Clients.CreateCalls.Should().Be(0);
        }, connectionOptions: "-c lock_timeout=1500");
    }

    // ── Q. Dry-run reset ──────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ADryRunReset_IsAudited_AndChangesNoRow()
    {
        await WithFixtureAsync(async factory =>
        {
            await SeedConnectorAsync(OrgA, ConnectorA1, revision: 5, verified: 5);
            await SeedDedupAsync(OrgA, ConnectorA1, "sale.order", "1");
            var before = await SnapshotDedupAsync(ConnectorA1);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgA).PostAsJsonAsync(
                $"/v1/connectors/{ConnectorA1}/backfill",
                new { mode = "reset_sync_state", dry_run = true, entities = new[] { "sale.order" } });

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await SnapshotDedupAsync(ConnectorA1)).Should().Be(before, "a dry run deletes nothing");
            (await ReadAuditsAsync(ConnectorA1, since)).Should().ContainSingle()
                .Which.Changes.Should().Contain("\"dry_run\": true");
        });
    }

    // ── The legacy route, on the real stack: the approved divergence ─────────

    /// <summary>
    /// The legacy route inherits the gate AND its own pre-existing mapping: a blocked reset is audited,
    /// changes nothing, and answers 400 BACKFILL_FAILED rather than the generic route's 409.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ALegacyBlockedReset_IsAudited_ChangesNothing_AndKeepsIts400()
    {
        await WithFixtureAsync(async factory =>
        {
            // OrgB owns exactly one Odoo connector, so the legacy sole-instance route resolves it.
            await SeedConnectorAsync(OrgB, ConnectorB1, revision: 7, verified: null);
            await SeedDedupAsync(OrgB, ConnectorB1, "sale.order", "1");
            var before = await SnapshotDedupAsync(ConnectorB1);
            var since = await DbNowAsync();

            var response = await factory.CreateClientForOrg(OrgB).PostAsync(
                "/v1/connectors/odoo/backfill",
                new StringContent(
                    JsonSerializer.Serialize(new OdooBackfillRequest { Mode = "reset_sync_state" }),
                    Encoding.UTF8, "application/json"));

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await ErrorCodeOf(response)).Should().Be("BACKFILL_FAILED");
            (await ReadAuditsAsync(ConnectorB1, since)).Should().ContainSingle();
            (await SnapshotDedupAsync(ConnectorB1)).Should().Be(before);
            factory.Clients.CreateCalls.Should().Be(0);
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private sealed class BackfillLiveRlsFactory(string? connectionOptions = null, Guid? deleteOnPlanRead = null)
        : WebApplicationFactory<Program>
    {
        public LiveRlsFakeSecretStore Secrets { get; } = new();
        public SyncLiveClientFactory Clients { get; } = new();
        public SyncLiveIngestFactory Ingest { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            var api = RlsHarnessEnvironment.ApiConnectionString!;
            var connectionString = connectionOptions is null
                ? api
                : new NpgsqlConnectionStringBuilder(api) { Options = connectionOptions }.ConnectionString;

            builder.UseSetting("Jwt:PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
            builder.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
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
                services.RemoveAll<IConnectorSecretCoordinationStore>();
                services.AddSingleton<IConnectorSecretCoordinationStore>(new UnreachableCoordinationStore());

                services.RemoveAll<IOdooApiClientFactory>();
                services.AddSingleton<IOdooApiClientFactory>(Clients);

                services.RemoveAll<IEventRepository>();
                services.AddSingleton<IEventRepository>(new OrqentraApi.Tests.Events.InMemoryEventRepository());

                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(Ingest);

                // D-1 ONLY: wrap the PRODUCTION discovery repository so the connector disappears at the
                // plan read — after authorization and before both the audit and the gate.
                if (deleteOnPlanRead is { } doomed)
                {
                    services.RemoveAll<IOdooDiscoveryRepository>();
                    services.AddScoped<IOdooDiscoveryRepository>(sp => new DeletingDiscoveryRepository(
                        new PostgresOdooDiscoveryRepository(sp.GetRequiredService<IConfiguration>()),
                        doomed));
                }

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

    /// <summary>Deletes the connector (admin fixture) the first time the plan is read, then delegates.</summary>
    private sealed class DeletingDiscoveryRepository(IOdooDiscoveryRepository inner, Guid connectorId)
        : IOdooDiscoveryRepository
    {
        private bool _deleted;

        public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
            => inner.SaveSnapshotAsync(snapshot, ct);

        public async Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
            string organizationId, Guid requested, CancellationToken ct = default)
        {
            if (!_deleted && requested == connectorId)
            {
                _deleted = true;
                await DeleteConnectorAsync(connectorId);
            }
            return await inner.GetLatestSnapshotAsync(organizationId, requested, ct);
        }
    }

    private static async Task WithFixtureAsync(
        Func<BackfillLiveRlsFactory, Task> body, string? connectionOptions = null, Guid? deleteOnPlanRead = null)
    {
        await CleanupAsync();
        var factory = new BackfillLiveRlsFactory(connectionOptions, deleteOnPlanRead);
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

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
    }

    private static async Task<DateTimeOffset> DbNowAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT now()";
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        // Npgsql materialises timestamptz as a UTC DateTime by default, so a boxed scalar cannot be
        // cast to DateTimeOffset. Ask for the offset form explicitly; it comes back at offset 0, which
        // is also the only form Npgsql will write back into a timestamptz parameter.
        return reader.GetFieldValue<DateTimeOffset>(0);
    }

    private readonly record struct AuditRow(string Organization, string Changes);

    /// <summary>
    /// backfill_started rows for one connector since a database-clock instant. Read through the ADMIN
    /// fixture because orqentra_api holds INSERT only on audit_log — verification, not a grant change.
    /// </summary>
    private static async Task<IReadOnlyList<AuditRow>> ReadAuditsAsync(Guid connectorId, DateTimeOffset since)
    {
        var rows = new List<AuditRow>();
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT organization_id::text, COALESCE(changes::text, '')
              FROM audit_log
             WHERE action = 'backfill_started'
               AND resource_type = 'connector'
               AND resource_id = @rid
               AND created_at >= @since
             ORDER BY created_at";
        cmd.Parameters.AddWithValue("rid", connectorId.ToString());
        cmd.Parameters.AddWithValue("since", since);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(new AuditRow(reader.GetString(0), reader.GetString(1)));
        return rows;
    }

    /// <summary>Both dedup tables for one connector, as exact row text — byte-identity is the assertion.</summary>
    private static async Task<string> SnapshotDedupAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT COALESCE((SELECT string_agg(row_to_json(r)::text, '|' ORDER BY r.record_model, r.record_id)
                               FROM odoo_synced_records r WHERE r.connector_id = @id), '')
                || '#' ||
                   COALESCE((SELECT string_agg(row_to_json(s)::text, '|' ORDER BY s.model_name)
                               FROM odoo_model_sync_state s WHERE s.connector_id = @id), '')";
        cmd.Parameters.AddWithValue("id", connectorId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<IReadOnlyList<string>> ReadDedupModelsAsync(Guid connectorId)
        => await ReadStringsAsync(
            "SELECT record_model || ':' || record_id FROM odoo_synced_records WHERE connector_id = @id " +
            "ORDER BY record_model, record_id", connectorId);

    private static async Task<IReadOnlyList<string>> ReadModelStateAsync(Guid connectorId)
        => await ReadStringsAsync(
            "SELECT model_name || '|' || status || '|' || COALESCE(last_seen_write_date, '<null>') || '|' || version " +
            "FROM odoo_model_sync_state WHERE connector_id = @id ORDER BY model_name",
            connectorId);

    private static async Task<IReadOnlyList<string>> ReadStringsAsync(string sql, Guid connectorId)
    {
        var values = new List<string>();
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("id", connectorId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            values.Add(reader.GetString(0));
        return values;
    }

    /// <summary>One dedup row and (idempotently) that model's sync-state row, via the admin fixture.</summary>
    private static async Task SeedDedupAsync(string organizationId, Guid connectorId, string model, string recordId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        await using (var dedup = conn.CreateCommand())
        {
            dedup.CommandText = @"
                INSERT INTO odoo_synced_records
                    (organization_id, connector_id, record_model, record_id, idempotency_key)
                VALUES (@org, @connector, @model, @record, @key)";
            dedup.Parameters.AddWithValue("org", Guid.Parse(organizationId));
            dedup.Parameters.AddWithValue("connector", connectorId);
            dedup.Parameters.AddWithValue("model", model);
            dedup.Parameters.AddWithValue("record", recordId);
            dedup.Parameters.AddWithValue("key", $"{connectorId}:{model}:{recordId}");
            await dedup.ExecuteNonQueryAsync();
        }

        await using var state = conn.CreateCommand();
        state.CommandText = @"
            INSERT INTO odoo_model_sync_state
                (organization_id, connector_id, model_name, last_seen_write_date, status, updated_at)
            VALUES (@org, @connector, @model, '2026-01-01 00:00:00', 'success', '2026-01-01T00:00:00Z')
            ON CONFLICT (organization_id, connector_id, model_name) DO NOTHING";
        state.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        state.Parameters.AddWithValue("connector", connectorId);
        state.Parameters.AddWithValue("model", model);
        await state.ExecuteNonQueryAsync();
    }

    private static async Task SeedConnectorAsync(
        string organizationId, Guid connectorId, long revision, long? verified,
        bool pendingMarker = false, int schemaVersion = Schema,
        string? credentialRef = null, bool legacySnapshot = false, string? eventTypeDefinitionsJson = null)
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
            orgCmd.Parameters.AddWithValue("name", $"Backfill Fixture Org {organizationId[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"backfill-fixture-{organizationId[..8]}");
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
                 'api_key', 'polling', 300, COALESCE(@declaration::jsonb, '[{""event_type"":""sale_order_cancelled"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_confirmed"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb),
                 @ues::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true,
                 @configuration::jsonb, @schema, @revision, @verified, @pending, @pending_at)";

        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        // A REFERENCE, never a credential value — and this is a disposable test database.
        cmd.Parameters.AddWithValue("cref", credentialRef
            ?? $"vault:secret/orqentra/development/organizations/{organizationId}/connectors/{connectorId}");
        cmd.Parameters.AddWithValue("ues", uesMapping);
        // H1b: every backfill here plans ["sale.order"], so the default (the literal above) is exactly sale.order's three
        // types — the smallest truthful declaration; an override is passed only for the coverage-refusal case.
        cmd.Parameters.Add(new NpgsqlParameter("declaration", NpgsqlDbType.Text)
        {
            Value = (object?)eventTypeDefinitionsJson ?? DBNull.Value,
        });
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

    /// <summary>Dedup rows and connectors only. audit_log is immutable and is never deleted.</summary>
    private static async Task CleanupAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();

        var ids = new[] { ConnectorA1, ConnectorA2, ConnectorB1 };

        foreach (var sql in new[]
                 {
                     "DELETE FROM odoo_synced_records WHERE connector_id = ANY(@ids)",
                     "DELETE FROM odoo_model_sync_state WHERE connector_id = ANY(@ids)",
                     "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)",
                 })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("ids", ids);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
