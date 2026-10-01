using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Events;
using OrqentraApi.Events.Models;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O1b — BACKFILL PAGING. The fixed 500-row read is gone: the REAL backfill executor pages the requested
/// range with the same second-boundary scanner as Sync, looks existing keys up per page, never touches the Sync
/// watermark, and never reports a silent success.
/// </summary>
public sealed class OdooPagedBackfillTests
{
    private const string OrgId = "01b10000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("01b10000-0000-4000-8000-0000000000c1");
    private const string Model = "sale.order";

    private static readonly DateTime Origin = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime At(int minutes) => Origin.AddMinutes(minutes);

    [Fact]
    public async Task FiveHundredAndOneRecords_AreAllRepublished_WithNoFixedCap()
    {
        var rig = new BackfillRig();
        for (var i = 1; i <= 501; i++) rig.Source.Put(Model, i, At(i));

        var result = await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        rig.Ingest.PostedIds().Should().HaveCount(501).And.OnlyHaveUniqueItems();
        result.Status.Should().Be("success");
        result.Models.Single().RecordsScanned.Should().Be(501);
        rig.Source.RequestsFor(Model).Where(r => !r.IsProbe).Should().OnlyContain(r => r.Limit == 200);
        rig.Source.RequestsFor(Model).Count(r => r.IsMain).Should().Be(3);
    }

    [Fact]
    public async Task MoreThanTwoHundredRecordsInOneSecond_AreRepublishedThroughTheCohort()
    {
        var rig = new BackfillRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(5).AddTicks((450 - i) * 1000L));

        var result = await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        rig.Ingest.PostedIds().Should().HaveCount(450).And.OnlyHaveUniqueItems();
        result.Models.Single().RecordsScanned.Should().Be(450);
        rig.Source.RequestsFor(Model).Where(r => r.IsCohort).Select(r => r.Term("id", ">")).Should().Equal(0, 200, 400);
    }

    [Fact]
    public async Task ThePageCeiling_IsPartialSuccess_WithAnExplicitWarning()
    {
        var rig = new BackfillRig { Limits = OdooScanLimits.Default with { PageSize = 10, MaxPagesPerModel = 2 } };
        for (var i = 1; i <= 100; i++) rig.Source.Put(Model, i, At(i));

        var result = await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        result.Models.Single().Status.Should().Be("partial_success");
        result.Status.Should().Be("partial_success", "a backfill that stopped early is never a silent success");
        result.Warnings.Should().Contain(w => w.Contains("page ceiling"));
    }

    [Fact]
    public async Task ACohortAboveTheCeiling_FailsTheModel_WithAnExplicitReason()
    {
        var rig = new BackfillRig { Limits = OdooScanLimits.Default with { PageSize = 2, CohortCeiling = 5 } };
        rig.Source.Put(Model, 1, At(1));
        for (var i = 2; i <= 8; i++) rig.Source.Put(Model, i, At(2).AddTicks(i));

        var result = await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        result.Models.Single().Status.Should().Be("failed");
        result.Models.Single().Error.Should().Contain("More than 5 records share one write_date second");
    }

    [Fact]
    public async Task RebuildMissing_LooksUpExistingKeysPerPage_InsideTheRequestedRange()
    {
        var rig = new BackfillRig();
        for (var i = 1; i <= 450; i++)
        {
            var at = At(i * 10);
            rig.Source.Put(Model, i, at, customize: r => r["date_order"] = OdooSourceTime.ToSource(at));
        }
        // Ids 1-10 already reached ClickHouse; the rest are missing.
        rig.Events.Inner.Seed(Enumerable.Range(1, 10).Select(i => new EventRecord
        {
            EventId = $"evt-{i}", OrganizationId = OrgId, ConnectorId = ConnectorId.ToString(),
            EventTime = OdooSourceTime.ToSource(At(i * 10)),
            Payload = $$"""{"_source_record_model":"sale.order","_source_record_id":"{{i}}","_source_event_type":"sale_order_confirmed"}""",
        }));
        var from = new DateTimeOffset(Origin);
        var to = new DateTimeOffset(At(4600));

        var result = await rig.RunAsync(ConnectorBackfillMode.RebuildMissing, from, to);

        result.Models.Single().EventsAlreadyPresent.Should().Be(10);
        result.Models.Single().EventsRepublished.Should().Be(440);
        rig.Events.Lookups.Should().HaveCount(5, "one lookup per processed page or cohort batch, never one for the whole range");
        rig.Events.Lookups.Should().OnlyContain(l => l.From >= from && l.To <= to);
        rig.Events.Lookups.Should().OnlyContain(l => l.To - l.From < TimeSpan.FromDays(2));
    }

    [Fact]
    public async Task ForceRepublish_NeverConsultsClickHouse()
    {
        var rig = new BackfillRig();
        for (var i = 1; i <= 250; i++) rig.Source.Put(Model, i, At(i));

        await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        rig.Events.Lookups.Should().BeEmpty();
        rig.Ingest.PostedIds().Should().HaveCount(250);
    }

    [Fact]
    public async Task ADryRun_ScansEveryPage_AndPublishesNothing()
    {
        var rig = new BackfillRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));

        var result = await rig.RunAsync(ConnectorBackfillMode.RebuildMissing, new DateTimeOffset(Origin), null, dryRun: true);

        rig.Ingest.Calls.Should().Be(0);
        result.Status.Should().Be("dry_run");
        result.Models.Single().RecordsScanned.Should().Be(450);
        result.Models.Single().EventsMissing.Should().Be(450);
    }

    [Fact]
    public async Task Backfill_NeverWritesTheSyncWatermark()
    {
        var rig = new BackfillRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        rig.History.SeedModelState(OrgId, ConnectorId, Model, null, lastSeenWriteDate: "2026-01-01 00:00:00", version: 5);

        await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        rig.History.StateWrites.Should().BeEmpty();
        var state = await rig.History.GetModelSyncStateAsync(OrgId, ConnectorId, Model);
        state!.Version.Should().Be(5);
        state.LastSeenWriteDate.Should().Be("2026-01-01 00:00:00");
    }

    [Fact]
    public async Task TheToBound_IsInclusiveAtTheDisplayedSecond_AndFromIsFloored()
    {
        var rig = new BackfillRig();
        var from = At(10).AddSeconds(30);
        var to = At(20).AddSeconds(15);
        rig.Source.Put(Model, 1, from.AddTicks(-1_000_000));           // 0.1 s before from's second → excluded
        rig.Source.Put(Model, 2, from.AddTicks(2_000_000));            // inside from's second → included
        rig.Source.Put(Model, 3, to.AddTicks(5_000_000));              // inside to's displayed second → included
        rig.Source.Put(Model, 4, to.AddSeconds(1));                    // the next second → excluded

        await rig.RunAsync(ConnectorBackfillMode.ForceRepublish,
            new DateTimeOffset(from.AddTicks(7_000_000)), new DateTimeOffset(to.AddTicks(9_000_000)));

        rig.Ingest.PostedIds().Should().BeEquivalentTo(["2", "3"]);
        var probe = rig.Source.RequestsFor(Model).First();
        probe.Term("write_date", ">=").Should().Be(OdooSourceTime.ToSource(from));
        probe.Term("write_date", "<").Should().Be(OdooSourceTime.ToSource(to.AddSeconds(1)));
    }

    [Fact]
    public async Task AFullSnapshotModel_KeepsIgnoringFrom_AsItAlwaysDid()
    {
        const string pricelist = "product.pricelist";
        var rig = new BackfillRig();
        rig.Source.Put(pricelist, 1, At(1));
        rig.Source.Put(pricelist, 2, At(100));

        await rig.RunAsync(ConnectorBackfillMode.ForceRepublish, new DateTimeOffset(At(50)), null, models: [pricelist]);

        rig.Ingest.PostedIds().Should().BeEquivalentTo(["1", "2"]);
    }

    [Fact]
    public async Task Json2_FailsClosed_ForBackfill_WithoutReadingTheSource()
    {
        var rig = new BackfillRig();
        rig.Source.ApiMode = OdooApiMode.Json2;
        rig.Source.Put(Model, 1, At(1));

        var result = await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        rig.Source.Requests.Should().BeEmpty();
        result.Models.Single().Error.Should().Be(OdooPagedExtraction.UnverifiedModeReason);
        result.Status.Should().Be("failed");
    }

    [Fact]
    public async Task AModelThatCannotBeRead_KeepsTheBackfillFromReportingSuccess()
    {
        var rig = new BackfillRig();
        rig.Source.Put(Model, 1, At(1));
        rig.Source.BeforeAnswer = (_, _) => new OdooFetchRecordsResult(false, [], "source down");

        var result = await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        result.Models.Single().Status.Should().Be("failed");
        result.Status.Should().Be("failed", "a failed model with zero failed records is still not a success");
    }

    [Fact]
    public async Task BackfillAndSync_OnTheSameVersion_DeliverAtLeastOnce_AndOnlyTheClaimOwnerMarks()
    {
        var source = new StatefulOdooSource();
        var history = new InMemoryOdooSyncHistoryRepository();
        var ingest = new RecordingIngest();
        source.Put(Model, 1, At(1));

        var backfill = new BackfillRig(source, history, ingest);
        var backfillRan = false;
        ingest.DuringSend = async (id, _) =>
        {
            // While Sync's POST for record 1 is in the air — Sync holds the claim — Backfill republishes it.
            if (backfillRan || id != "1") return;
            backfillRan = true;
            await backfill.RunAsync(ConnectorBackfillMode.ForceRepublish);
        };

        var sync = new OdooModelSyncOrchestrator(
            history, new FixedDiscovery(null), OdooSyncDispatchHarness.Real(ingest),
            NullLogger<OdooModelSyncOrchestrator>.Instance, new ManualClock());
        var outcome = await sync.RunAsync(Guid.NewGuid(), ConnectorId, OrgId, source, 7, "k", "db", null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One,
            CancellationToken.None);

        ingest.PostedIds().Count(id => id == "1").Should().Be(2, "Backfill and Sync may each deliver the version");
        history.ClaimAttempts.Should().HaveCount(2);
        history.ClaimAttempts[1].Outcome.Should().Be(OdooClaimAcquisitionStatus.InFlight,
            "Backfill met the claim Sync owns and did not take it");
        history.Marks.Should().ContainSingle().Which.Should().Match<(string, Guid Token, string Transition, bool Matched)>(
            m => m.Token == history.ClaimAttempts[0].CandidateToken && m.Transition == "dispatched" && m.Matched);
        outcome.Models.Single().Status.Should().Be("success");
        history.StateWrites.Should().OnlyContain(w => w.Result != null, "only Sync wrote a watermark");
    }

    // ── Rig ─────────────────────────────────────────────────────────────────

    private sealed class BackfillRig
    {
        private readonly InMemorySecretStore _secrets = new();

        public BackfillRig() : this(new StatefulOdooSource(), new InMemoryOdooSyncHistoryRepository(), new RecordingIngest()) { }

        public BackfillRig(StatefulOdooSource source, InMemoryOdooSyncHistoryRepository history, RecordingIngest ingest)
        {
            Source = source;
            History = history;
            Ingest = ingest;
            Reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
            _secrets.StoreSecretAsync(Reference, "api_key", "fixture-not-a-real-credential").GetAwaiter().GetResult();
        }

        public StatefulOdooSource Source { get; }
        public InMemoryOdooSyncHistoryRepository History { get; }
        public RecordingIngest Ingest { get; }
        public RecordingEvents Events { get; } = new();
        public ManualClock Clock { get; } = new();
        public OdooScanLimits Limits { get; init; } = OdooScanLimits.Default;
        public CredentialReference Reference { get; }

        public Task<OdooBackfillResult> RunAsync(
            ConnectorBackfillMode mode, DateTimeOffset? from = null, DateTimeOffset? to = null,
            bool dryRun = false, string[]? models = null)
        {
            var executor = new OdooBackfillExecutor(
                _secrets, new FixedClientFactory(Source), History, Events,
                OdooBackfillDispatchHarness.Real(Ingest),
                NullLogger<OdooBackfillExecutor>.Instance, Clock, Limits);

            return executor.ExecuteAsync(
                ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
                new OdooRuntimeConfiguration
                {
                    Scope = OdooConfigurationScope.Generic,
                    Url = "https://odoo.example.com", Database = "db", Username = "user",
                    ApiMode = OdooApiMode.XmlRpc, CredentialReference = Reference, ConfigurationRevision = 5,
                },
                new OdooBackfillExecution
                {
                    Mode = mode, DryRun = dryRun, From = from, To = to,
                    Plan = new OdooBackfillPlan
                    {
                        Models = models ?? [Model],
                        Warnings = [],
                        AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                    },
                }, TestEventTypeFences.One);
        }
    }

    /// <summary>The event store, recording every existing-key lookup window.</summary>
    private sealed class RecordingEvents : IEventRepository
    {
        public InMemoryEventRepository Inner { get; } = new();
        public List<(DateTimeOffset From, DateTimeOffset To)> Lookups { get; } = [];

        public Task<IReadOnlySet<(string RecordId, string EventType)>> GetExistingEventKeysForModelAsync(
            string organizationId, string connectorId, string modelName,
            DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default)
        {
            Lookups.Add((from ?? DateTimeOffset.MinValue, to ?? DateTimeOffset.MaxValue));
            return Inner.GetExistingEventKeysForModelAsync(organizationId, connectorId, modelName, from, to, ct);
        }

        public Task<IReadOnlyList<EventRecord>> ListRecentAsync(string organizationId, int limit, string? search = null, CancellationToken ct = default)
            => Inner.ListRecentAsync(organizationId, limit, search, ct);
        public Task<EventRecord?> GetByIdAsync(string eventId, string organizationId, CancellationToken ct = default)
            => Inner.GetByIdAsync(eventId, organizationId, ct);
        public Task<IReadOnlyDictionary<string, int>> CountTodayGroupedByConnectorAsync(string organizationId, CancellationToken ct = default)
            => Inner.CountTodayGroupedByConnectorAsync(organizationId, ct);
        public Task<DateTimeOffset?> GetLastEventTimeForModelAsync(string organizationId, string connectorId, string modelName, CancellationToken ct = default)
            => Inner.GetLastEventTimeForModelAsync(organizationId, connectorId, modelName, ct);
        public Task<long> CountByConnectorAsync(string organizationId, string connectorId, CancellationToken ct = default)
            => Inner.CountByConnectorAsync(organizationId, connectorId, ct);
        public Task<IReadOnlyDictionary<string, DateTimeOffset>> GetLastIngestionTimeGroupedByConnectorAsync(string organizationId, CancellationToken ct = default)
            => Inner.GetLastIngestionTimeGroupedByConnectorAsync(organizationId, ct);
    }
}
