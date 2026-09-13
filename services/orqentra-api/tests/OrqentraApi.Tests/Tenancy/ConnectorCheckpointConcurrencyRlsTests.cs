using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Persistence;
using static OrqentraApi.Tests.Tenancy.GenericPersistenceRlsFixture;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// CHECKPOINT COMPARE-AND-SET AND RUN COMPLETION, against real PostgreSQL as the restricted role.
///
/// Both are conditional single statements whose whole value is what they refuse. "Exactly one winner"
/// needs two real connections; "the expected version must still hold" needs a real row version; and the
/// affected-row interpretation needs the real driver, which is the exact shape docs/09 requires proving
/// rather than assuming.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorCheckpointConcurrencyRlsTests
{
    private static readonly DateTimeOffset Noon =
        new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
        => await AssertRestrictedRoleAsync();

    // ── Creation ──────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnUnadvancedStream_HasNoRowAtAll()
    {
        await ResetAsync();

        (await NewSyncState().GetCheckpointAsync(OrgA, ConnectorA1, "sales")).Should().BeNull(
            "absence of a row IS the uninitialized state; no placeholder is ever persisted");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheFirstAdvance_InsertsAtVersionOne()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        (await NewSyncState().TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "sales", expectedVersion: 0, Noon, "tie-1", runId))
            .Should().BeTrue();

        var checkpoint = await NewSyncState().GetCheckpointAsync(OrgA, ConnectorA1, "sales");

        checkpoint.Should().NotBeNull();
        checkpoint!.Version.Should().Be(1);
        checkpoint.WatermarkAt.Should().Be(Noon);
        checkpoint.TieBreakerKey.Should().Be("tie-1");
        checkpoint.LastSyncRunId.Should().Be(runId);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentFirstAdvances_ProduceExactlyOneRowAtVersionOne()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        var results = await Task.WhenAll(
            NewSyncState().TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, "a", runId),
            NewSyncState().TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, "b", runId));

        results.Count(r => r).Should().Be(1, "an expected version of 0 means 'expect no row'");

        var checkpoint = await NewSyncState().GetCheckpointAsync(OrgA, ConnectorA1, "sales");
        checkpoint!.Version.Should().Be(1, "the loser must not have advanced anything");
    }

    // ── Compare-and-set ───────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentAdvancesAtTheSameVersion_ProduceExactlyOneWinner()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await repository.TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, "tie-1", runId);

        var results = await Task.WhenAll(
            NewSyncState().TryAdvanceCheckpointAsync(
                OrgA, ConnectorA1, "sales", 1, Noon.AddMinutes(10), "tie-a", runId),
            NewSyncState().TryAdvanceCheckpointAsync(
                OrgA, ConnectorA1, "sales", 1, Noon.AddMinutes(20), "tie-b", runId));

        results.Count(r => r).Should().Be(1, "the compare-and-set admits exactly one writer per version");

        var checkpoint = await repository.GetCheckpointAsync(OrgA, ConnectorA1, "sales");
        checkpoint!.Version.Should().Be(2, "and the version advances exactly once, never twice");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AStaleExpectedVersion_IsRefused()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await repository.TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, null, runId);
        await repository.TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "sales", 1, Noon.AddHours(1), null, runId);

        // A reader that saw version 1 and only now tries to write has been overtaken.
        (await repository.TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "sales", 1, Noon.AddHours(2), null, runId))
            .Should().BeFalse();

        var checkpoint = await repository.GetCheckpointAsync(OrgA, ConnectorA1, "sales");
        checkpoint!.Version.Should().Be(2);
        checkpoint.WatermarkAt.Should().Be(Noon.AddHours(1), "the stale write applied nothing");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AnExpectedVersionOfZero_NeverMatchesAnExistingRow()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await repository.TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, null, runId);

        (await repository.TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "sales", 0, Noon.AddHours(1), null, runId))
            .Should().BeFalse(
                "stored versions always start at 1, which is what lets one statement mean both " +
                "'create' and 'advance' without ambiguity");
    }

    // ── Monotonicity ──────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AWatermarkCannotMoveBackwards_EvenWithTheCorrectVersion()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await repository.TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, null, runId);

        (await repository.TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "sales", 1, Noon.AddMinutes(-1), null, runId))
            .Should().BeFalse(
                "timestamps are generically comparable, so the database itself refuses to rewind a " +
                "watermark; that guard is safe to express in shared SQL");

        var checkpoint = await repository.GetCheckpointAsync(OrgA, ConnectorA1, "sales");
        checkpoint!.WatermarkAt.Should().Be(Noon);
        checkpoint.Version.Should().Be(1);
    }

    /// <summary>
    /// An EQUAL-timestamp advance is permitted by the database, and that is deliberate: deciding
    /// whether it is legitimate needs the tie-breaker key, whose ordering semantics are source-specific
    /// and therefore belong to the adapter, never to generic SQL.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AnEqualWatermark_IsAllowed_BecauseTieOrderingIsTheCallersDecision()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await repository.TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, "tie-1", runId);

        (await repository.TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 1, Noon, "tie-2", runId))
            .Should().BeTrue();

        var checkpoint = await repository.GetCheckpointAsync(OrgA, ConnectorA1, "sales");
        checkpoint!.TieBreakerKey.Should().Be("tie-2");
        checkpoint.Version.Should().Be(2);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task StreamsAreIndependentWithinOneConnector()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        await repository.TryAdvanceCheckpointAsync(OrgA, ConnectorA1, "sales", 0, Noon, null, runId);
        await repository.TryAdvanceCheckpointAsync(
            OrgA, ConnectorA1, "inventory", 0, Noon.AddDays(-1), null, runId);

        (await repository.GetCheckpointAsync(OrgA, ConnectorA1, "sales"))!.WatermarkAt.Should().Be(Noon);
        (await repository.GetCheckpointAsync(OrgA, ConnectorA1, "inventory"))!
            .WatermarkAt.Should().Be(Noon.AddDays(-1),
                "one stream lagging must not be constrained by another's watermark");
    }

    // ── Run completion ────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ARunCompletesExactlyOnce()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        var counters = new ConnectorRunCounters(10, 9, 1, 0);

        (await repository.CompleteRunAsync(
            OrgA, ConnectorA1, runId, ConnectorRunStatus.Success, counters, null))
            .Should().BeTrue();

        (await repository.CompleteRunAsync(
            OrgA, ConnectorA1, runId, ConnectorRunStatus.Failed, counters, "second attempt"))
            .Should().BeFalse("a terminal run is never reopened, and the repository offers no way to try");

        var page = await repository.GetHistoryPageAsync(OrgA, ConnectorA1, limit: 5);
        var run = page.Items.Single();

        run.Status.Should().Be(ConnectorRunStatus.Success, "the first outcome stands");
        run.ErrorMessage.Should().BeNull("the losing attempt wrote nothing at all");
        run.FinishedAt.Should().NotBeNull();
        run.Counters.Should().Be(counters);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentCompletions_ProduceExactlyOneTerminalTransition()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        var results = await Task.WhenAll(
            NewSyncState().CompleteRunAsync(
                OrgA, ConnectorA1, runId, ConnectorRunStatus.Success, ConnectorRunCounters.Empty, null),
            NewSyncState().CompleteRunAsync(
                OrgA, ConnectorA1, runId, ConnectorRunStatus.Failed, ConnectorRunCounters.Empty, "boom"));

        results.Count(r => r).Should().Be(1);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task CompletingARunIsRefusedForTheWrongConnectorOrTenant()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        (await repository.CompleteRunAsync(
            OrgA, ConnectorA2, runId, ConnectorRunStatus.Success, ConnectorRunCounters.Empty, null))
            .Should().BeFalse("the sibling connector cannot terminate this connector's run");

        (await repository.CompleteRunAsync(
            OrgB, ConnectorB1, runId, ConnectorRunStatus.Success, ConnectorRunCounters.Empty, null))
            .Should().BeFalse("and another tenant cannot see it at all");

        (await repository.CompleteRunAsync(
            OrgA, ConnectorA1, runId, ConnectorRunStatus.Skipped, ConnectorRunCounters.Empty, null))
            .Should().BeTrue("while the real owner still can");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task CompletingToRunning_IsRefusedBeforeAnySqlRuns()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        var act = async () => await NewSyncState().CompleteRunAsync(
            OrgA, ConnectorA1, runId, ConnectorRunStatus.Running, ConnectorRunCounters.Empty, null);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>(
            "'running' is the state a completion leaves; offering it would make the compare-and-set a " +
            "no-op that reported success");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task EveryTerminalStatusIncludingSkipped_RoundTrips()
    {
        await ResetAsync();
        var repository = NewSyncState();

        foreach (var status in new[]
                 {
                     ConnectorRunStatus.Success, ConnectorRunStatus.PartiallySucceeded,
                     ConnectorRunStatus.Failed, ConnectorRunStatus.Skipped,
                 })
        {
            var runId = await repository.BeginRunAsync(
                OrgA, ConnectorA1, ConnectorSyncTrigger.Scheduled, SeededRevision);

            (await repository.CompleteRunAsync(
                OrgA, ConnectorA1, runId, status, ConnectorRunCounters.Empty, null)).Should().BeTrue();

            var page = await repository.GetHistoryPageAsync(OrgA, ConnectorA1, limit: 1);
            page.Items.Single().Status.Should().Be(status,
                "'skipped' is a legitimate generic outcome and the generic table must be able to hold it");
        }
    }

    // ── History paging ────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task HistoryPagesNewestFirst_AndTheKeysetResumesWithoutGapsOrRepeats()
    {
        await ResetAsync();
        var repository = NewSyncState();

        var created = new List<Guid>();
        for (var i = 0; i < 5; i++)
            created.Add(await BeginRunAsync(OrgA, ConnectorA1));

        var first = await repository.GetHistoryPageAsync(OrgA, ConnectorA1, limit: 2);
        first.Items.Should().HaveCount(2);
        first.HasMore.Should().BeTrue();
        first.NextStartedAt.Should().NotBeNull();
        first.NextSyncRunId.Should().Be(first.Items[^1].SyncRunId,
            "the continuation comes from the last item actually RETURNED, never the probe row");

        var second = await repository.GetHistoryPageAsync(
            OrgA, ConnectorA1, limit: 2, first.NextStartedAt, first.NextSyncRunId);
        var third = await repository.GetHistoryPageAsync(
            OrgA, ConnectorA1, limit: 2, second.NextStartedAt, second.NextSyncRunId);

        third.HasMore.Should().BeFalse();
        third.NextStartedAt.Should().BeNull("there is nothing further to encode");

        var paged = first.Items.Concat(second.Items).Concat(third.Items).Select(r => r.SyncRunId).ToList();
        paged.Should().HaveCount(5).And.OnlyHaveUniqueItems();
        paged.Should().BeEquivalentTo(created, "every run appears exactly once across the pages");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task APartialKeysetContinuation_IsRefused()
    {
        await ResetAsync();

        var act = async () => await NewSyncState().GetHistoryPageAsync(
            OrgA, ConnectorA1, limit: 2, afterStartedAt: DateTimeOffset.UtcNow, afterSyncRunId: null);

        await act.Should().ThrowAsync<ArgumentException>(
            "started_at alone is not unique, so resuming on half a key would skip or repeat runs");
    }
}
