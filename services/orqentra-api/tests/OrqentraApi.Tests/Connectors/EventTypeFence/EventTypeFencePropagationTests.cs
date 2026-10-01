using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.EventTypeFence;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors.EventTypeFence;

/// <summary>
/// RUNTIME EVENT-TYPE H1c-F3 — API FENCE PROPAGATION.
///
/// <para>
/// Every emitting run freezes the V042 generation from the SAME ownership-row read as the declaration it was
/// coverage-admitted against, carries it unchanged to every dispatch, and sends it as exactly one
/// <c>X-Orqentra-Event-Type-Fence</c> header. A 409 from the event endpoint is the (future, H1c-F4) ingest fence
/// refusal: <see cref="ConnectorDispatchOutcome.FenceRejected"/>, definitely not sent, and it stops the run.
/// </para>
///
/// <para>
/// The Odoo cases run the REAL generic orchestrator, the REAL eligibility service, the REAL
/// <see cref="OdooSyncExecutor"/> and <see cref="OdooModelSyncOrchestrator"/> — only the ownership row, Odoo and ingest
/// are doubles. The mid-run declaration change is a deterministic barrier inside the dispatcher, never a timing race.
/// </para>
/// </summary>
public sealed class EventTypeFencePropagationTests
{
    private const string OrgId = "0f300000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("0f300000-0000-4000-8000-0000000000c1");
    private const string Model = "sale.order";
    private static readonly DateTime Origin = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>A generation no fixture uses elsewhere, so finding it anywhere it must not be is unambiguous.</summary>
    private const long CanaryGeneration = 7_340_033;

    // ── The value object ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(1L)]
    [InlineData(2L)]
    [InlineData(long.MaxValue)]
    public void APositivePersistedGeneration_IsAFence_WithItsInvariantDecimalHeaderValue(long generation)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // A culture with non-ASCII native digits and a different group separator: the header must not care.
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            var fence = ConnectorEventTypeFence.FromPersisted(generation);
            fence.Generation.Should().Be(generation);
            fence.HeaderValue.Should().Be(generation.ToString(CultureInfo.InvariantCulture));
            fence.HeaderValue.Should().MatchRegex("^[1-9][0-9]*$");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void AnAbsentOrNonPositiveGeneration_IsCorruption_NeverAssumedToBeOne(long? generation)
    {
        var act = () => ConnectorEventTypeFence.FromPersisted(generation);
        var thrown = act.Should().Throw<ConnectorEventTypeFenceStateException>().Which;

        // Not a type the global filter maps to 409 / 400: it reaches the infrastructure (500) arm.
        thrown.Should().NotBeAssignableTo<InvalidOperationException>();
        thrown.Should().NotBeAssignableTo<ArgumentException>();
        thrown.Message.Should().NotContain((generation ?? 0).ToString(CultureInfo.InvariantCulture) + " ",
            "the refusal names no value");
    }

    [Fact]
    public void TheFence_HasNoPublicConstructor_NoDefault_AndNeverRendersItsNumber()
    {
        typeof(ConnectorEventTypeFence).IsSealed.Should().BeTrue();
        typeof(ConnectorEventTypeFence).IsValueType.Should().BeFalse("a struct would have a default(…) generation 0");
        typeof(ConnectorEventTypeFence).GetConstructors().Should().BeEmpty("only FromPersisted makes a fence");
        typeof(ConnectorEventTypeFence).GetProperties().Select(p => p.Name).Should().BeEquivalentTo(
            ["Generation", "HeaderValue"], "it carries the generation and nothing else - no declaration, no configuration");
        typeof(ConnectorEventTypeFence).GetProperty(nameof(ConnectorEventTypeFence.Generation))!.CanWrite.Should().BeFalse();

        var fence = ConnectorEventTypeFence.FromPersisted(CanaryGeneration);
        fence.ToString().Should().NotContain(CanaryGeneration.ToString(CultureInfo.InvariantCulture));
        $"{fence}".Should().NotContain(CanaryGeneration.ToString(CultureInfo.InvariantCulture));
    }

    // ── The transport ─────────────────────────────────────────────────────────

    private static ConnectorRawEvent Event() => new()
    {
        OrganizationId = OrgId,
        ConnectorId = ConnectorId,
        EventTime = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero),
        SourceCategory = "erp",
        SourceSystem = "odoo",
        SourceRaw = "sale.order/1",
        Payload = new JsonObject { ["_source_event_type"] = "sale_order_created" },
    };

    private static (ConnectorRawEventDispatcher Dispatcher, RecordingHttpHandler Http, CapturingLogger<ConnectorRawEventDispatcher> Logs)
        Dispatcher()
    {
        var http = new RecordingHttpHandler();
        var logs = new CapturingLogger<ConnectorRawEventDispatcher>();
        return (new ConnectorRawEventDispatcher(
            new PlainClientFactory(http),
            Options.Create(new ConnectorIngestOptions { IngestBaseUrl = "http://ingest.internal:3001" }),
            new TestIngestServiceTokens(),
            logs), http, logs);
    }

    private static string[] FenceHeaders(HttpRequestMessage request)
        => request.Headers.TryGetValues(ConnectorEventTypeFence.HeaderName, out var values) ? values.ToArray() : [];

    [Fact]
    public async Task TheFence_IsSentAsExactlyOneHeader_WithTheApprovedName_AndTheInvariantDecimalValue()
    {
        var (dispatcher, http, _) = Dispatcher();
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), ConnectorEventTypeFence.FromPersisted(CanaryGeneration),
            new ConnectorRequestProvenance("req-fence-R", "203.0.113.7"));

        var request = http.Requests.Should().ContainSingle().Subject;
        ConnectorEventTypeFence.HeaderName.Should().Be("X-Orqentra-Event-Type-Fence");
        request.Headers.Count(h => string.Equals(h.Key, ConnectorEventTypeFence.HeaderName, StringComparison.OrdinalIgnoreCase))
            .Should().Be(1, "one header, never repeated");
        FenceHeaders(request).Should().Equal(["7340033"], "one value: no comma, no whitespace, no alias, no grouping");
        request.RequestUri!.Query.Should().BeEmpty("the fence is never a query parameter");
    }

    [Fact]
    public async Task TheFence_ChangesNothingElse_BodyAuthorizationAndRequestIdAreAsBefore()
    {
        var (dispatcher, http, _) = Dispatcher();
        http.Respond(HttpStatusCode.Accepted, "{}");
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), ConnectorEventTypeFence.FromPersisted(1), new ConnectorRequestProvenance("req-fence-R", null));
        await dispatcher.DispatchAsync(Event(), ConnectorEventTypeFence.FromPersisted(CanaryGeneration), new ConnectorRequestProvenance("req-fence-R", null));

        http.Bodies[0].Should().Be(http.Bodies[1], "the fence never enters the body: two generations, byte-identical bodies");
        http.Bodies[1].Should().NotContain(CanaryGeneration.ToString(CultureInfo.InvariantCulture));
        http.Bodies[1].Should().NotContainEquivalentOf("fence");

        foreach (var request in http.Requests)
        {
            request.Headers.Select(h => h.Key.ToUpperInvariant()).Should().BeEquivalentTo(
                ["AUTHORIZATION", "X-REQUEST-ID", "X-ORQENTRA-EVENT-TYPE-FENCE"],
                "the dispatcher adds its credential, the operation's request id and the run's fence - nothing else");
            request.Headers.Authorization!.Scheme.Should().Be("Bearer");
            request.Headers.GetValues("X-Request-Id").Should().Equal("req-fence-R");
        }
    }

    [Fact]
    public async Task EveryDispatchOfOneRun_CarriesTheSameFence_IncludingAfterATransientFailure()
    {
        var (dispatcher, http, _) = Dispatcher();
        http.Respond(HttpStatusCode.ServiceUnavailable, "{}");
        http.Respond(HttpStatusCode.Accepted, "{}");

        var fence = ConnectorEventTypeFence.FromPersisted(42);
        var first = await dispatcher.DispatchAsync(Event(), fence, ConnectorRequestProvenance.System);
        var second = await dispatcher.DispatchAsync(Event(), fence, ConnectorRequestProvenance.System);

        first.Outcome.Should().Be(ConnectorDispatchOutcome.TransientFailed);
        second.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted);
        http.Requests.Select(FenceHeaders).Should().AllSatisfy(v => v.Should().Equal(["42"]),
            "the dispatcher has no retry of its own and nothing refreshes the fence between attempts");
    }

    [Fact]
    public async Task A409FromTheEventEndpoint_IsFenceRejected_DefinitelyNotSent()
    {
        var (dispatcher, http, logs) = Dispatcher();
        http.Respond(HttpStatusCode.Conflict, """{"error":"stale fence 7340033"}""");

        var result = await dispatcher.DispatchAsync(
            Event(), ConnectorEventTypeFence.FromPersisted(CanaryGeneration), new ConnectorRequestProvenance("req-409", null));

        result.Outcome.Should().Be(ConnectorDispatchOutcome.FenceRejected);
        result.Certainty.Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent);
        result.Outcome.Should().NotBe(ConnectorDispatchOutcome.TransientFailed);
        result.Outcome.Should().NotBe(ConnectorDispatchOutcome.PermanentRejected);
        result.Certainty.Should().NotBe(ConnectorDeliveryCertainty.PossiblyDelivered);
        result.Message.Should().Be(ConnectorDispatchMessages.FenceRejected, "fixed text: the body is never read");
        result.Message.Should().NotContain(CanaryGeneration.ToString(CultureInfo.InvariantCulture));

        logs.Entries.Should().ContainSingle(e => e.Template.Contains("event-type fence", StringComparison.Ordinal));
        logs.Entries.Should().AllSatisfy(e => e.Rendered.Should().NotContain(CanaryGeneration.ToString(CultureInfo.InvariantCulture)),
            "the generation is never logged");
    }

    [Theory]
    [InlineData(200, ConnectorDispatchOutcome.ProtocolFailed)]
    [InlineData(201, ConnectorDispatchOutcome.ProtocolFailed)]
    [InlineData(202, ConnectorDispatchOutcome.Accepted)]
    [InlineData(204, ConnectorDispatchOutcome.ProtocolFailed)]
    [InlineData(301, ConnectorDispatchOutcome.TransientFailed)]
    [InlineData(400, ConnectorDispatchOutcome.PermanentRejected)]
    [InlineData(401, ConnectorDispatchOutcome.ProtocolFailed)]
    [InlineData(403, ConnectorDispatchOutcome.ProtocolFailed)]
    [InlineData(404, ConnectorDispatchOutcome.ProtocolFailed)]
    [InlineData(408, ConnectorDispatchOutcome.TransientFailed)]
    [InlineData(409, ConnectorDispatchOutcome.FenceRejected)]
    [InlineData(410, ConnectorDispatchOutcome.TransientFailed)]
    [InlineData(413, ConnectorDispatchOutcome.PermanentRejected)]
    [InlineData(422, ConnectorDispatchOutcome.TransientFailed)]
    [InlineData(429, ConnectorDispatchOutcome.TransientFailed)]
    [InlineData(500, ConnectorDispatchOutcome.TransientFailed)]
    [InlineData(502, ConnectorDispatchOutcome.TransientFailed)]
    [InlineData(503, ConnectorDispatchOutcome.TransientFailed)]
    public async Task EveryStatus_KeepsItsMapping_AndOnly409BecameFenceRejected(int status, ConnectorDispatchOutcome expected)
    {
        var (dispatcher, http, _) = Dispatcher();
        http.Respond((HttpStatusCode)status, "{}");

        var result = await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().Be(expected);
        if (status != 409)
            result.Certainty.Should().NotBe(ConnectorDeliveryCertainty.DefinitelyNotSent,
                "only the fence refusal is contractually proof of non-delivery among HTTP answers");
    }

    [Fact]
    public async Task TheFenceValue_IsNeverLogged_OnAnyOutcome()
    {
        foreach (var status in new[] { 202, 400, 401, 409, 500 })
        {
            var (dispatcher, http, logs) = Dispatcher();
            http.Respond((HttpStatusCode)status, "{}");
            await dispatcher.DispatchAsync(Event(), ConnectorEventTypeFence.FromPersisted(CanaryGeneration), new ConnectorRequestProvenance("req-log", null));
            foreach (var e in logs.Entries)
            {
                e.Rendered.Should().NotContain(CanaryGeneration.ToString(CultureInfo.InvariantCulture));
                e.PropertyValues.Should().NotContain(CanaryGeneration.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    // ── Odoo sync: freeze, single read, pagination, next run ──────────────────

    private static ConnectorExecutionContext Operation(string requestId = "req-fence-sync")
        => ConnectorExecutionContext.ForOrganization(
            OrgId, ConnectorId, actorUserId: "8f900000-0000-4000-8000-0000000000ff",
            provenance: new ConnectorRequestProvenance(requestId, "203.0.113.7"));

    private static OdooSyncExecution SyncRequest()
        => new() { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } };

    private static StatefulOdooSource SourceWith(params int[] ids)
    {
        var source = new StatefulOdooSource();
        foreach (var id in ids) source.Put(Model, id, Origin.AddMinutes(id));
        return source;
    }

    private sealed record SyncRig(
        IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult> Orchestrator,
        LegacyBackedConfigurationRepository Ownership,
        InMemoryOdooSyncHistoryRepository History,
        InMemoryConnectorRepository Connectors);

    private static async Task<SyncRig> SyncRigAsync(
        StatefulOdooSource source, IConnectorRawEventDispatcher dispatcher, OdooScanLimits? limits = null,
        InMemoryOdooSyncHistoryRepository? sharedHistory = null)
    {
        var connectors = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);

        await connectors.CreateAsync(new ConnectorRecord
        {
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

        var history = sharedHistory ?? new InMemoryOdooSyncHistoryRepository();
        var modelSync = new OdooModelSyncOrchestrator(
            history, new FixedDiscovery(null), dispatcher, NullLogger<OdooModelSyncOrchestrator>.Instance,
            scanLimits: limits);

        return new SyncRig(
            D5TestWiring.BuildSyncOrchestrator(
                configuration, cfg, secrets, new FixedClientFactory(source),
                history, modelSync, new InMemoryEventRepository(), connectors),
            configuration, history, connectors);
    }

    [Fact]
    public async Task OdooSync_FreezesTheGenerationFromTheOneOwnershipRead_AndSendsItOnEveryEvent()
    {
        var dispatcher = new RecordingRawEventDispatcher();
        var rig = await SyncRigAsync(SourceWith(1, 2, 3), dispatcher);
        rig.Ownership.EventTypeFenceGeneration = CanaryGeneration;

        var run = await rig.Orchestrator.RunAsync(Operation(), SyncRequest());

        run.Ran.Should().BeTrue();
        rig.Ownership.OwnershipReads.Should().Be(1, "the generation comes from the SAME single ownership read as the declaration");
        dispatcher.Fences.Should().HaveCount(3).And.AllSatisfy(f => f.Generation.Should().Be(CanaryGeneration));
        dispatcher.Fences.Distinct().Should().ContainSingle("one frozen fence object for the whole run");
    }

    [Fact]
    public async Task OdooSync_ADeclarationChangeCommittedMidRun_DoesNotChangeThisRunsFence_AndTheNextRunSeesIt()
    {
        // 1. the run reads generation 1; 2. plan + coverage are frozen; 3. the barrier (inside the FIRST dispatch)
        // commits a declaration change that advances the persisted generation to 2; 4. the run continues;
        // 5. every remaining event still carries 1; 6. the next run carries 2.
        var dispatcher = new RecordingRawEventDispatcher();
        var rig = await SyncRigAsync(SourceWith(1, 2, 3, 4, 5), dispatcher, OdooScanLimits.Default with { PageSize = 2 });
        rig.Ownership.EventTypeFenceGeneration = 1;
        dispatcher.AfterDispatch = index =>
        {
            if (index == 0) rig.Ownership.EventTypeFenceGeneration = 2;
        };

        await rig.Orchestrator.RunAsync(Operation("req-run-1"), SyncRequest());

        rig.Ownership.EventTypeFenceGeneration.Should().Be(2, "the barrier really did advance the persisted generation");
        rig.Ownership.OwnershipReads.Should().Be(1, "no read after admission: not after the plan, a page or a dispatch");
        dispatcher.Events.Should().HaveCount(5, "three pages of the paginated sync all ran");
        dispatcher.Fences.Should().AllSatisfy(f => f.Generation.Should().Be(1,
            "this run stays on the fence it was admitted with; ingest (H1c-F4) refuses it, nothing here refreshes it"));

        var nextDispatcher = new RecordingRawEventDispatcher();
        var next = await SyncRigAsync(SourceWith(6), nextDispatcher);
        next.Ownership.EventTypeFenceGeneration = rig.Ownership.EventTypeFenceGeneration;
        await next.Orchestrator.RunAsync(Operation("req-run-2"), SyncRequest());

        nextDispatcher.Fences.Should().ContainSingle().Which.Generation.Should().Be(2, "the next run reads the new generation");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-3L)]
    public async Task OdooSync_ACorruptPersistedGeneration_FailsClosedBeforeAnyWork(long? generation)
    {
        var dispatcher = new RecordingRawEventDispatcher();
        var source = SourceWith(1, 2);
        var rig = await SyncRigAsync(source, dispatcher);
        rig.Ownership.EventTypeFenceGeneration = generation;

        var act = () => rig.Orchestrator.RunAsync(Operation(), SyncRequest());

        await act.Should().ThrowAsync<ConnectorEventTypeFenceStateException>("never 'assume 1', never a coverage refusal");
        dispatcher.Events.Should().BeEmpty();
        rig.History.StartedRuns.Should().BeEmpty("no run row, no Vault, no vendor call happens before admission");
    }

    // ── Odoo sync: FenceRejected ──────────────────────────────────────────────

    [Fact]
    public async Task OdooSync_FenceRejected_StopsTheRun_ReleasesTheClaim_AndTheNextRunResendsUnderTheNewFence()
    {
        var dispatcher = new RecordingRawEventDispatcher()
            .Respond(ConnectorDispatchResult.Accepted(), ConnectorDispatchResult.FenceRejected());
        var history = new InMemoryOdooSyncHistoryRepository();
        var rig = await SyncRigAsync(SourceWith(1, 2, 3, 4), dispatcher, OdooScanLimits.Default with { PageSize = 2 }, history);

        var run = await rig.Orchestrator.RunAsync(Operation(), SyncRequest());

        dispatcher.Events.Should().HaveCount(2, "nothing after the refusal is sent under the superseded fence - no same-run retry");
        run.Result!.Status.Should().Be("failed", "the run is aborted");
        var finished = history.FinishedRuns.Should().ContainSingle().Subject;
        finished.Status.Should().Be("failed");
        finished.ErrorMessage.Should().Be(ConnectorEventTypeFenceMessages.Superseded);
        finished.ErrorMessage.Should().StartWith("event_type_fence_superseded");
        history.Marks.Where(m => m.Matched).Select(m => m.Transition)
            .Should().Equal(["dispatched", "failed"], "the refused record's claim is RELEASED, never marked dispatched");
        history.StateWrites.Should().AllSatisfy(w => string.CompareOrdinal(w.LastSeenWriteDate, "2026-03-01 00:02:00")
            .Should().BeLessThan(0, "the cursor may hold the accepted prefix, but never moves to or past the refused record"));

        var record = await rig.Connectors.FindAsync(ConnectorId, OrgId);
        record!.Health.HealthStatus.Should().Be("healthy", "a superseded run is not a source failure");
        record.Health.LastSuccessfulSyncAt.Should().BeNull("and not a clean sync either");

        // A NEW, independently admitted run under the newer generation resends exactly what was not accepted.
        var nextDispatcher = new RecordingRawEventDispatcher();
        var next = await SyncRigAsync(SourceWith(1, 2, 3, 4), nextDispatcher, OdooScanLimits.Default with { PageSize = 2 }, history);
        next.Ownership.EventTypeFenceGeneration = 2;
        await next.Orchestrator.RunAsync(Operation("req-next"), SyncRequest());

        nextDispatcher.Events.Select(e => e.SourceRaw).Should().HaveCount(3, "record 1 is a duplicate; 2, 3 and 4 are sent");
        nextDispatcher.Fences.Should().AllSatisfy(f => f.Generation.Should().Be(2));
    }

    [Fact]
    public async Task OdooSync_AContradictoryFenceRejectedPair_IsNotTreatedAsARefusal()
    {
        // Only the factory's closed pair stops the run; a FenceRejected outcome claiming PossiblyDelivered retains.
        var dispatcher = new RecordingRawEventDispatcher().Respond(
            new ConnectorDispatchResult(ConnectorDispatchOutcome.FenceRejected, "x") { Certainty = ConnectorDeliveryCertainty.PossiblyDelivered });
        var rig = await SyncRigAsync(SourceWith(1, 2), dispatcher);

        await rig.Orchestrator.RunAsync(Operation(), SyncRequest());

        dispatcher.Events.Should().HaveCount(2, "the ambiguous branch counts it failed and continues");
        rig.History.Marks.Where(m => m.Transition == "failed").Should().BeEmpty("an ambiguous result never releases a claim");
    }

    // ── Odoo backfill ─────────────────────────────────────────────────────────

    private static async Task<OdooBackfillResult> BackfillAsync(
        StatefulOdooSource source, RecordingRawEventDispatcher dispatcher, ConnectorEventTypeFence fence,
        ConnectorBackfillMode mode = ConnectorBackfillMode.ForceRepublish, string[]? models = null)
    {
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
        await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

        var executor = new OdooBackfillExecutor(
            secrets, new FixedClientFactory(source), new InMemoryOdooSyncHistoryRepository(),
            new InMemoryEventRepository(), dispatcher,
            NullLogger<OdooBackfillExecutor>.Instance, new ManualClock(), OdooScanLimits.Default with { PageSize = 2 });

        return await executor.ExecuteAsync(
            Operation("req-backfill"),
            new OdooRuntimeConfiguration
            {
                Scope = OdooConfigurationScope.Generic,
                Url = "https://odoo.example.com", Database = "db", Username = "user",
                ApiMode = OdooApiMode.XmlRpc, CredentialReference = reference, ConfigurationRevision = 5,
            },
            new OdooBackfillExecution
            {
                Mode = mode,
                DryRun = false,
                Plan = new OdooBackfillPlan
                {
                    Models = models ?? [Model],
                    Warnings = [],
                    AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                },
            },
            fence);
    }

    [Fact]
    public async Task OdooBackfill_SendsTheRunsFrozenFence_OnEveryRecordOfEveryPage()
    {
        var dispatcher = new RecordingRawEventDispatcher();

        var result = await BackfillAsync(SourceWith(1, 2, 3, 4, 5), dispatcher, ConnectorEventTypeFence.FromPersisted(CanaryGeneration));

        result.TotalEventsRepublished.Should().Be(5);
        dispatcher.Fences.Should().HaveCount(5).And.AllSatisfy(f => f.Generation.Should().Be(CanaryGeneration));
    }

    [Fact]
    public async Task OdooBackfill_FenceRejected_StopsTheBackfill_WritesNothing_AndNeverRetriesUnderTheSameFence()
    {
        var dispatcher = new RecordingRawEventDispatcher()
            .Respond(ConnectorDispatchResult.Accepted(), ConnectorDispatchResult.FenceRejected());

        var result = await BackfillAsync(SourceWith(1, 2, 3, 4, 5), dispatcher, TestEventTypeFences.One,
            models: [Model, "account.move"]);

        dispatcher.Events.Should().HaveCount(2, "the backfill stops at the refusal: no later record, page or model");
        result.Status.Should().Be("failed");
        result.TotalEventsRepublished.Should().Be(1);
        result.Models.Should().ContainSingle("the second model never starts under a superseded fence")
            .Which.Error.Should().Be(ConnectorEventTypeFenceMessages.Superseded);
    }

    [Fact]
    public async Task OdooBackfill_ResetSyncState_DispatchesNothing_SoNoFenceIsEverSent()
    {
        var dispatcher = new RecordingRawEventDispatcher();

        await BackfillAsync(SourceWith(1, 2), dispatcher, TestEventTypeFences.One, ConnectorBackfillMode.ResetSyncState);

        dispatcher.Events.Should().BeEmpty();
        dispatcher.Fences.Should().BeEmpty();
    }
}
