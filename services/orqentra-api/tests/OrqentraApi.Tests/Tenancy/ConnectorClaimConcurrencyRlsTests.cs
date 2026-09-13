using FluentAssertions;
using Npgsql;
using OrqentraApi.Connectors.Framework.Persistence;
using static OrqentraApi.Tests.Tenancy.GenericPersistenceRlsFixture;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// THE DISPATCH CLAIM LEDGER, AGAINST REAL POSTGRESQL, AS THE RESTRICTED ROLE.
///
/// None of this is provable in memory. The acquisition is one INSERT ... ON CONFLICT DO UPDATE whose
/// conditional assignments decide, inside the database, whether a row was reclaimed; the lease compares
/// against the database clock; and "exactly one winner" is a property of two real connections racing.
/// A fake would model whatever the author believed and agree with itself.
///
/// EVERY ASSERTION IS ON THE CLOSED ENUM. Nothing here reads a status string, a row count or a boolean
/// to decide what happened — that translation exists once, inside the repository, and these tests exist
/// to prove it.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorClaimConcurrencyRlsTests
{
    private static readonly TimeSpan LongLease = TimeSpan.FromMinutes(30);

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
        => await AssertRestrictedRoleAsync();

    // ── A: first claim on an absent key ───────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TwoWorkersClaimingAnAbsentKey_ProduceExactlyOneOwner()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("race-absent");

        var tokenOne = Guid.NewGuid();
        var tokenTwo = Guid.NewGuid();

        // Separate repository instances, so this is genuinely two connections.
        var first = NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, tokenOne, LongLease);
        var second = NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, tokenTwo, LongLease);

        var results = await Task.WhenAll(first, second);

        results.Count(r => r.Status == ConnectorClaimAcquisitionStatus.Acquired).Should().Be(1,
            "exactly one worker may own a record's dispatch");
        results.Count(r => r.Status == ConnectorClaimAcquisitionStatus.InFlight).Should().Be(1,
            "the loser must learn the record is live elsewhere, NOT that it is finished with");

        var winner = results.Single(r => r.IsAcquired);
        winner.ClaimToken.Should().NotBeNull();
        new[] { tokenOne, tokenTwo }.Should().Contain(winner.ClaimToken!.Value);
    }

    // ── E and D: terminal rows are never acquired ─────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ADispatchedClaim_IsAlreadyDispatched_AndNeverAcquired()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("dispatched");

        var owned = await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        owned.IsAcquired.Should().BeTrue();
        (await repository.MarkDispatchedAsync(OrgA, ConnectorA1, key, owned.ClaimToken!.Value))
            .Should().BeTrue();

        var again = await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);

        again.Status.Should().Be(ConnectorClaimAcquisitionStatus.AlreadyDispatched);
        again.ClaimToken.Should().BeNull("a caller that does not own the claim gets no token");
        again.IsTerminal.Should().BeTrue("a checkpoint may progress past a dispatched record");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task APermanentlyFailedClaim_IsTerminalForever_AndNeverAcquired()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("permanent");

        var owned = await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        (await repository.MarkFailedAsync(
            OrgA, ConnectorA1, key, owned.ClaimToken!.Value, ConnectorClaimFailureClass.Permanent))
            .Should().BeTrue();

        // Even with a lease of effectively zero staleness tolerance, a permanent failure is not stale —
        // it is finished. Reclaimability is about ownership, never about age.
        foreach (var lease in new[] { TimeSpan.FromTicks(1), LongLease })
        {
            var again = await repository.AcquireClaimAsync(
                OrgA, ConnectorA1, runId, key, Guid.NewGuid(), lease);

            again.Status.Should().Be(ConnectorClaimAcquisitionStatus.PermanentlyFailed,
                "a record the source fundamentally rejected does not become acceptable because time " +
                "passed; a new source version means a NEW idempotency key");
            again.ClaimToken.Should().BeNull();
        }
    }

    // ── C: a transient failure is reclaimable, exactly once ───────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ATransientlyFailedClaim_IsReclaimedByExactlyOneOfTwoRacers()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("transient-race");

        var owned = await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        await repository.MarkFailedAsync(
            OrgA, ConnectorA1, key, owned.ClaimToken!.Value, ConnectorClaimFailureClass.Transient);

        var results = await Task.WhenAll(
            NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease),
            NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease));

        results.Count(r => r.IsAcquired).Should().Be(1);
        results.Count(r => r.Status == ConnectorClaimAcquisitionStatus.InFlight).Should().Be(1,
            "the racer that lost a transient reclaim is looking at a live claim, not a terminal one");
    }

    // ── B and F: leases, and the fresh-claim case ─────────────────────────────

    /// <summary>
    /// THE CASE A BOOLEAN RESULT COULD NOT EXPRESS. A live claim held by somebody else must report
    /// InFlight to every other worker. If it reported AlreadyDispatched a stream would advance past a
    /// record still being dispatched, and a later failure would skip it silently and forever.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AFreshClaimHeldByAnother_ReportsInFlightToEveryOutsider()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("fresh-in-flight");

        var holder = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        holder.IsAcquired.Should().BeTrue();

        var outsiders = await Task.WhenAll(
            NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease),
            NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease));

        outsiders.Should().AllSatisfy(r =>
        {
            r.Status.Should().Be(ConnectorClaimAcquisitionStatus.InFlight);
            r.IsTerminal.Should().BeFalse("the stream must stop before this record, not move past it");
            r.ClaimToken.Should().BeNull();
        });
    }

    /// <summary>
    /// A GENUINELY OLD CLAIM, raced under a REALISTIC lease.
    ///
    /// The claim is back-dated rather than waited out, and the lease is thirty seconds rather than one
    /// tick, because those two details are what make "exactly one winner" meaningful here. Under
    /// READ COMMITTED the second writer blocks on the first and then RE-EVALUATES the reclaim predicate
    /// against the row the first one just wrote — so once the winner has stamped claimed_at = now(), the
    /// loser correctly sees a fresh claim and reports InFlight.
    ///
    /// The corollary is a real property of the design, not a defect: a lease shorter than the interval
    /// between two competing attempts cannot serialize them, because by the time the loser re-evaluates,
    /// the winner's brand-new claim is already older than the lease. Real leases are seconds to minutes
    /// and competing attempts are microseconds apart, so the condition holds with enormous margin — but
    /// it is why S5 must derive the lease from the maximum legitimate per-record ownership duration and
    /// never pick a token value.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AStaleClaim_IsReclaimedByExactlyOneOfTwoRacers()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("stale-race");

        var original = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        original.IsAcquired.Should().BeTrue();

        await BackdateClaimAsync(key, TimeSpan.FromHours(1));

        var lease = TimeSpan.FromSeconds(30);

        var results = await Task.WhenAll(
            NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), lease),
            NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), lease));

        results.Count(r => r.IsAcquired).Should().Be(1, "a stale claim has exactly one new owner");
        results.Count(r => r.Status == ConnectorClaimAcquisitionStatus.InFlight).Should().Be(1,
            "the loser must see the winner's fresh claim, not a terminal state");

        var row = await ReadClaimAsync(key);
        row.ClaimToken.Should().Be(results.Single(r => r.IsAcquired).ClaimToken!.Value);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AnAgedClaimIsReclaimable_ButOnlyUntilSomebodyReclaimsIt()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("stale-then-fresh");

        await NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        await BackdateClaimAsync(key, TimeSpan.FromHours(1));

        var lease = TimeSpan.FromSeconds(30);

        var takeover = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), lease);
        takeover.IsAcquired.Should().BeTrue("an hour-old claim is stale under a thirty-second lease");

        var late = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), lease);
        late.Status.Should().Be(ConnectorClaimAcquisitionStatus.InFlight,
            "reclaiming restarts the lease, so the window really does close behind the new owner");
    }

    /// <summary>
    /// G — the lease is genuinely the CALLER's input. The same row, at the same moment, is reclaimable
    /// under a short interval and untouchable under a long one.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheLeaseBoundary_IsDecidedByTheCallerSuppliedInterval()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("lease-boundary");

        await NewSyncState().AcquireClaimAsync(OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);

        var underLongLease = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), TimeSpan.FromHours(1));
        underLongLease.Status.Should().Be(ConnectorClaimAcquisitionStatus.InFlight,
            "a claim seconds old is not stale under a one-hour lease");

        var underShortLease = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), TimeSpan.FromTicks(1));
        underShortLease.IsAcquired.Should().BeTrue(
            "the very same row is reclaimable under a lease short enough to have expired");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ANonPositiveLease_IsRefusedBeforeAnySqlRuns()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);

        foreach (var bad in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1) })
        {
            var act = async () => await NewSyncState().AcquireClaimAsync(
                OrgA, ConnectorA1, runId, Key("bad-lease"), Guid.NewGuid(), bad);

            await act.Should().ThrowAsync<ArgumentOutOfRangeException>(
                "a zero lease makes every live claim instantly reclaimable, so two workers could " +
                "dispatch the same record at the same moment");
        }
    }

    // ── H: ownership after a lease loss ───────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AfterLosingItsLease_TheOldOwnerCannotMarkAnything_AndTheNewOwnerCan()
    {
        await ResetAsync();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("lease-loss");

        var original = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        var originalToken = original.ClaimToken!.Value;

        var takeover = await NewSyncState().AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), TimeSpan.FromTicks(1));
        takeover.IsAcquired.Should().BeTrue();
        takeover.ClaimToken!.Value.Should().NotBe(originalToken, "reacquisition mints a new token");

        var repository = NewSyncState();

        (await repository.MarkDispatchedAsync(OrgA, ConnectorA1, key, originalToken))
            .Should().BeFalse(
                "a worker whose lease expired must not be able to report a result another worker now owns");
        (await repository.MarkFailedAsync(
            OrgA, ConnectorA1, key, originalToken, ConnectorClaimFailureClass.Permanent))
            .Should().BeFalse("and it must not be able to terminate the record either");

        (await repository.MarkDispatchedAsync(OrgA, ConnectorA1, key, takeover.ClaimToken!.Value))
            .Should().BeTrue("the current owner completes normally");
    }

    // ── I: the token-reuse regression that ordering protects against ──────────

    /// <summary>
    /// TERMINAL STATE IS CHECKED BEFORE TOKEN EQUALITY, AND THIS IS WHY.
    ///
    /// A row this worker previously owned still carries this worker's token after it became terminal.
    /// If classification asked "is the stored token mine?" first, a caller that reused a token — a retry
    /// loop, a replayed message, a bug — would be told it had acquired a record that is finished with,
    /// and would dispatch it twice or re-dispatch something the source permanently rejected.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ReusingTheOldTokenAgainstADispatchedRow_StillReportsAlreadyDispatched()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("token-reuse-dispatched");
        var token = Guid.NewGuid();

        var owned = await repository.AcquireClaimAsync(OrgA, ConnectorA1, runId, key, token, LongLease);
        owned.IsAcquired.Should().BeTrue("the precondition is that THIS caller owned the claim first");
        owned.ClaimToken!.Value.Should().Be(token);
        (await repository.MarkDispatchedAsync(OrgA, ConnectorA1, key, token))
            .Should().BeTrue("and that it really reached the dispatched state");

        // The SAME token and the SAME run — everything a token-first classifier would call "mine".
        var again = await repository.AcquireClaimAsync(OrgA, ConnectorA1, runId, key, token, LongLease);

        again.Status.Should().Be(ConnectorClaimAcquisitionStatus.AlreadyDispatched,
            "terminality is a property of the row, never of who is asking");
        again.ClaimToken.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ReusingTheOldTokenAgainstAPermanentlyFailedRow_StillReportsPermanentlyFailed()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("token-reuse-permanent");
        var token = Guid.NewGuid();

        var owned = await repository.AcquireClaimAsync(OrgA, ConnectorA1, runId, key, token, LongLease);
        owned.IsAcquired.Should().BeTrue("the precondition is that THIS caller owned the claim first");
        (await repository.MarkFailedAsync(
            OrgA, ConnectorA1, key, token, ConnectorClaimFailureClass.Permanent))
            .Should().BeTrue("and that it really reached the permanent-failure state");

        var again = await repository.AcquireClaimAsync(OrgA, ConnectorA1, runId, key, token, LongLease);

        again.Status.Should().Be(ConnectorClaimAcquisitionStatus.PermanentlyFailed,
            "re-dispatching a permanently rejected record is the worst outcome this ordering prevents");
        again.ClaimToken.Should().BeNull();
    }

    // ── J: reacquisition provenance ───────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AReclaimRecordsTheNewOwningRun_AndClearsTheOldFailure()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var firstRun = await BeginRunAsync(OrgA, ConnectorA1);
        var secondRun = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("reclaim-provenance");

        var owned = await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, firstRun, key, Guid.NewGuid(), LongLease);
        await repository.MarkFailedAsync(
            OrgA, ConnectorA1, key, owned.ClaimToken!.Value, ConnectorClaimFailureClass.Transient);

        var reclaimed = await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, secondRun, key, Guid.NewGuid(), LongLease);
        reclaimed.IsAcquired.Should().BeTrue();

        var row = await ReadClaimAsync(key);

        row.SyncRunId.Should().Be(secondRun,
            "a terminal row must name the run that produced its outcome, so the current owner is recorded " +
            "on every reacquisition");
        row.Status.Should().Be("claimed");
        row.FailureClass.Should().BeNull("the previous failure is cleared, not carried forward");
        row.FailedAt.Should().BeNull();
        row.DispatchedAt.Should().BeNull();
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ATerminalRow_IsNotRewrittenByALostAcquisition()
    {
        await ResetAsync();
        var repository = NewSyncState();
        var runId = await BeginRunAsync(OrgA, ConnectorA1);
        var otherRun = await BeginRunAsync(OrgA, ConnectorA1);
        var key = Key("terminal-untouched");

        var owned = await repository.AcquireClaimAsync(
            OrgA, ConnectorA1, runId, key, Guid.NewGuid(), LongLease);
        await repository.MarkDispatchedAsync(OrgA, ConnectorA1, key, owned.ClaimToken!.Value);

        var before = await ReadClaimAsync(key);

        // The acquisition statement's conflict action always fires; on a non-reclaimable row every
        // column is reassigned its own value, so the row must be semantically unchanged.
        await repository.AcquireClaimAsync(OrgA, ConnectorA1, otherRun, key, Guid.NewGuid(), LongLease);

        var after = await ReadClaimAsync(key);
        after.Should().BeEquivalentTo(before,
            "a losing acquisition must not alter a terminal row in any observable way");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Ages a claim against the DATABASE clock, so staleness can be expressed without waiting for it.
    /// Runs as ADMIN because the runtime role must never be able to rewrite ownership timestamps.
    /// </summary>
    private static async Task BackdateClaimAsync(string key, TimeSpan age)
    {
        await using var conn = await OpenAdminAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE connector_dispatch_claims
               SET claimed_at = now() - @age
             WHERE organization_id = @org AND connector_id = @connector AND idempotency_key = @key";
        cmd.Parameters.AddWithValue("age", age);
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);
        cmd.Parameters.AddWithValue("key", key);

        (await cmd.ExecuteNonQueryAsync()).Should().Be(1, "the claim to age must exist");
    }

    private sealed record ClaimRow(
        string Status, string? FailureClass, Guid ClaimToken, Guid SyncRunId,
        DateTimeOffset ClaimedAt, DateTimeOffset? DispatchedAt, DateTimeOffset? FailedAt);

    private static async Task<ClaimRow> ReadClaimAsync(string key)
    {
        await using var conn = await OpenApiAsync(OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT status, failure_class, claim_token, sync_run_id, claimed_at, dispatched_at, failed_at
              FROM connector_dispatch_claims
             WHERE organization_id = @org AND connector_id = @connector AND idempotency_key = @key";
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("connector", ConnectorA1);
        cmd.Parameters.AddWithValue("key", key);

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the claim row must exist");

        return new ClaimRow(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetGuid(2),
            reader.GetGuid(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6));
    }
}
