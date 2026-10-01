using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O1b — PAGED EXTRACTION, THE SOURCE-DERIVED CURSOR AND H1 RECONCILIATION, against a stateful source.
///
/// Every test drives the REAL orchestrator against <see cref="StatefulOdooSource"/>, which honours the domain,
/// order and limit and hides the microseconds Odoo keeps behind a second-precision write_date. Nothing here can
/// pass by a fake returning "all the rows". Ownership and version semantics come from the in-memory history
/// double; the SQL itself is proven in OdooPagedSyncRlsTests.
/// </summary>
public sealed class OdooPagedSyncTests
{
    private const string OrgId = "01b00000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("01b00000-0000-4000-8000-0000000000c1");
    private const string Model = "sale.order";

    private static readonly DateTime Origin = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Record i's true write time: i minutes after the origin.</summary>
    private static DateTime At(int minutes) => Origin.AddMinutes(minutes);

    private static string Src(DateTime t) => OdooSourceTime.ToSource(OdooSourceTime.Floor(t));

    // ══ Limits ═══════════════════════════════════════════════════════════════════

    [Fact]
    public void TheApprovedLimits_AreExactlyTheFrozenValues()
    {
        OdooScanLimits.Default.PageSize.Should().Be(200);
        OdooScanLimits.Default.MaxPagesPerModel.Should().Be(250);
        OdooScanLimits.Default.ModelTimeBudget.Should().Be(TimeSpan.FromMinutes(10));
        OdooScanLimits.Default.CohortCeiling.Should().Be(20_000);
        OdooModelSyncOrchestrator.WatermarkOverlap.Should().Be(TimeSpan.FromMinutes(30));
    }

    // ══ Page sizes ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task OneHundredAndOneRecords_AreAllRead_NotCappedAt100()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 101; i++) rig.Source.Put(Model, i, At(i));

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().BeEquivalentTo(Enumerable.Range(1, 101).Select(i => i.ToString()));
        outcome.Models.Single().Status.Should().Be("success");
        outcome.TotalFetched.Should().Be(101);

        var requests = rig.Source.RequestsFor(Model).ToList();
        requests[0].IsProbe.Should().BeTrue();
        requests[0].Limit.Should().Be(1);
        requests.Skip(1).Should().OnlyContain(r => r.IsMain && r.Limit == 200,
            "a short first page is the tail: no fixed id-desc cap, no second request");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(101)));
    }

    [Fact]
    public async Task ExactlyTwoHundredRecords_TakeAFullPage_ThenACohortThatProvesTheLastSecondComplete()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 200; i++) rig.Source.Put(Model, i, At(i));

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().HaveCount(200).And.OnlyHaveUniqueItems();
        outcome.Models.Single().Status.Should().Be("success");

        var requests = rig.Source.RequestsFor(Model).ToList();
        requests.Select(r => r.Order).Should().Equal(
            OdooSourceOrder.WriteDateDescIdDesc, OdooSourceOrder.WriteDateAscIdAsc, OdooSourceOrder.IdAsc);
        requests[2].Term("write_date", ">=").Should().Be(Src(At(200)));
        requests[2].Term("write_date", "<").Should().Be(Src(At(200).AddSeconds(1)));
        requests[2].Term("id", ">").Should().Be(0);
    }

    [Fact]
    public async Task TwoHundredAndOneRecords_SpanTwoMainPages_EachReadExactlyOnce()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 201; i++) rig.Source.Put(Model, i, At(i));

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().HaveCount(201).And.OnlyHaveUniqueItems();
        outcome.TotalFetched.Should().Be(201, "the rows of the page's last second are re-read by the cohort, not counted twice");
        var requests = rig.Source.RequestsFor(Model).ToList();
        requests.Count(r => r.IsMain).Should().Be(2);
        requests.Last().Term("write_date", ">=").Should().Be(Src(At(200).AddSeconds(1)),
            "the scan continues from the second after the completed cohort");
    }

    [Fact]
    public async Task FiveHundredAndOneRecords_ArePagedWithoutOffsets_AndBoundedByOneCutoff()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 501; i++) rig.Source.Put(Model, i, At(i));

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().HaveCount(501).And.OnlyHaveUniqueItems();
        outcome.Models.Single().Status.Should().Be("success");

        var requests = rig.Source.RequestsFor(Model).ToList();
        requests.Count(r => r.IsMain).Should().Be(3);
        requests.Where(r => !r.IsProbe).Should().OnlyContain(r => r.Limit == 200);
        requests.Where(r => r.IsMain).Select(r => r.Term("write_date", "<")).Distinct().Should().ContainSingle()
            .Which.Should().Be(Src(At(501).AddSeconds(1)), "one probed cutoff bounds every page of the window");
        requests.SelectMany(r => r.Domain).Select(t => (string)t[0]).Should().OnlyContain(f => f == "write_date" || f == "id",
            "the scan is keyset-only: no offset of any kind");
    }

    [Fact]
    public async Task MoreThanTwoHundredRecordsInOneSecond_AreAllVisitedThroughTheIdKeyset()
    {
        var rig = new SyncRig();
        // 450 rows in ONE displayed second, with hidden microseconds deliberately NOT in id order.
        var random = new Random(7);
        var micros = Enumerable.Range(0, 450).Select(_ => random.Next(0, 999_999)).ToArray();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(5).AddTicks(micros[i - 1] * 10L));

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().HaveCount(450).And.OnlyHaveUniqueItems();
        outcome.TotalFetched.Should().Be(450, "main-page rows of the boundary second are discarded, not counted");
        outcome.Models.Single().Status.Should().Be("success");

        var requests = rig.Source.RequestsFor(Model).ToList();
        var mainPageIds = OdooFakeSearch.Apply(
                Enumerable.Range(1, 450).Select(i => rig.Source.GetRaw(Model, i)),
                requests.First(r => r.IsMain).Domain, 200, OdooSourceOrder.WriteDateAscIdAsc)
            .Records.Select(r => (int)r["id"]!).ToHashSet();
        mainPageIds.Should().NotBeEquivalentTo(Enumerable.Range(1, 200),
            "within one second the main order follows microseconds, which is why the second is re-read by id");
        requests.Where(r => r.IsCohort).Select(r => r.Term("id", ">")).Should().Equal(0, 200, 400);
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(5)));
    }

    [Fact]
    public async Task ACohortAboveTheCeiling_FailsTheModel_BeforeThatSecond_AndHoldsTheWatermark()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 10; i++) rig.Source.Put(Model, i, At(i));
        for (var i = 11; i <= 20_011; i++) rig.Source.Put(Model, i, At(100).AddTicks(i));

        var outcome = await rig.RunAsync();

        var model = outcome.Models.Single();
        model.Status.Should().Be("failed", "a second that cannot be paged safely is a hard stop, never a silent truncation");
        rig.Source.RequestsFor(Model).Count(r => r.IsCohort).Should().Be(101);
        rig.Ingest.Calls.Should().Be(20_010, "the ten earlier rows and the cohort pages within the ceiling were processed");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(10)), "the watermark never enters the incomplete second");
        rig.History.SavedModelRuns.Single().Error.Should().Contain("20000");
        outcome.DecideRunStatus().Should().Be("partial_success", "records were dispatched before the stop");
    }

    // ══ H1: full current-state reconciliation ═══════════════════════════════════

    [Fact]
    public async Task ANeverSyncedModel_ScansWithNoLowerBound_AndInsertsTheFirstWatermark()
    {
        var rig = new SyncRig();
        rig.Source.Put(Model, 1, new DateTime(2019, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        rig.Source.Put(Model, 2, At(1));

        await rig.RunAsync();

        rig.Source.RequestsFor(Model).Should().OnlyContain(r => r.Term("write_date", ">=") == null || r.IsCohort,
            "H1 has no write_date lower bound");
        rig.Ingest.PostedIds().Should().BeEquivalentTo(["1", "2"]);
        rig.History.StateWrites.First().Should().Match<InMemoryOdooSyncHistoryRepository.StateWriteRecord>(
            w => w.Kind == "insert" && w.Result == 1);
    }

    [Fact]
    public async Task LegacyStateWithOnlyLastSuccessfulSyncAt_IsIgnoredAsACursor()
    {
        var rig = new SyncRig();
        rig.History.SeedModelState(OrgId, ConnectorId, Model,
            lastSuccessfulSyncAt: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero), lastSeenWriteDate: null, version: 3);
        rig.Source.Put(Model, 1, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        await rig.RunAsync();

        rig.Source.RequestsFor(Model).First().Term("write_date", ">=").Should().BeNull(
            "last_successful_sync_at is informational only; a NULL source watermark means H1");
        rig.Ingest.PostedIds().Should().Equal("1");
        rig.History.StateWrites.First().ExpectedVersion.Should().Be(3);
    }

    [Fact]
    public async Task H1_DispatchesTheCurrentVersionsTheOldCappedSyncMissed_AndAbsorbsTheRest()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 150; i++) rig.Source.Put(Model, i, At(i));
        // The pre-O1b sync read id desc, limit 100: only the newest 100 ids were ever dispatched.
        for (var i = 51; i <= 150; i++) rig.SeedDispatched(i);
        rig.History.SeedModelState(OrgId, ConnectorId, Model, DateTimeOffset.UtcNow, lastSeenWriteDate: null);

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().BeEquivalentTo(Enumerable.Range(1, 50).Select(i => i.ToString()),
            "the missed current versions are dispatched, and nothing already dispatched is sent again");
        outcome.Models.Single().DuplicatesSkipped.Should().Be(100);
        outcome.Models.Single().Status.Should().Be("success");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(150)));
    }

    [Fact]
    public async Task H1_SpansSeveralRuns_WithAProgressiveWatermark_UntilItCompletes()
    {
        var rig = new SyncRig { Limits = OdooScanLimits.Default with { PageSize = 10, MaxPagesPerModel = 3 } };
        for (var i = 1; i <= 100; i++) rig.Source.Put(Model, i, At(i * 60));

        var statuses = new List<string>();
        var watermarks = new List<string?>();
        for (var run = 0; run < 20; run++)
        {
            var outcome = await rig.RunAsync();
            statuses.Add(outcome.Models.Single().Status);
            watermarks.Add(rig.State()?.LastSeenWriteDate);
            if (statuses[^1] == "success") break;
            outcome.Warnings.Should().Contain(w => w.Contains(run == 0 ? "reconciliation is incomplete" : "page ceiling"),
                "an incomplete window is always said out loud");
        }

        statuses.First().Should().Be("partial_success", "a page ceiling never reports success");
        statuses.Last().Should().Be("success");
        statuses.Count.Should().BeGreaterThan(2);
        watermarks.Should().BeInAscendingOrder(StringComparer.Ordinal);
        rig.Ingest.PostedIds().Should().HaveCount(100).And.OnlyHaveUniqueItems();
        watermarks.Last().Should().Be(Src(At(6000)));
    }

    [Fact]
    public async Task H1_DoesNotReconstructHistory_OverwrittenDeletedOrArchivedRecords()
    {
        var rig = new SyncRig();
        rig.Source.Put(Model, 1, At(1));
        rig.Source.Put(Model, 1, At(2));                                 // overwritten: only the current version exists
        rig.Source.Put(Model, 2, At(3));
        rig.Source.Remove(Model, 2);                                     // deleted
        rig.Source.Put(Model, 3, At(4), customize: r => r["active"] = false); // archived, hidden by active_test
        rig.Source.Put(Model, 4, At(5));

        await rig.RunAsync();

        rig.Ingest.PostedIds().Should().BeEquivalentTo(["1", "4"]);
        rig.Ingest.Posts.Where(p => p.RecordId == "1").Should().ContainSingle(
            "the intermediate version of record 1 is gone from the source and is not invented");
    }

    [Fact]
    public async Task AMalformedWatermark_IsUntrusted_ReconcilesFromScratch_AndIsNeverEchoed()
    {
        const string malformed = "2026-03-01T00:00:00Z";
        var rig = new SyncRig();
        rig.History.SeedModelState(OrgId, ConnectorId, Model, null, lastSeenWriteDate: malformed, version: 4);
        rig.Source.Put(Model, 1, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var outcome = await rig.RunAsync();

        rig.Source.RequestsFor(Model).First().Term("write_date", ">=").Should().BeNull();
        rig.Ingest.PostedIds().Should().Equal("1");
        outcome.Warnings.Should().Contain(w => w.Contains("not in the expected format"));
        outcome.Warnings.Should().NotContain(w => w.Contains(malformed));
        rig.State()!.LastSeenWriteDate.Should().Be("2020-01-01 00:00:00", "the next terminal prefix replaces it");
        outcome.Models.Single().Status.Should().Be("success");
    }

    // ══ The steady-state cursor ═══════════════════════════════════════════════

    [Fact]
    public async Task AValidWatermark_ReReadsThirtyMinutesBelowIt_Inclusive_AndNothingOlder()
    {
        var rig = new SyncRig();
        var watermark = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        rig.History.SeedModelState(OrgId, ConnectorId, Model, null, lastSeenWriteDate: Src(watermark), version: 2);
        rig.Source.Put(Model, 1, watermark.AddMinutes(-30).AddSeconds(-1));
        rig.Source.Put(Model, 2, watermark.AddMinutes(-30));
        rig.Source.Put(Model, 3, watermark.AddMinutes(-30).AddTicks(5_000_000));
        rig.Source.Put(Model, 4, watermark);
        rig.Source.Put(Model, 5, watermark.AddMinutes(10));

        await rig.RunAsync();

        rig.Source.RequestsFor(Model).First().Term("write_date", ">=").Should().Be("2026-03-01 11:30:00");
        rig.Ingest.PostedIds().Should().BeEquivalentTo(["2", "3", "4", "5"], "record 1 is older than the overlap and is not read");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(watermark.AddMinutes(10)));
    }

    [Fact]
    public async Task ZeroSourceRows_IsSuccess_ReadsOnlyTheProbe_AndInventsNoWatermark()
    {
        var rig = new SyncRig();

        var outcome = await rig.RunAsync();

        outcome.Models.Single().Status.Should().Be("success");
        rig.Source.RequestsFor(Model).Should().ContainSingle().Which.IsProbe.Should().BeTrue();
        rig.History.StateWrites.Should().BeEmpty();
        rig.State()!.LastSeenWriteDate.Should().BeNull("the run's completion is recorded, but no source position is invented");
        rig.History.CompletionWrites.Should().ContainSingle().Which.Should().Match<InMemoryOdooSyncHistoryRepository.CompletionRecord>(
            c => c.Outcome == "written" && c.Version == 1, "the observed absence is the only generation it could write");
    }

    [Fact]
    public async Task ASourceFailureAfterProgress_CompletesOnTheOwnedGeneration_AndInventsNoCursor()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        var wrote = false;
        rig.History.BeforeStateWrite = _ => wrote = true;
        rig.Source.BeforeAnswer = (_, _) => wrote ? new OdooFetchRecordsResult(false, [], "source down") : null;

        var outcome = await rig.RunAsync();

        outcome.Models.Single().Status.Should().Be("partial_success");
        var owned = rig.History.StateWrites.Should().ContainSingle("the source failed on the request after it").Subject;
        owned.Result.Should().Be(1);
        rig.History.CompletionWrites.Should().ContainSingle().Which.Should().Match<InMemoryOdooSyncHistoryRepository.CompletionRecord>(
            c => c.Outcome == "written" && c.Version == 2, "the completion advanced exactly the generation the run owned");
        rig.State()!.LastSeenWriteDate.Should().Be(owned.LastSeenWriteDate, "the completion carries the owned cursor; none is invented");
        rig.State()!.Version.Should().Be(2);
    }

    [Fact]
    public async Task NothingNewerThanTheOverlap_IsSuccess_AndLeavesTheWatermarkAlone()
    {
        var rig = new SyncRig();
        rig.History.SeedModelState(OrgId, ConnectorId, Model, null, lastSeenWriteDate: Src(At(600)), version: 2);
        rig.Source.Put(Model, 1, At(1));

        var outcome = await rig.RunAsync();

        outcome.Models.Single().Status.Should().Be("success");
        rig.Ingest.Calls.Should().Be(0);
        rig.History.StateWrites.Should().BeEmpty();
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(600)));
    }

    [Fact]
    public async Task AllAlreadyDispatched_IsSuccess_WithNoPost()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 5; i++) rig.Source.Put(Model, i, At(i));
        await rig.RunAsync();
        var writes = rig.History.StateWrites.Count;

        var second = await rig.RunAsync();

        rig.Ingest.Calls.Should().Be(5, "the replayed overlap is absorbed by the claims");
        second.Models.Single().DuplicatesSkipped.Should().Be(5);
        second.Models.Single().Status.Should().Be("success");
        rig.History.StateWrites.Count.Should().Be(writes, "a watermark that did not move is not rewritten");
    }

    // ══ Terminality and the closed prefix ═══════════════════════════════════════

    [Fact]
    public async Task AnInFlightRecordMidPage_IsNotADuplicate_AndHoldsTheWatermarkBelowIt()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 5; i++) rig.Source.Put(Model, i, At(i));
        rig.History.SeedClaim(rig.KeyFor(3), OrgId, ConnectorId, Model, "claimed", Guid.NewGuid(), DateTimeOffset.UtcNow);

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().BeEquivalentTo(["1", "2", "4", "5"], "later records still dispatch");
        outcome.Models.Single().DuplicatesSkipped.Should().Be(0, "in flight is not a terminal duplicate");
        outcome.TotalInFlight.Should().Be(1);
        outcome.Models.Single().Status.Should().Be("partial_success");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(2)));
        outcome.Warnings.Should().Contain(w => w.Contains("another worker"));
    }

    [Fact]
    public async Task ADispatchNotAcknowledgedMidPage_HoldsTheWatermark_AndRecoversAfterTheLease()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 5; i++) rig.Source.Put(Model, i, At(i));
        rig.Ingest.StatusFor = id => id == "3" ? HttpStatusCode.InternalServerError : HttpStatusCode.Accepted;

        var first = await rig.RunAsync();

        first.Models.Single().Status.Should().Be("partial_success");
        first.Models.Single().FailedRecords.Should().Be(1);
        rig.Ingest.Posts.Where(p => p.Status == HttpStatusCode.Accepted).Select(p => p.RecordId)
            .Should().BeEquivalentTo(["1", "2", "4", "5"]);
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(2)),
            "the terminal prefix stops at the record whose delivery is unproven");

        // ITEM 11, O2b: a 500 is not proof that record 3 was never enqueued, so its claim stands. Inside the
        // lease the next run may not touch it — the watermark therefore stays exactly where it was.
        rig.Ingest.StatusFor = null;
        var second = await rig.RunAsync();

        second.TotalDispatched.Should().Be(0, "record 3 is still owned by the first run");
        second.Models.Should().BeEmpty();
        second.SkippedModels.Should().ContainSingle()
            .Which.Reason.Should().Be(SkipReason.Contention,
                "everything else is already dispatched and the one unproven record is still in flight");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(2)), "an unproven record still holds the prefix");

        // Once the lease has passed, lease recovery reclaims it and the window completes.
        rig.History.Clock = () => DateTimeOffset.UtcNow + OdooClaimLease.Duration + TimeSpan.FromMinutes(1);
        var third = await rig.RunAsync();

        third.Models.Single().Status.Should().Be("success");
        third.Models.Single().EventsDispatched.Should().Be(1, "only the unacknowledged record is sent again");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(5)));
    }

    [Fact]
    public async Task AMappingFailureMidPage_IsNotTerminal_AndLaterRowsStillDispatch()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 5; i++)
        {
            if (i == 3) rig.Source.PutPoisoned(Model, i, At(i));
            else rig.Source.Put(Model, i, At(i));
        }

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().BeEquivalentTo(["1", "2", "4", "5"]);
        outcome.Models.Single().FailedRecords.Should().Be(1);
        outcome.Models.Single().Status.Should().Be("partial_success");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(2)));
    }

    [Fact]
    public async Task TheWatermark_AdvancesOnlyThroughTheClosedTerminalPrefix_AcrossPages()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        rig.Ingest.StatusFor = id => id == "300" ? HttpStatusCode.BadGateway : HttpStatusCode.Accepted;

        await rig.RunAsync();

        var written = rig.History.StateWrites.Where(w => w.Result is not null).Select(w => w.LastSeenWriteDate!).ToList();
        written.Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
        written.Last().Should().Be(Src(At(299)), "never past the second of the first record that did not finish");
        rig.Ingest.Calls.Should().Be(450, "the scan itself continued to the end of the window");
    }

    // ══ Limits ════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ThePageCeiling_PersistsTheSafePrefix_AndIsPartialSuccess_NeverSuccess()
    {
        var rig = new SyncRig { Limits = OdooScanLimits.Default with { PageSize = 10, MaxPagesPerModel = 3 } };
        for (var i = 1; i <= 100; i++) rig.Source.Put(Model, i, At(i * 60));

        var outcome = await rig.RunAsync();

        outcome.Models.Single().Status.Should().Be("partial_success");
        rig.Source.RequestsFor(Model).Count(r => !r.IsProbe).Should().Be(3);
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(19 * 60)));
        outcome.TotalFetched.Should().Be(19);
        outcome.Warnings.Should().Contain(w => w.Contains("page ceiling"));
    }

    [Fact]
    public async Task TheTimeBudget_StopsBetweenPages_ByTheInjectedClock_AndIsPartialSuccess()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        rig.Ingest.DuringSend = (id, _) =>
        {
            if (id == "1") rig.Clock.Advance(TimeSpan.FromMinutes(11));
            return Task.CompletedTask;
        };

        var outcome = await rig.RunAsync();

        outcome.Models.Single().Status.Should().Be("partial_success");
        outcome.Warnings.Should().Contain(w => w.Contains("time budget"));
        rig.Ingest.Calls.Should().Be(199, "the page in hand finishes; the next page is not fetched");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(199)));
    }

    // ══ Source mutation and the cutoff ═══════════════════════════════════════════

    [Fact]
    public async Task ARowChangedBeforeItIsVisited_MovesBeyondTheCutoff_AndArrivesNextRun()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        rig.Source.BeforeAnswer = (request, index) =>
        {
            if (index == 2) rig.Source.Put(Model, 350, At(10_000));
            return null;
        };

        await rig.RunAsync();
        rig.Ingest.PostedIds().Should().NotContain("350");

        rig.Source.BeforeAnswer = null;
        await rig.RunAsync();

        rig.Ingest.PostedIds().Count(id => id == "350").Should().Be(1, "its new version appears at its new write_date");
        rig.Ingest.PostedIds().Should().HaveCount(450).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task ARowChangedAfterItWasRead_DeliversItsNewVersionNextRun()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 5; i++) rig.Source.Put(Model, i, At(i));
        rig.Ingest.DuringSend = (id, _) =>
        {
            if (id == "2" && rig.Source.Get(Model, 2)["write_date"] as string == Src(At(2)))
                rig.Source.Put(Model, 2, At(1000));
            return Task.CompletedTask;
        };

        await rig.RunAsync();
        rig.Ingest.DuringSend = null;
        await rig.RunAsync();

        var versions = rig.Ingest.Posts.Where(p => p.RecordId == "2").Select(p => p.WriteDate).ToList();
        versions.Should().HaveCount(2).And.OnlyHaveUniqueItems("the old version this run read, then the new one");
    }

    [Fact]
    public async Task ARecordThatBecomesVisibleAtTheWatermarkSecond_IsRecoveredByTheOverlap()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 3; i++) rig.Source.Put(Model, i, At(i));
        rig.Ingest.DuringSend = (id, _) =>
        {
            if (id == "1")
            {
                rig.Source.Put(Model, 4, At(3).AddTicks(5_000_000));   // same second as the cutoff second, late
                rig.Source.Put(Model, 5, At(3).AddSeconds(1));         // exactly the exclusive cutoff
            }
            return Task.CompletedTask;
        };

        await rig.RunAsync();
        rig.Ingest.PostedIds().Should().BeEquivalentTo(["1", "2", "3"]);
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(3)));

        rig.Ingest.DuringSend = null;
        var second = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().BeEquivalentTo(["1", "2", "3", "4", "5"]);
        second.Models.Single().Status.Should().Be("success");
    }

    [Fact]
    public async Task TheOdooClock_BeingFarAheadOrBehind_IsIrrelevantToTheCursor()
    {
        var rig = new SyncRig();
        rig.Source.Put(Model, 1, new DateTime(1999, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        rig.Source.Put(Model, 2, new DateTime(2099, 12, 31, 23, 59, 59, DateTimeKind.Utc));

        await rig.RunAsync();
        rig.State()!.LastSeenWriteDate.Should().Be("2099-12-31 23:59:59");
        rig.Source.RequestsFor(Model).First(r => r.IsMain).Term("write_date", "<").Should().Be("2100-01-01 00:00:00");

        var second = await rig.RunAsync();
        rig.Source.Requests.Last(r => r.IsProbe).Term("write_date", ">=").Should().Be("2099-12-31 23:29:59");
        rig.Ingest.Calls.Should().Be(2);
        second.Models.Single().Status.Should().Be("success");
    }

    // ══ Version CAS ═══════════════════════════════════════════════════════════

    [Fact]
    public async Task ACasLoss_StopsTheModel_WithoutOverwritingTheOtherWriter()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        var raced = false;
        rig.History.BeforeStateWrite = _ =>
        {
            if (raced) return;
            raced = true;
            // The in-memory double completes synchronously, so the competing write has landed on return.
            var completed = rig.History.TryInsertModelSyncStateAsync(OrgId, ConnectorId, Model,
                new OdooModelStateWrite(null, "2026-01-01 00:00:00", Guid.NewGuid(), "success"));
        };

        var outcome = await rig.RunAsync();

        rig.Source.RequestsFor(Model).Count(r => !r.IsProbe).Should().Be(1, "the model stops at the lost write");
        rig.Ingest.Calls.Should().Be(199);
        rig.State()!.LastSeenWriteDate.Should().Be("2026-01-01 00:00:00", "the other writer's state is not overwritten");
        rig.State()!.Version.Should().Be(1, "the loser's completion did not reacquire and bump the winner's generation");
        rig.History.CompletionWrites.Should().ContainSingle().Which.Outcome.Should().Be("skipped_ownership_lost");
        outcome.Models.Single().Status.Should().Be("partial_success");
        outcome.Warnings.Should().Contain(w => w.Contains("changed this model's state"));
    }

    [Fact]
    public async Task ACasLoser_RecordsItsHistory_ButNeverMovesTheWinnersGeneration_SoTheWinnerContinues()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        rig.History.SeedModelState(OrgId, ConnectorId, Model, null, lastSeenWriteDate: Src(At(-100)), version: 1);

        // Both replicas hold version 1. Just before this replica (B) writes its first watermark, replica A wins it.
        long? winnerVersion = null;
        rig.History.BeforeStateWrite = _ =>
        {
            rig.History.BeforeStateWrite = null;
            winnerVersion = Completed(rig.History.TryAdvanceModelSyncStateAsync(OrgId, ConnectorId, Model, 1,
                new OdooModelStateWrite(null, Src(At(150)), Guid.NewGuid(), OdooModelSyncOrchestrator.WatermarkProgressStatus)));
        };

        var loser = await rig.RunAsync();

        winnerVersion.Should().Be(2);
        rig.State()!.Version.Should().Be(2, "the loser performed no state mutation after losing");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(150)));
        rig.History.CompletionWrites.Should().ContainSingle().Which.Outcome.Should().Be("skipped_ownership_lost");
        loser.Models.Single().Status.Should().Be("partial_success", "the loser dispatched records before it lost");
        var history = rig.History.SavedModelRuns.Should().ContainSingle().Subject;
        history.Status.Should().Be("partial_success", "the loser's per-model history is still recorded");
        history.StateOwnership.Should().Be(OdooModelStateOwnership.Lost);

        // A continues from the version its own compare-and-set returned — and must still own it.
        (await rig.History.TryAdvanceModelSyncStateAsync(OrgId, ConnectorId, Model, winnerVersion!.Value,
            new OdooModelStateWrite(null, Src(At(300)), Guid.NewGuid(), OdooModelSyncOrchestrator.WatermarkProgressStatus)))
            .Should().Be(3, "the winner's next legitimate compare-and-set succeeds");
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(300)), "the watermark only moved forward");
    }

    [Fact]
    public async Task PureContention_WithNoProgress_SkipsTheModel()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 3; i++) rig.Source.Put(Model, i, At(i));
        for (var i = 1; i <= 3; i++) rig.SeedDispatched(i);
        rig.History.BeforeStateWrite = _ =>
        {
            rig.History.BeforeStateWrite = null;
            // The in-memory double completes synchronously, so the competing write has landed on return.
            var completed = rig.History.TryInsertModelSyncStateAsync(OrgId, ConnectorId, Model,
                new OdooModelStateWrite(null, "2026-01-01 00:00:00", Guid.NewGuid(), "success"));
        };

        var outcome = await rig.RunAsync();

        outcome.Models.Should().BeEmpty();
        outcome.SkippedModels.Should().ContainSingle().Which.Should().Be(new OdooSkippedModelResult(Model, SkipReason.Contention));
        outcome.DecideRunStatus().Should().Be("skipped");
        rig.History.CompletionWrites.Should().BeEmpty("a model with no ownership and no progress writes no state");
        rig.State()!.Version.Should().Be(1);
    }

    [Fact]
    public async Task AResetDuringTheScan_InvalidatesTheWorker_AndThePreResetCursorIsNeverWritten()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        rig.History.BeforeStateWrite = _ =>
        {
            rig.History.BeforeStateWrite = null;
            var completed = rig.History.ClearSyncStateForModelsAsync(OrgId, ConnectorId, [Model]);
        };

        await rig.RunAsync();

        rig.History.StateWrites.Should().OnlyContain(w => w.Result == null);
        rig.State()!.LastSeenWriteDate.Should().BeNull("the reset's tombstone keeps its NULL cursor");
        rig.State()!.Status.Should().Be(OdooModelStateStatus.Reset, "the tombstone itself survives the run's completion");
        rig.State()!.Version.Should().Be(1, "the worker never reacquired the tombstone's generation");
        rig.History.CompletionWrites.Should().ContainSingle().Which.Outcome.Should().Be("skipped_ownership_lost");
    }

    // ══ Cancellation ══════════════════════════════════════════════════════════

    [Fact]
    public async Task Cancellation_Propagates_ReleasesTheUnstartedClaim_AndWritesNoLaterWatermark()
    {
        var rig = new SyncRig();
        for (var i = 1; i <= 450; i++) rig.Source.Put(Model, i, At(i));
        using var cts = new CancellationTokenSource();
        var cancelKey = rig.KeyFor(250);
        rig.History.AfterClaimAttempt = (key, outcome) => { if (key == cancelKey && outcome.IsAcquired) cts.Cancel(); };

        var act = () => rig.RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.State()!.LastSeenWriteDate.Should().Be(Src(At(200)), "the prefix persisted before cancellation remains");
        rig.History.StateWrites.Last().LastSeenWriteDate.Should().Be(Src(At(200)), "nothing is written while unwinding");
        rig.History.GetKeyStatus(cancelKey).Should().Be("failed", "the claim whose dispatch never started is released");
        rig.History.SavedModelRuns.Should().BeEmpty("a cancelled run records no model outcome");
        rig.History.CompletionWrites.Should().BeEmpty();
    }

    // ══ JSON-2 and full-snapshot models ═══════════════════════════════════════

    [Fact]
    public async Task Json2_FailsClosed_WithoutReadingTheSource()
    {
        var rig = new SyncRig();
        rig.Source.ApiMode = OdooApiMode.Json2;
        rig.Source.Put(Model, 1, At(1));

        var outcome = await rig.RunAsync();

        rig.Source.Requests.Should().BeEmpty("no capped read is attempted as a fallback");
        outcome.Models.Single().Status.Should().Be("failed");
        rig.History.SavedModelRuns.Single().Error.Should().Be(OdooPagedExtraction.UnverifiedModeReason);
        rig.History.ClaimAttempts.Should().BeEmpty();
        outcome.DecideRunStatus().Should().Be("failed");
        rig.History.CompletionWrites.Should().BeEmpty();
        rig.State().Should().BeNull("a fail-closed model creates no state row");
    }

    [Fact]
    public async Task AFullSnapshotModel_IsPagedCompletely_AndOwnsNoWatermark()
    {
        const string pricelist = "product.pricelist";
        var rig = new SyncRig { Snapshot = SnapshotWith(pricelist) };
        for (var i = 1; i <= 450; i++) rig.Source.Put(pricelist, i, At(i));
        rig.History.SeedModelState(OrgId, ConnectorId, pricelist, null, lastSeenWriteDate: "2099-01-01 00:00:00");

        var outcome = await rig.RunAsync();

        rig.Ingest.PostedIds().Should().HaveCount(450).And.OnlyHaveUniqueItems();
        var requests = rig.Source.RequestsFor(pricelist).ToList();
        requests[0].IsProbe.Should().BeTrue();
        requests[0].Term("write_date", ">=").Should().BeNull("a full snapshot's window has no lower bound");
        requests[1].IsMain.Should().BeTrue();
        requests[1].Term("write_date", ">=").Should().BeNull(
            "only the scan's own continuation past a completed cohort carries a lower bound");
        rig.History.StateWrites.Should().BeEmpty("a full-snapshot model never writes a source watermark");
        outcome.Models.Single().Status.Should().Be("success");
    }

    // ══ Run status ═══════════════════════════════════════════════════════════

    [Theory]
    [InlineData(new[] { "success", "success" }, 0, "success")]
    [InlineData(new[] { "success", "partial_success" }, 3, "partial_success")]
    [InlineData(new[] { "failed", "failed" }, 0, "failed")]
    [InlineData(new[] { "failed", "failed" }, 2, "partial_success")]
    [InlineData(new[] { "success", "failed" }, 0, "partial_success")]
    public void TheRunStatus_FollowsTheModelStatuses(string[] modelStatuses, int dispatched, string expected)
    {
        var outcome = new MultiModelSyncOutcome(0, dispatched, 0, 0,
            modelStatuses.Select((s, i) => new OdooModelSyncResult($"m{i}", 0, 0, 0, 0, s)).ToList(),
            [new OdooSkippedModelResult("no.adapter", SkipReason.NoAdapter)], [], false);

        outcome.DecideRunStatus().Should().Be(expected);
    }

    [Fact]
    public void TheRunStatus_IsSkipped_OnlyWhenEveryEnabledModelWasContended()
    {
        new MultiModelSyncOutcome(0, 0, 0, 0, [],
                [new OdooSkippedModelResult("a", SkipReason.Contention), new OdooSkippedModelResult("b", SkipReason.NoAdapter)], [], false)
            .DecideRunStatus().Should().Be("skipped");
        new MultiModelSyncOutcome(0, 0, 0, 0, [], [new OdooSkippedModelResult("b", SkipReason.NoAdapter)], [], false)
            .DecideRunStatus().Should().Be("success", "a model with no adapter is not enabled and leaves nothing undone");
    }

    // ══ Health ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task OnlyASuccessfulRun_RecordsASuccessfulSync()
    {
        var partial = await ExecutorRig.CreateAsync();
        for (var i = 1; i <= 3; i++) partial.Source.Put(Model, i, At(i));
        partial.History.SeedClaim(KeyFor(partial.Source, 2), OrgId, ConnectorId, Model, "claimed", Guid.NewGuid(), DateTimeOffset.UtcNow);

        var partialRun = await partial.RunAsync();

        partialRun.Result!.Status.Should().Be("partial_success");
        (await partial.Connectors.FindAsync(ConnectorId, OrgId))!.Health.LastSuccessfulSyncAt.Should().BeNull(
            "a record left in flight is not a clean cycle");

        var clean = await ExecutorRig.CreateAsync();
        for (var i = 1; i <= 3; i++) clean.Source.Put(Model, i, At(i));

        var cleanRun = await clean.RunAsync();

        cleanRun.Result!.Status.Should().Be("success");
        (await clean.Connectors.FindAsync(ConnectorId, OrgId))!.Health.LastSuccessfulSyncAt.Should().NotBeNull();
    }

    // ── Fixtures ──────────────────────────────────────────────────────────────

    /// <summary>The in-memory double completes synchronously; this reads the value of a task that already finished.</summary>
    private static T Completed<T>(Task<T> task)
    {
        task.IsCompletedSuccessfully.Should().BeTrue();
        return task.Result;
    }

    private static OdooDiscoverySnapshot SnapshotWith(params string[] models) => new()
    {
        SnapshotId = Guid.NewGuid(),
        OrganizationId = OrgId,
        ConnectorId = ConnectorId.ToString(),
        Status = "success",
        DiscoveredAt = DateTimeOffset.UtcNow,
        SyncPlan = new OdooSyncPlanResponse
        {
            Domains =
            [
                new OdooDiscoveryDomain
                {
                    Domain = ModelDomain.Products,
                    Models = models.Select(m => new OdooDiscoveryModelResult
                    {
                        Model = m, Available = true, Accessible = true, SyncEnabledRecommended = true,
                    }).ToList(),
                },
            ],
        },
    };

    private static string KeyFor(StatefulOdooSource source, int id, string model = Model)
    {
        OdooAdapterRegistry.TryGet(model, out var adapter).Should().BeTrue();
        var mapped = adapter!.MapRecord(source.Get(model, id), ConnectorId.ToString(), OrgId, null, null)!;
        var input = $"{OrgId}:{ConnectorId}:odoo:{model}:{mapped.RecordId}:{mapped.EventType}:{mapped.WriteDate}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    private sealed class SyncRig
    {
        public StatefulOdooSource Source { get; } = new();
        public InMemoryOdooSyncHistoryRepository History { get; } = new();
        public RecordingIngest Ingest { get; } = new();
        public ManualClock Clock { get; } = new();
        public OdooScanLimits Limits { get; init; } = OdooScanLimits.Default;
        public OdooDiscoverySnapshot? Snapshot { get; init; }

        public Task<MultiModelSyncOutcome> RunAsync(CancellationToken ct = default)
            => new OdooModelSyncOrchestrator(
                    History, new FixedDiscovery(Snapshot), OdooSyncDispatchHarness.Real(Ingest),
                    NullLogger<OdooModelSyncOrchestrator>.Instance, Clock, Limits)
                .RunAsync(Guid.NewGuid(), ConnectorId, OrgId, Source, 7, "fixture-key", "db",
                    null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, ct);

        public OdooModelSyncState? State(string model = Model)
            => History.GetModelSyncStateAsync(OrgId, ConnectorId, model).GetAwaiter().GetResult();

        public string KeyFor(int id, string model = Model) => OdooPagedSyncTests.KeyFor(Source, id, model);

        public void SeedDispatched(int id, string model = Model)
            => History.SeedClaim(KeyFor(id, model), OrgId, ConnectorId, model, "dispatched", null, DateTimeOffset.UtcNow);
    }

    private sealed class ExecutorRig
    {
        public required StatefulOdooSource Source { get; init; }
        public required InMemoryOdooSyncHistoryRepository History { get; init; }
        public required InMemoryConnectorRepository Connectors { get; init; }
        public required IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult> Sync { get; init; }

        public Task<ConnectorOperationalRun<OdooSyncResult>> RunAsync()
            => Sync.RunAsync(
                ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
                new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } });

        public static async Task<ExecutorRig> CreateAsync()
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

            var source = new StatefulOdooSource();
            var history = new InMemoryOdooSyncHistoryRepository();
            var modelSync = new OdooModelSyncOrchestrator(
                history, new FixedDiscovery(null), OdooSyncDispatchHarness.Real(new RecordingIngest()),
                NullLogger<OdooModelSyncOrchestrator>.Instance);

            return new ExecutorRig
            {
                Source = source,
                History = history,
                Connectors = connectors,
                Sync = D5TestWiring.BuildSyncOrchestrator(
                    configuration, cfg, secrets, new FixedClientFactory(source),
                    history, modelSync, new InMemoryEventRepository(), connectors),
            };
        }
    }
}

/// <summary>A clock tests move by hand.</summary>
internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>The ingest boundary: records every POST's source record and version, with per-record answers and a hook.</summary>
internal sealed class RecordingIngest : IHttpClientFactory
{
    private readonly Handler _handler;
    public RecordingIngest() => _handler = new Handler(this);

    public Func<string, HttpStatusCode>? StatusFor { get; set; }
    public Func<string, CancellationToken, Task>? DuringSend { get; set; }
    public List<(string RecordId, string Model, string WriteDate, HttpStatusCode Status)> Posts { get; } = [];
    public int Calls => Posts.Count;

    public IReadOnlyList<string> PostedIds() =>
        Posts.Where(p => (int)p.Status is >= 200 and < 300).Select(p => p.RecordId).ToList();

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

    private sealed class Handler(RecordingIngest owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(body);
            var payload = doc.RootElement.GetProperty("payload");
            var recordId = payload.GetProperty("_source_record_id").GetString()!;
            var model = payload.GetProperty("_source_record_model").GetString()!;
            var writeDate = payload.GetProperty("_payload").TryGetProperty("write_date", out var w) ? w.GetString() ?? "" : "";

            if (owner.DuringSend is { } hook) await hook(recordId, cancellationToken);
            var status = owner.StatusFor?.Invoke(recordId) ?? HttpStatusCode.Accepted;
            lock (owner.Posts) owner.Posts.Add((recordId, model, writeDate, status));
            return new HttpResponseMessage(status);
        }
    }
}

internal sealed class FixedDiscovery(OdooDiscoverySnapshot? snapshot) : IOdooDiscoveryRepository
{
    public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot s, CancellationToken ct = default) => Task.FromResult(Guid.NewGuid());
    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult(snapshot);
}

internal sealed class FixedClientFactory(IOdooApiClient client) : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode) => client;
}
