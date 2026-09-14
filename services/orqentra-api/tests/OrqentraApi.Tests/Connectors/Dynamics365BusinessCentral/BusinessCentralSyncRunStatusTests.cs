using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.Persistence;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S5 — the run-status calculator, tested directly.
///
/// It is tested here rather than only through the executor because status is a PRECEDENCE decision:
/// several conditions can be true at once, and the honest answer is not whichever branch ran last.
/// In particular <c>skipped</c> is reserved for safe concurrency with no authoritative progress — an
/// operator who reads "skipped" must be able to conclude that nothing went wrong.
/// </summary>
public sealed class BusinessCentralSyncRunStatusTests
{
    private static BusinessCentralStreamOutcome Stream(
        BusinessCentralStreamIncompletion incompletion = BusinessCentralStreamIncompletion.None,
        int fetched = 0,
        int dispatched = 0,
        int duplicates = 0,
        int failed = 0,
        bool advanced = false,
        BusinessCentralSyncStream stream = BusinessCentralSyncStream.SalesOrders)
        => new()
        {
            Stream = stream,
            Incompletion = incompletion,
            Counters = new ConnectorRunCounters(fetched, dispatched, duplicates, failed),
            AdvancedCheckpoint = advanced,
        };

    private static ConnectorRunStatus Resolve(params BusinessCentralStreamOutcome[] streams)
        => BusinessCentralSyncRunStatusPolicy.Resolve(globalAbort: false, streams);

    // ── Success ───────────────────────────────────────────────────────────────

    [Fact]
    public void EveryStreamCompleteWithWork_IsSuccess()
        => Resolve(Stream(fetched: 3, dispatched: 3, advanced: true)).Should().Be(ConnectorRunStatus.Success);

    [Fact]
    public void EveryStreamCompleteWithZeroRows_IsSuccess()
        => Resolve(Stream(), Stream(stream: BusinessCentralSyncStream.ItemLedgerEntries))
            .Should().Be(ConnectorRunStatus.Success);

    [Fact]
    public void EveryRowAlreadyDispatched_IsStillSuccess()
        => Resolve(Stream(fetched: 5, duplicates: 5, advanced: true)).Should().Be(ConnectorRunStatus.Success);

    // ── Global abort dominates everything ─────────────────────────────────────

    [Fact]
    public void AGlobalAbort_IsFailed_EvenWhenAStreamCompletedAndDispatched()
        => BusinessCentralSyncRunStatusPolicy.Resolve(
                globalAbort: true, [Stream(fetched: 9, dispatched: 9, advanced: true)])
            .Should().Be(ConnectorRunStatus.Failed);

    // ── Permanent rejection ───────────────────────────────────────────────────

    [Fact]
    public void APermanentlyRejectedRecord_IsNeverACleanSuccess()
        => Resolve(Stream(fetched: 2, dispatched: 1, failed: 1, advanced: true))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    [Fact]
    public void APermanentRejectionDominatesContention()
        => Resolve(
                Stream(fetched: 1, failed: 1),
                Stream(BusinessCentralStreamIncompletion.Contention,
                    stream: BusinessCentralSyncStream.ItemLedgerEntries))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    // ── Stream-scoped source and ingest failures ──────────────────────────────

    [Fact]
    public void ACleanZeroRowStreamAlongsideARefusedStream_IsPartialSuccess()
        => Resolve(
                Stream(),
                Stream(BusinessCentralStreamIncompletion.SourceFailure,
                    stream: BusinessCentralSyncStream.ItemLedgerEntries))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded,
                "one enabled stream genuinely completed, so the run is not a total failure");

    [Fact]
    public void ALoneRefusedStreamWithNoProgress_IsFailed_NeverSkipped()
        => Resolve(Stream(BusinessCentralStreamIncompletion.SourceFailure))
            .Should().Be(ConnectorRunStatus.Failed);

    [Fact]
    public void ASourceFailureAfterDispatchingWork_IsPartialSuccess()
        => Resolve(Stream(BusinessCentralStreamIncompletion.SourceFailure, fetched: 4, dispatched: 3, advanced: true))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    [Fact]
    public void ATransientIngestFailureBeforeAnyProgress_IsFailed()
        => Resolve(Stream(BusinessCentralStreamIncompletion.TransientIngestFailure, fetched: 1))
            .Should().Be(ConnectorRunStatus.Failed);

    [Fact]
    public void ATransientIngestFailureAfterProgress_IsPartialSuccess()
        => Resolve(Stream(BusinessCentralStreamIncompletion.TransientIngestFailure,
                fetched: 3, dispatched: 2, advanced: true))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    // ── Budget ────────────────────────────────────────────────────────────────

    [Fact]
    public void BudgetExhaustionWithNoProgress_IsPartialSuccess_NeverSkipped()
        => Resolve(Stream(BusinessCentralStreamIncompletion.BudgetExhausted))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded,
                "the operator asked for work that is unfinished, which is not the same as nothing to do");

    [Fact]
    public void BudgetExhaustionAfterProgress_IsPartialSuccess()
        => Resolve(Stream(BusinessCentralStreamIncompletion.BudgetExhausted, fetched: 9, dispatched: 9, advanced: true))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    // ── Contention ────────────────────────────────────────────────────────────

    [Fact]
    public void ContentionOnlyWithNoProgress_IsSkipped()
        => Resolve(Stream(BusinessCentralStreamIncompletion.Contention, fetched: 1))
            .Should().Be(ConnectorRunStatus.Skipped);

    [Fact]
    public void ContentionAfterDispatchingAnEvent_IsPartialSuccess()
        => Resolve(Stream(BusinessCentralStreamIncompletion.Contention, fetched: 2, dispatched: 1))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    [Fact]
    public void ContentionAfterAdvancingACheckpoint_IsPartialSuccess()
        => Resolve(Stream(BusinessCentralStreamIncompletion.Contention, fetched: 2, duplicates: 2, advanced: true))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    [Fact]
    public void ACleanStreamAlongsideAContendedStream_IsPartialSuccess()
        => Resolve(
                Stream(fetched: 1, dispatched: 1, advanced: true),
                Stream(BusinessCentralStreamIncompletion.Contention,
                    stream: BusinessCentralSyncStream.ItemLedgerEntries))
            .Should().Be(ConnectorRunStatus.PartiallySucceeded);

    [Fact]
    public void ACheckpointCasLossWithNoOtherProgress_IsSkipped()
        => Resolve(Stream(BusinessCentralStreamIncompletion.Contention, fetched: 3, duplicates: 3))
            .Should().Be(ConnectorRunStatus.Skipped,
                "losing a compare-and-set is safe concurrency, and this run wrote nothing authoritative");

    // ── Counters ──────────────────────────────────────────────────────────────

    [Fact]
    public void TheRunCounters_AreTheSumOfItsStreams()
    {
        var counters = BusinessCentralSyncRunStatusPolicy.Aggregate(
        [
            Stream(fetched: 3, dispatched: 2, duplicates: 1),
            Stream(fetched: 4, dispatched: 1, failed: 3, stream: BusinessCentralSyncStream.ItemLedgerEntries),
        ]);

        counters.Should().Be(new ConnectorRunCounters(7, 3, 1, 3));
    }
}
