using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ONE ODOO OPERATION, ONE REQUEST ID — through the REAL executors, all the way to the dispatch.
///
/// Sync: generic operation orchestrator → <see cref="OdooSyncExecutor"/> → <see cref="OdooModelSyncOrchestrator"/>
/// → row dispatch. Backfill: <see cref="OdooBackfillExecutor"/> → rebuild → per-model backfill → row dispatch.
/// Every row an operation dispatches must carry that operation's provenance, unchanged; nothing on the way may
/// substitute <see cref="ConnectorRequestProvenance.System"/> or mint a per-row id.
/// </summary>
public sealed class OdooRequestIdPropagationTests
{
    private const string OrgId = "01d00000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("01d00000-0000-4000-8000-0000000000c1");
    private const string Model = "sale.order";
    private static readonly DateTime Origin = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    private static ConnectorExecutionContext Operation(string requestId)
        => ConnectorExecutionContext.ForOrganization(
            OrgId, ConnectorId, actorUserId: "8f900000-0000-4000-8000-0000000000ff",
            provenance: new ConnectorRequestProvenance(requestId, "203.0.113.7"));

    private static StatefulOdooSource SourceWith(params int[] ids)
    {
        var source = new StatefulOdooSource();
        foreach (var id in ids) source.Put(Model, id, Origin.AddMinutes(id));
        return source;
    }

    // ── Sync ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OdooSync_EveryRowOfOneOperation_IsDispatchedUnderThatOperationsRequestId()
    {
        var dispatcher = new RecordingRawEventDispatcher();
        var sync = await SyncRigAsync(SourceWith(1, 2, 3), dispatcher);

        await sync.RunAsync(Operation("req-sync-R"), new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } });

        dispatcher.Events.Should().HaveCount(3);
        dispatcher.Provenances.Select(p => p.RequestId).Should().Equal("req-sync-R", "req-sync-R", "req-sync-R");
        dispatcher.Events.Select(e => e.SourceRaw).Distinct().Should().HaveCount(3, "each event keeps its own identity");
    }

    [Fact]
    public async Task OdooSync_ALaterOperation_DispatchesUnderItsOwnRequestId()
    {
        var first = new RecordingRawEventDispatcher();
        var second = new RecordingRawEventDispatcher();

        await (await SyncRigAsync(SourceWith(1), first)).RunAsync(
            Operation("req-run-1"), new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } });
        await (await SyncRigAsync(SourceWith(1), second)).RunAsync(
            Operation("req-run-2"), new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } });

        first.Provenances.Should().ContainSingle().Which.RequestId.Should().Be("req-run-1");
        second.Provenances.Should().ContainSingle().Which.RequestId.Should().Be("req-run-2");
    }

    [Fact]
    public async Task OdooSync_ANonHttpOperation_DispatchesWithSystemProvenance()
    {
        var dispatcher = new RecordingRawEventDispatcher();
        var sync = await SyncRigAsync(SourceWith(1, 2), dispatcher);

        await sync.RunAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId, provenance: ConnectorRequestProvenance.System),
            new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } });

        dispatcher.Provenances.Should().HaveCount(2).And.AllSatisfy(p => p.Should().Be(ConnectorRequestProvenance.System));
    }

    // ── Backfill ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task OdooBackfill_EveryRowOfOneOperation_IsDispatchedUnderThatOperationsRequestId()
    {
        var dispatcher = new RecordingRawEventDispatcher();

        var result = await RunBackfillAsync(SourceWith(1, 2, 3), dispatcher, Operation("req-backfill-R"));

        result.TotalEventsRepublished.Should().Be(3);
        dispatcher.Events.Should().HaveCount(3);
        dispatcher.Provenances.Select(p => p.RequestId)
            .Should().Equal("req-backfill-R", "req-backfill-R", "req-backfill-R");
        dispatcher.Events.Select(e => e.SourceRaw).Distinct().Should().HaveCount(3);
    }

    // ── Rigs ──────────────────────────────────────────────────────────────────

    private static async Task<IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>>
        SyncRigAsync(StatefulOdooSource source, RecordingRawEventDispatcher dispatcher)
    {
        var connectors = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);

        await connectors.CreateAsync(new ConnectorRecord
        {
            // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            ConnectorId = ConnectorId, OrganizationId = OrgId, ConnectorType = "erp", SourceSystem = "odoo",
            CredentialRef = reference.ToString(), AuthMethod = "api_key", TransportMode = "polling",
            PollingIntervalSec = 300, Version = "17.0", Enabled = true,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
        });
        await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

        var (_, configuration) = D5TestWiring.BuildResolver(connectors, cfg);
        configuration.SetColumns(
            ConnectorId, 5,
            schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
            verifiedRevision: 5,
            pending: null,
            document: ConnectorConfigurationDocument.Create(
            [
                new(OdooConfigurationProvider.Keys.Url, ConnectorConfigurationValue.FromString("https://odoo.example.com")),
                new(OdooConfigurationProvider.Keys.Database, ConnectorConfigurationValue.FromString("db")),
                new(OdooConfigurationProvider.Keys.Username, ConnectorConfigurationValue.FromString("user")),
                new(OdooConfigurationProvider.Keys.ApiMode, ConnectorConfigurationValue.FromString(OdooApiMode.XmlRpc)),
            ]));

        var history = new InMemoryOdooSyncHistoryRepository();
        var modelSync = new OdooModelSyncOrchestrator(
            history, new FixedDiscovery(null), dispatcher, NullLogger<OdooModelSyncOrchestrator>.Instance);

        return D5TestWiring.BuildSyncOrchestrator(
            configuration, cfg, secrets, new FixedClientFactory(source),
            history, modelSync, new InMemoryEventRepository(), connectors);
    }

    private static async Task<OdooBackfillResult> RunBackfillAsync(
        StatefulOdooSource source, RecordingRawEventDispatcher dispatcher, ConnectorExecutionContext context)
    {
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
        await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

        var executor = new OdooBackfillExecutor(
            secrets, new FixedClientFactory(source), new InMemoryOdooSyncHistoryRepository(),
            new InMemoryEventRepository(), dispatcher,
            NullLogger<OdooBackfillExecutor>.Instance, new ManualClock(), OdooScanLimits.Default);

        return await executor.ExecuteAsync(
            context,
            new OdooRuntimeConfiguration
            {
                Scope = OdooConfigurationScope.Generic,
                Url = "https://odoo.example.com", Database = "db", Username = "user",
                ApiMode = OdooApiMode.XmlRpc, CredentialReference = reference, ConfigurationRevision = 5,
            },
            new OdooBackfillExecution
            {
                Mode = ConnectorBackfillMode.ForceRepublish,
                DryRun = false,
                Plan = new OdooBackfillPlan
                {
                    Models = [Model],
                    Warnings = [],
                    AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                },
            }, TestEventTypeFences.One);
    }
}
