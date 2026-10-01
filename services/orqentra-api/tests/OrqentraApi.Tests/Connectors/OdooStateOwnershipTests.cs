using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O1a — WHO MAY FINISH A RECORD, AND WHAT A RUN LEAVES BEHIND WHEN IT ENDS BADLY.
///
/// These tests drive the real Odoo sync orchestrator, sync executor and backfill executor against the
/// in-memory double, which mirrors the ownership CONTRACT (fresh token per attempt, fenced marks, lease on
/// an injectable clock). They prove the callers use that contract correctly. The statements themselves —
/// row locks, atomicity, RLS — are proven only against real PostgreSQL, in OdooStateOwnershipRlsTests.
/// </summary>
public sealed class OdooStateOwnershipTests
{
    private const string OrgId = "01a00000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("01a00000-0000-4000-8000-0000000000c1");

    // ── Orchestrator: a normal claim lifecycle ────────────────────────────────

    [Fact]
    public void TheLease_ExceedsTheLongestLegitimateRecordOwnership_WithMargin()
    {
        OdooClaimLease.Duration.Should().Be(TimeSpan.FromMinutes(15));
        OdooClaimLease.Duration.Should().BeGreaterThanOrEqualTo(3 * OdooClaimLease.MaxExpectedRecordOwnership,
            "a healthy worker that is merely slow must never lose its claim to a reclaimer");
    }

    [Fact]
    public void TheIngestDispatchBound_IsAnExplicitDeadline_NotAnInheritedDefault()
    {
        // BEFORE Item 11, O2b this WAS HttpClient's default: the dispatch resolved the name "ingest", which
        // matched no registration, so the lease arithmetic above rested on 100 seconds nobody had chosen. The
        // bound is now the deadline every dispatch links, stated in one place and tighter than what it replaced.
        OdooClaimLease.AssumedIngestTimeout.Should().BeLessThan(new HttpClient().Timeout);
    }

    /// <summary>
    /// ITEM 11, O3c — THE LEASE MUST TRACK THE DEADLINE THAT ACTUALLY GOVERNS A CLAIM-OWNING DISPATCH.
    ///
    /// THIS ASSERTS A SYMBOL RELATIONSHIP, NOT A NUMBER, AND THE DIFFERENCE IS THE WHOLE POINT.
    /// At O3c, <c>OdooHttpDeadlines.Default.Ingest</c> and
    /// <see cref="ConnectorRawEventDispatcher.DispatchDeadline"/> were BOTH 15 seconds, so an assertion
    /// written as <c>Be(TimeSpan.FromSeconds(15))</c> — or one still pointing at the Odoo deadline — would
    /// have passed either way and proved nothing. After O3b and O3c the only dispatch that can hold an Odoo
    /// claim open is the GENERIC one, so the lease arithmetic is anchored to the generic deadline.
    ///
    /// O4 then removed the Odoo <c>Ingest</c> member outright, so the lease's authority today is
    /// <see cref="ConnectorRawEventDispatcher.DispatchDeadline"/> and nothing else. The relationship is still
    /// asserted as a SYMBOL, because that is what keeps a future second deadline from drifting the arithmetic.
    /// </summary>
    [Fact]
    public void TheLeaseArithmetic_TracksTheGenericDispatcherDeadline_NotOdoosOwn()
    {
        OdooClaimLease.AssumedIngestTimeout.Should().Be(ConnectorRawEventDispatcher.DispatchDeadline,
            "modern Odoo Sync and Backfill both dispatch through the generic boundary, so that deadline is "
            + "the one a claim's lifetime depends on");

        // The arithmetic is numerically unchanged by the repoint, and stays inside the lease with margin.
        OdooClaimLease.MaxExpectedRecordOwnership.Should().Be(TimeSpan.FromSeconds(120));
        OdooClaimLease.Duration.Should().Be(TimeSpan.FromSeconds(900));
    }

    [Fact]
    public async Task ASuccessfulDispatch_MarksWithTheAcquiredToken_AndClearsIt()
    {
        var rig = OrchestratorRig.Create(HttpStatusCode.Accepted);

        await rig.RunAsync();

        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;
        attempt.Outcome.Should().Be(OdooClaimAcquisitionStatus.Acquired);
        rig.History.Marks.Should().ContainSingle().Which.Should().Be(
            (attempt.Key, attempt.CandidateToken, "dispatched", true));
        rig.History.GetKeyStatus(attempt.Key).Should().Be("dispatched");
        rig.History.GetClaimToken(attempt.Key).Should().BeNull("the terminal transition clears the token");
    }

    [Fact]
    public async Task ADispatchIngestNeverAcknowledged_WritesNothing_AndKeepsTheClaim()
    {
        // ITEM 11, O2b. This used to assert a fenced mark to 'failed'. It no longer happens: only HTTP 202
        // acknowledges an enqueue, and every other status — 500 included — leaves delivery unproven, so the
        // claim row is not written at all and the lease decides when the record is tried again.
        var rig = OrchestratorRig.Create(HttpStatusCode.InternalServerError);

        var outcome = await rig.RunAsync();

        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;
        rig.History.Marks.Should().BeEmpty("an unacknowledged dispatch is not evidence of anything");
        rig.History.GetKeyStatus(attempt.Key).Should().Be("claimed");
        rig.History.GetClaimToken(attempt.Key).Should().Be(attempt.CandidateToken,
            "the row still belongs to this worker until its lease expires");
        outcome.TotalFailed.Should().Be(1, "it is still COUNTED as failed: it is not confirmed delivered");
    }

    [Fact]
    public async Task AStaleOwnerWhoseDispatchWasNotAcknowledged_AttemptsNoMarkAtAll()
    {
        // The fence has nothing to refuse here, because nothing is attempted: an unacknowledged dispatch
        // writes no mark, so a reclaimer's ownership is never even contested.
        var rig = OrchestratorRig.Create(HttpStatusCode.InternalServerError);
        Guid reclaimerToken = Guid.Empty;

        rig.Ingest.DuringSend = async _ =>
        {
            rig.History.Clock = () => DateTimeOffset.UtcNow + OdooClaimLease.Duration + TimeSpan.FromMinutes(1);
            var b = await rig.History.AcquireSyncedRecordClaimAsync(
                OrgId, ConnectorId, "sale.order", "1", rig.Key, Guid.NewGuid(), OdooClaimLease.Duration);
            b.IsAcquired.Should().BeTrue();
            reclaimerToken = b.ClaimToken!.Value;
        };

        await rig.RunAsync();

        rig.History.Marks.Should().BeEmpty();
        rig.History.GetKeyStatus(rig.Key).Should().Be("claimed");
        rig.History.GetClaimToken(rig.Key).Should().Be(reclaimerToken, "the reclaimer owns it undisturbed");
    }

    [Fact]
    public async Task EveryAcquisition_MintsAFreshToken()
    {
        // The first run is not acknowledged, so the record keeps its claim; only once the LEASE has passed may
        // a second run reclaim it — and that reclaim must carry a new ownership generation.
        var rig = OrchestratorRig.Create(HttpStatusCode.InternalServerError);
        await rig.RunAsync();

        rig.Ingest.Status = HttpStatusCode.Accepted;
        rig.History.Clock = () => DateTimeOffset.UtcNow + OdooClaimLease.Duration + TimeSpan.FromMinutes(1);
        await rig.RunAsync();

        var tokens = rig.History.ClaimAttempts.Select(a => a.CandidateToken).ToList();
        tokens.Should().HaveCount(2).And.OnlyHaveUniqueItems(
            "a lease-recovered record's reacquisition must carry a new ownership generation");
        rig.History.ClaimAttempts.Should().OnlyContain(a => a.Outcome == OdooClaimAcquisitionStatus.Acquired);
    }

    [Fact]
    public async Task ADispatchedRecord_IsAlreadyDispatched_AndNeverSentAgain()
    {
        var rig = OrchestratorRig.Create(HttpStatusCode.Accepted);
        rig.History.SeedClaim(rig.Key, OrgId, ConnectorId, "sale.order", "dispatched", null, DateTimeOffset.UtcNow);

        var outcome = await rig.RunAsync();

        rig.History.ClaimAttempts.Should().ContainSingle()
            .Which.Outcome.Should().Be(OdooClaimAcquisitionStatus.AlreadyDispatched);
        rig.Ingest.Calls.Should().Be(0);
        rig.History.Marks.Should().BeEmpty();
        outcome.TotalSkipped.Should().Be(1);
    }

    // ── Orchestrator: legacy NULL-token claims ────────────────────────────────

    [Fact]
    public async Task ALegacyNullTokenClaim_InsideItsLease_IsInFlight_AndNeverMarked()
    {
        var rig = OrchestratorRig.Create(HttpStatusCode.Accepted);
        rig.History.SeedClaim(rig.Key, OrgId, ConnectorId, "sale.order", "claimed", token: null, DateTimeOffset.UtcNow);

        await rig.RunAsync();

        rig.History.ClaimAttempts.Should().ContainSingle()
            .Which.Outcome.Should().Be(OdooClaimAcquisitionStatus.InFlight);
        rig.Ingest.Calls.Should().Be(0);
        rig.History.Marks.Should().BeEmpty();
        rig.History.GetKeyStatus(rig.Key).Should().Be("claimed");
        rig.History.GetClaimToken(rig.Key).Should().BeNull("nobody may adopt a legacy claim inside its lease");
    }

    [Fact]
    public async Task ALegacyNullTokenClaim_PastItsLease_IsReclaimedWithAFreshToken()
    {
        var rig = OrchestratorRig.Create(HttpStatusCode.Accepted);
        rig.History.SeedClaim(rig.Key, OrgId, ConnectorId, "sale.order", "claimed", token: null,
            DateTimeOffset.UtcNow - OdooClaimLease.Duration - TimeSpan.FromMinutes(1));

        await rig.RunAsync();

        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;
        attempt.Outcome.Should().Be(OdooClaimAcquisitionStatus.Acquired);
        rig.Ingest.Calls.Should().Be(1);
        rig.History.GetKeyStatus(rig.Key).Should().Be("dispatched");
    }

    // ── Orchestrator: stale owners ────────────────────────────────────────────

    /// <summary>
    /// Only an ACKNOWLEDGED dispatch attempts a mark at all now (Item 11, O2b), so the fence is exercised
    /// through 202; see <see cref="AStaleOwnerWhoseDispatchWasNotAcknowledged_AttemptsNoMarkAtAll"/> for the
    /// other half.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Accepted, "dispatched")]
    public async Task AStaleOwner_CannotCommitAfterAReclaim(HttpStatusCode ingestAnswer, string attemptedTransition)
    {
        var rig = OrchestratorRig.Create(ingestAnswer);
        Guid reclaimerToken = Guid.Empty;

        // While worker A's dispatch is in the air, it stalls past the lease and worker B reclaims.
        rig.Ingest.DuringSend = async _ =>
        {
            rig.History.Clock = () => DateTimeOffset.UtcNow + OdooClaimLease.Duration + TimeSpan.FromMinutes(1);
            var b = await rig.History.AcquireSyncedRecordClaimAsync(
                OrgId, ConnectorId, "sale.order", "1", rig.Key, Guid.NewGuid(), OdooClaimLease.Duration);
            b.IsAcquired.Should().BeTrue("the claim is past its lease, so a second worker may take it");
            reclaimerToken = b.ClaimToken!.Value;
        };

        await rig.RunAsync();

        var workerA = rig.History.ClaimAttempts[0].CandidateToken;
        rig.History.Marks.Should().ContainSingle().Which.Should().Be(
            (rig.Key, workerA, attemptedTransition, false));
        rig.History.GetKeyStatus(rig.Key).Should().Be("claimed", "the stale owner changed nothing");
        rig.History.GetClaimToken(rig.Key).Should().Be(reclaimerToken, "the reclaimer still owns it");

        (await rig.History.MarkDispatchedAsync(OrgId, ConnectorId, rig.Key, reclaimerToken))
            .Should().BeTrue("the live owner can still finish its own claim");
    }

    // ── Orchestrator: cancellation ────────────────────────────────────────────

    [Fact]
    public async Task CancellationBeforeDispatch_ReleasesOnlyTheOwnedClaim_AndPropagates()
    {
        var rig = OrchestratorRig.Create(HttpStatusCode.Accepted);
        using var cts = new CancellationTokenSource();
        rig.History.AfterClaimAttempt = (_, outcome) => { if (outcome.IsAcquired) cts.Cancel(); };

        var act = () => rig.RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Ingest.Calls.Should().Be(0, "the dispatch never started");
        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;
        rig.History.Marks.Should().ContainSingle().Which.Should().Be(
            (attempt.Key, attempt.CandidateToken, "failed", true),
            "an unstarted claim is released with its own token, so the next run can retry it at once");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationDuringDispatch_LeavesTheClaimForLeaseRecovery_AndPropagates(bool storeHonorsCancellation)
    {
        var rig = OrchestratorRig.Create(HttpStatusCode.Accepted);
        // With false, nothing downstream refuses the cancelled token, so only the orchestrator's own
        // cancellation handling can keep the claim from being marked failed.
        rig.History.MarksHonorCancellation = storeHonorsCancellation;
        using var cts = new CancellationTokenSource();
        rig.Ingest.DuringSend = async token =>
        {
            cts.Cancel();
            await Task.Delay(Timeout.Infinite, token);
        };

        var act = () => rig.RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;
        rig.History.Marks.Should().BeEmpty("delivery is ambiguous, so the claim must not be marked failed");
        rig.History.GetKeyStatus(attempt.Key).Should().Be("claimed");
        rig.History.GetClaimToken(attempt.Key).Should().Be(attempt.CandidateToken,
            "the lease, not a guess, decides when it may be retried");
    }

    [Fact]
    public async Task AClientThatSwallowsCancellation_DoesNotTurnItIntoASourceFailure()
    {
        using var cts = new CancellationTokenSource();
        var rig = OrchestratorRig.Create(HttpStatusCode.Accepted, onFetch: () => cts.Cancel());

        var act = () => rig.RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.History.ClaimAttempts.Should().BeEmpty();
        rig.History.SavedModelRuns.Should().BeEmpty("a cancelled run records no model outcome at all");
    }

    // ── Executor: run finalization ────────────────────────────────────────────

    [Fact]
    public async Task ACleanRun_WritesItsOwnTerminalStatus_Once()
    {
        var rig = await ExecutorRig.CreateAsync();

        var run = await rig.RunAsync();

        run.Result!.Status.Should().Be("success");
        rig.History.FinishedRuns.Should().ContainSingle().Which.Status.Should().Be("success");
    }

    [Fact]
    public async Task AnExceptionAfterRunStart_FinalizesTheRunFailed_AndPropagates()
    {
        // H1b moved the discovery read BEFORE the run row (plan freeze at admission), so a discovery fault is no
        // longer "after run start". The fault is injected where it still is: the credential READ, which happens
        // after StartRunAsync inside the controlled-finalization block.
        var rig = await ExecutorRig.CreateAsync(afterRunStartFault: new InvalidOperationException("boom"));

        var act = () => rig.RunAsync();

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("boom");
        var run = rig.History.FinishedRuns.Should().ContainSingle().Subject;
        run.Status.Should().Be("failed");
        run.ErrorMessage.Should().Be(OdooSyncExecutor.FailedRunMessage, "the persisted reason is sanitized");
        rig.History.StartedRuns.Should().ContainSingle().Which.Status.Should().NotBe("running");
    }

    [Fact]
    public async Task ACancellationAfterRunStart_FinalizesTheRunCancelled_WithAFreshToken_AndNoFailureHealth()
    {
        using var cts = new CancellationTokenSource();
        var rig = await ExecutorRig.CreateAsync(onFetch: () => cts.Cancel());

        var act = () => rig.RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        var run = rig.History.FinishedRuns.Should().ContainSingle().Subject;
        run.Status.Should().Be("failed");
        run.ErrorMessage.Should().Be(OdooSyncExecutor.CancelledRunMessage);

        rig.History.LastFinishRunToken.CanBeCanceled.Should().BeTrue("cleanup is bounded, never unbounded");
        rig.History.LastFinishRunToken.IsCancellationRequested.Should().BeFalse(
            "cleanup must not reuse the caller's already-cancelled token");

        var health = (await rig.Connectors.FindAsync(ConnectorId, OrgId))!.Health;
        health.ConsecutiveFailures.Should().Be(0, "a cancellation is not a source failure");
        health.LastError.Should().BeNull();
        health.LastSuccessfulSyncAt.Should().BeNull("a cancelled run is not a successful sync");
    }

    [Fact]
    public async Task ACleanupFailure_PreservesTheOriginalException()
    {
        var rig = await ExecutorRig.CreateAsync(afterRunStartFault: new InvalidOperationException("original"));
        var cleanupAttempted = false;
        rig.History.OnFinishRun = (_, status, _) =>
        {
            if (status == "failed") { cleanupAttempted = true; throw new TimeoutException("cleanup failed too"); }
        };

        var act = () => rig.RunAsync();

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("original");
        cleanupAttempted.Should().BeTrue("anti-vacuity: the failure must happen after run start, so cleanup ran and failed");
    }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b. The discovery snapshot is read at ADMISSION (plan freeze), before coverage and before
    /// any Vault, history or source work. Its infrastructure failure is TRANSIENT: it propagates unchanged — never a
    /// coverage 409, never a run row, never a credential read.
    /// </summary>
    [Fact]
    public async Task ADiscoveryReadFailure_AtPlanFreeze_PropagatesBeforeAnyRunRowOrVaultRead()
    {
        var rig = await ExecutorRig.CreateAsync(discoveryFault: new TimeoutException("snapshot store timed out"));

        var act = () => rig.RunAsync();

        (await act.Should().ThrowAsync<TimeoutException>()).Which.Message.Should().Be("snapshot store timed out");
        rig.History.StartedRuns.Should().BeEmpty("the plan is frozen before any run row exists");
        rig.Secrets.HasSecretCallCount.Should().Be(0, "no credential presence check before the plan is frozen");
        rig.Secrets.GetSecretCallCount.Should().Be(0);
    }

    // ── Backfill: claim bookkeeping after a republish ─────────────────────────

    [Fact]
    public async Task ABackfillRepublish_RecordsOwnershipWithItsOwnToken()
    {
        var rig = await BackfillRig.CreateAsync(HttpStatusCode.Accepted);

        var run = await rig.RunAsync();

        run.Result!.TotalEventsRepublished.Should().Be(1);
        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;
        rig.History.Marks.Should().ContainSingle().Which.Should().Be(
            (attempt.Key, attempt.CandidateToken, "dispatched", true));
    }

    [Fact]
    public async Task ABackfill_NeverMarksAClaimAnotherWorkerHolds()
    {
        var rig = await BackfillRig.CreateAsync(HttpStatusCode.Accepted);
        var foreignToken = Guid.NewGuid();
        rig.History.SeedClaim(rig.Key, OrgId, ConnectorId, "sale.order", "claimed", foreignToken, DateTimeOffset.UtcNow);

        var run = await rig.RunAsync();

        rig.Ingest.Calls.Should().Be(1, "backfill is dispatch-first by design");
        run.Result!.TotalEventsRepublished.Should().Be(1);
        rig.History.ClaimAttempts.Should().ContainSingle()
            .Which.Outcome.Should().Be(OdooClaimAcquisitionStatus.InFlight);
        rig.History.Marks.Should().BeEmpty("backfill must never mark somebody else's live claim");
        rig.History.GetClaimToken(rig.Key).Should().Be(foreignToken);
    }

    [Fact]
    public async Task ABackfillWhoseDispatchFails_FabricatesNoOwnership()
    {
        var rig = await BackfillRig.CreateAsync(HttpStatusCode.BadRequest);

        await rig.RunAsync();

        rig.History.ClaimAttempts.Should().BeEmpty();
        rig.History.Marks.Should().BeEmpty();
    }

    // ── Completion state ownership is never reacquired (Item 11, O1b) ───────────

    [Fact]
    public void EveryRunModel_MustNameItsStateOwnership_WhichHasNoDefaultAndIsNeverNull()
    {
        // Compilation enforces this for every constructor call: omitting the argument does not compile, and passing
        // null is a nullability warning. This pins the contract itself, so it cannot silently become optional again.
        var constructor = typeof(OdooSyncRunModel).GetConstructors().Should().ContainSingle().Subject;
        var parameter = constructor.GetParameters().Single(p => p.Name == nameof(OdooSyncRunModel.StateOwnership));
        parameter.ParameterType.Should().Be(typeof(OdooModelStateOwnership));
        parameter.IsOptional.Should().BeFalse("a default would let a run reach the completion write owning nothing");
        parameter.HasDefaultValue.Should().BeFalse();

        var nullability = new NullabilityInfoContext();
        nullability.Create(parameter).WriteState.Should().Be(NullabilityState.NotNull);
        nullability.Create(typeof(OdooSyncRunModel).GetProperty(nameof(OdooSyncRunModel.StateOwnership))!)
            .ReadState.Should().Be(NullabilityState.NotNull);
    }

    [Fact]
    public void TheCompletionWrite_NeverReadsModelState_SoItCannotReacquireAGeneration()
    {
        var source = File.ReadAllText(Path.Combine(ApiProjectRoot(),
            "src", "OrqentraApi", "Connectors", "Odoo", "PostgresOdooSyncHistoryRepository.cs"));
        var start = source.IndexOf("public async Task SaveModelRunsAsync(", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var end = source.IndexOf("\n    public ", start + 1, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        var body = System.Text.RegularExpressions.Regex.Replace(
            source[start..end], @"//.*?$", "", System.Text.RegularExpressions.RegexOptions.Multiline);

        body.Should().Contain("AdvanceModelStateAsync", "the method under inspection is the completion writer");
        body.Should().NotContain("ReadModelStateAsync", "the completion write must not read the row it writes");
        body.Should().NotContain("GetModelSyncStateAsync");
        body.Should().NotContainEquivalentOf("FROM odoo_model_sync_state");
    }

    [Theory]
    [InlineData("lost")]
    [InlineData("none")]
    public async Task TheInMemoryDouble_KeepsTheSameContract_HistoryOnly_WithoutAnOwnedGeneration(string label)
    {
        var history = new InMemoryOdooSyncHistoryRepository();
        history.SeedModelState(OrgId, ConnectorId, "sale.order", null, "2026-02-01 00:00:00", version: 1);
        var ownership = label == "lost" ? OdooModelStateOwnership.Lost : null!;
        var run = new OdooSyncRunModel(Guid.NewGuid(), OrgId, ConnectorId, "sale.order", "success", 1, 1, 0, 0, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, ownership);
        var absent = run with { ModelName = "account.move" };

        await history.SaveModelRunsAsync([run, absent]);

        history.SavedModelRuns.Should().HaveCount(2);
        (await history.GetModelSyncStateAsync(OrgId, ConnectorId, "sale.order"))!.Version.Should().Be(1);
        (await history.GetModelSyncStateAsync(OrgId, ConnectorId, "account.move")).Should().BeNull();
        history.CompletionWrites.Should().OnlyContain(c => c.Outcome == "skipped_ownership_lost");
    }

    private static string ApiProjectRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    // ── Fixtures ──────────────────────────────────────────────────────────────

    private static readonly IReadOnlyDictionary<string, object?> SaleOrder =
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"]           = 1,
            ["name"]         = "SO/2026/00001",
            ["state"]        = "sale",
            ["write_date"]   = "2026-01-15 10:00:00",
            ["date_order"]   = "2026-01-15 09:00:00",
            ["partner_id"]   = new object[] { 10, "Partner" },
            ["amount_total"] = 1000d,
            ["create_date"]  = "2026-01-10 08:00:00",
        };

    /// <summary>The production key for <see cref="SaleOrder"/>, derived through the real adapter.</summary>
    private static string SaleOrderKey()
    {
        OdooAdapterRegistry.TryGet("sale.order", out var adapter).Should().BeTrue();
        var mapped = adapter!.MapRecord(SaleOrder, ConnectorId.ToString(), OrgId, null, null)!;
        var input = $"{OrgId}:{ConnectorId}:odoo:sale.order:{mapped.RecordId}:{mapped.EventType}:{mapped.WriteDate}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
    }

    private sealed class OrchestratorRig
    {
        public required InMemoryOdooSyncHistoryRepository History { get; init; }
        public required HookedIngest Ingest { get; init; }
        public required OdooModelSyncOrchestrator Orchestrator { get; init; }
        public required IOdooApiClient Client { get; init; }
        public string Key { get; } = SaleOrderKey();

        public static OrchestratorRig Create(HttpStatusCode ingestStatus, Action? onFetch = null)
        {
            var history = new InMemoryOdooSyncHistoryRepository();
            var ingest = new HookedIngest { Status = ingestStatus };
            return new OrchestratorRig
            {
                History = history,
                Ingest = ingest,
                Client = new OneRecordClient(onFetch),
                Orchestrator = new OdooModelSyncOrchestrator(
                    history, new NoDiscovery(), OdooSyncDispatchHarness.Real(ingest),
                    NullLogger<OdooModelSyncOrchestrator>.Instance),
            };
        }

        public Task<MultiModelSyncOutcome> RunAsync(CancellationToken ct = default)
            => Orchestrator.RunAsync(
                Guid.NewGuid(), ConnectorId, OrgId, Client, 7, "fixture-key", "db",
                null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, ct);
    }

    private sealed class ExecutorRig
    {
        public required InMemoryConnectorRepository Connectors { get; init; }
        public required InMemoryOdooSyncHistoryRepository History { get; init; }
        public required InMemorySecretStore Secrets { get; init; }
        public required IConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult> Sync { get; init; }

        public Task<ConnectorOperationalRun<OdooSyncResult>> RunAsync(CancellationToken ct = default)
            => Sync.RunAsync(
                ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
                new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } }, ct);

        public static async Task<ExecutorRig> CreateAsync(
            Exception? discoveryFault = null, Action? onFetch = null, Exception? afterRunStartFault = null)
        {
            var (connectors, configuration, secrets, cfg) = await EligibleConnectorAsync();
            secrets.ThrowOnGetSecret = afterRunStartFault;
            var history = new InMemoryOdooSyncHistoryRepository();
            var ingest = new HookedIngest { Status = HttpStatusCode.Accepted };

            var modelSync = new OdooModelSyncOrchestrator(
                history, discoveryFault is null ? new NoDiscovery() : new ThrowingDiscovery(discoveryFault),
                OdooSyncDispatchHarness.Real(ingest), NullLogger<OdooModelSyncOrchestrator>.Instance);

            return new ExecutorRig
            {
                Connectors = connectors,
                History = history,
                Secrets = secrets,
                Sync = D5TestWiring.BuildSyncOrchestrator(
                    configuration, cfg, secrets, new FixedClientFactory(new EmptyClient(onFetch)),
                    history, modelSync, new InMemoryEventRepository(), connectors),
            };
        }
    }

    private sealed class BackfillRig
    {
        public required InMemoryOdooSyncHistoryRepository History { get; init; }
        public required HookedIngest Ingest { get; init; }
        public required IConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult> Backfill { get; init; }
        public string Key { get; } = SaleOrderKey();

        public Task<ConnectorOperationalRun<OdooBackfillResult>> RunAsync()
            => Backfill.RunAsync(
                ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
                new OdooBackfillExecution
                {
                    Mode = ConnectorBackfillMode.ForceRepublish,
                    DryRun = false,
                    Plan = new OdooBackfillPlan
                    {
                        Models = ["sale.order"],
                        Warnings = [],
                        AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
                        {
                            ["sale.order"] = new HashSet<string>(SaleOrder.Keys, StringComparer.Ordinal),
                        },
                    },
                });

        public static async Task<BackfillRig> CreateAsync(HttpStatusCode ingestStatus)
        {
            var (connectors, configuration, secrets, cfg) = await EligibleConnectorAsync();
            var history = new InMemoryOdooSyncHistoryRepository();
            var ingest = new HookedIngest { Status = ingestStatus };
            return new BackfillRig
            {
                History = history,
                Ingest = ingest,
                Backfill = D5TestWiring.BuildBackfillOrchestrator(
                    configuration, cfg, secrets, new FixedClientFactory(new OneRecordClient(null)),
                    history, new InMemoryEventRepository(), ingest),
            };
        }
    }

    private static async Task<(InMemoryConnectorRepository, LegacyBackedConfigurationRepository, InMemorySecretStore, IConfiguration)>
        EligibleConnectorAsync()
    {
        var connectors = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);

        await connectors.CreateAsync(new ConnectorRecord
        {
            // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            ConnectorId = ConnectorId,
            OrganizationId = OrgId,
            ConnectorType = "erp",
            SourceSystem = "odoo",
            CredentialRef = reference.ToString(),
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Version = "17.0",
            Enabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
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

        return (connectors, configuration, secrets, cfg);
    }

    /// <summary>The ingest boundary, with a hook that runs while a request is in the air.</summary>
    private sealed class HookedIngest : IHttpClientFactory
    {
        private readonly Handler _handler;
        public HookedIngest() => _handler = new Handler(this);

        public HttpStatusCode Status { get; set; } = HttpStatusCode.Accepted;
        public Func<CancellationToken, Task>? DuringSend { get; set; }
        public int Calls => _handler.Calls;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        private sealed class Handler(HookedIngest owner) : HttpMessageHandler
        {
            public int Calls { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                if (owner.DuringSend is { } hook) await hook(cancellationToken);
                return new HttpResponseMessage(owner.Status);
            }
        }
    }

    private sealed class FixedClientFactory(IOdooApiClient client) : IOdooApiClientFactory
    {
        public IOdooApiClient Create(string baseUrl, string apiMode) => client;
    }

    /// <summary>An authenticating source that returns one sale order, like a real client it swallows errors.</summary>
    private class OneRecordClient(Action? onFetch) : IOdooApiClient
    {
        public string ApiMode => OdooApiMode.XmlRpc;

        public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default)
            => Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));

        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

        public Task<OdooFetchResult> FetchSaleOrdersAsync(string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchResult(true, [], null));

        public Task<ModelDiscoveryInfo> DiscoverModelAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default)
            => Task.FromResult(new ModelDiscoveryInfo(model, true, true, new HashSet<string>(StringComparer.Ordinal), null));

        public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default)
            => Task.FromResult(new OdooContextInfo("UTC", "en_US", "Acme"));

        public virtual Task<OdooFetchRecordsResult> FetchRecordsAsync(
            string db, int uid, string apiKey, string model,
            IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
            int limit, string order, CancellationToken ct = default)
        {
            if (onFetch is not null)
            {
                onFetch();
                // A real Odoo client converts its own exceptions — including a cancellation — into a failed result.
                return Task.FromResult(new OdooFetchRecordsResult(false, [], "operation was cancelled"));
            }

            return Task.FromResult(model == "sale.order"
                ? OdooFakeSearch.Apply([SaleOrder], domain, limit, order)
                : new OdooFetchRecordsResult(true, [], null));
        }
    }

    /// <summary>A quiet source: nothing changed upstream. The same swallowing behaviour on cancellation.</summary>
    private sealed class EmptyClient(Action? onFetch) : OneRecordClient(null)
    {
        public override Task<OdooFetchRecordsResult> FetchRecordsAsync(
            string db, int uid, string apiKey, string model,
            IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
            int limit, string order, CancellationToken ct = default)
        {
            if (onFetch is null)
                return Task.FromResult(new OdooFetchRecordsResult(true, [], null));

            onFetch();
            return Task.FromResult(new OdooFetchRecordsResult(false, [], "operation was cancelled"));
        }
    }

    private sealed class NoDiscovery : IOdooDiscoveryRepository
    {
        public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
            => Task.FromResult(Guid.NewGuid());

        public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult<OdooDiscoverySnapshot?>(null);
    }

    private sealed class ThrowingDiscovery(Exception fault) : IOdooDiscoveryRepository
    {
        public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
            => throw fault;

        public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
            => throw fault;
    }
}

/// <summary>
/// THE LEASE ARITHMETIC AGAINST THE COMPOSED HOST. OdooClaimLease.MaxExpectedRecordOwnership is only true
/// while the ingest dispatch and the database driver keep the bounds it assumes; if either is raised, a
/// healthy slow worker could lose its claim to a reclaimer, and this fails first.
///
/// THE DISPATCH BOUND IS NOW EXPLICIT (Item 11, O2b). It used to be the 100-second default of an
/// UNREGISTERED client name — a bound nobody chose, inherited by accident, and silently re-inheritable by
/// the next call site that typed a name. It is now the Ingest deadline every dispatch links, and the lease
/// is sized against exactly that value.
/// </summary>
public sealed class OdooClaimLeaseCompositionTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    [Fact]
    public void TheDispatchBound_IsTheGenericDispatcherDeadline_NotAClientTimeout()
    {
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();

        // What the lease assumes IS what a dispatch is given: one value, in one place. Since O3c that owner
        // is the generic dispatcher, and since O4 there is no Odoo ingest deadline left to confuse it with.
        OdooClaimLease.AssumedIngestTimeout.Should().Be(ConnectorRawEventDispatcher.DispatchDeadline);

        // And the client itself imposes nothing — under ResponseHeadersRead its timeout would not bound the
        // body anyway, and a second timer would only race the deadline to classify the same stall.
        clients.CreateClient(ConnectorRawEventDispatcher.ClientName).Timeout
            .Should().Be(Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public void TheDatabaseDriverDefaults_MatchTheAssumedBounds()
    {
        var defaults = new Npgsql.NpgsqlConnectionStringBuilder();

        TimeSpan.FromSeconds(defaults.Timeout).Should().BeLessThanOrEqualTo(OdooClaimLease.AssumedDatabaseConnectTimeout);
        TimeSpan.FromSeconds(defaults.CommandTimeout).Should().BeLessThanOrEqualTo(OdooClaimLease.AssumedDatabaseCommandTimeout);
    }
}
