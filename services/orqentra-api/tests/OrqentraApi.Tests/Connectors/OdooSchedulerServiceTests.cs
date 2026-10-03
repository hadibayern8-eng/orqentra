using OrqentraApi.Connectors.Framework;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Scheduling;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// OdooSchedulerService (Connector Scheduler Identity, SI-3) over a FAKE fleet authority and a fake shared funnel.
/// The real authority — the dedicated orqentra_scheduler login, the leader lock and the fleet statement — is proven
/// against disposable PostgreSQL in <c>SchedulerRuntimeRlsTests</c>; these tests pin the service's own decisions:
/// polling-off no-touch, fail-closed initialization, leader/non-leader, the per-candidate classification, the
/// trusted hand-off, and that no candidate starts after leadership is lost or cancellation is requested.
/// </summary>
public sealed class OdooSchedulerServiceTests
{
    private static readonly Guid OrgA = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid OrgB = Guid.Parse("00000000-0000-0000-0000-000000000002");

    private static (OdooSchedulerService Scheduler, FakeSchedulerAuthority Authority, InMemoryOdooConnectorService Funnel,
        CountingSchedulerSecretStore Vault, SchedulerRuntimeStatus Status, Func<int> FactoryCalls)
        Build(bool pollingEnabled = true, FakeSchedulerAuthority? authority = null, string? refuseCreation = null)
    {
        var funnel = new InMemoryOdooConnectorService();
        var vault = new CountingSchedulerSecretStore();
        var services = new ServiceCollection();
        services.AddSingleton<IOdooConnectorService>(funnel);
        services.AddSingleton<ISecretStore>(vault);
        var provider = services.BuildServiceProvider();

        var fake = authority ?? new FakeSchedulerAuthority();
        var status = new SchedulerRuntimeStatus();
        var calls = 0;
        var scheduler = new OdooSchedulerService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new OdooPollingOptions { PollingEnabled = pollingEnabled }),
            status,
            NullLogger<OdooSchedulerService>.Instance,
            () =>
            {
                calls++;
                return refuseCreation is null ? new SchedulerAuthorityCreation(fake, null) : SchedulerAuthorityCreation.Refused(refuseCreation);
            });
        return (scheduler, fake, funnel, vault, status, () => calls);
    }

    private static async Task<(OdooSchedulerService, FakeSchedulerAuthority, InMemoryOdooConnectorService, CountingSchedulerSecretStore)>
        ReadyAsync(params SchedulerCandidate[] candidates)
    {
        var (scheduler, authority, funnel, vault, _, _) = Build();
        authority.Candidates.AddRange(candidates);
        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeTrue();
        return (scheduler, authority, funnel, vault);
    }

    // ── Polling off: nothing is built, opened, verified or ticked ────────────────────────────

    [Fact]
    public async Task PollingOff_NeverBuildsTheAuthority_NeverTicks_AndReportsDisabled()
    {
        var (scheduler, authority, funnel, vault, status, factoryCalls) = Build(pollingEnabled: false);

        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeFalse();
        var tick = await scheduler.TickAsync(CancellationToken.None);

        factoryCalls().Should().Be(0, "polling off never reads ConnectionStrings:Scheduler nor builds a data source");
        authority.Verifications.Should().Be(0);
        authority.Acquisitions.Should().Be(0, "no leader lock is attempted");
        authority.Enumerations.Should().Be(0);
        tick.Outcome.Should().Be(SchedulerTickOutcome.NotRunning);
        funnel.SyncCalls.Should().BeEmpty();
        vault.Calls.Should().Be(0);
        status.State.Should().Be(SchedulerRuntimeState.Disabled);
        status.IsPollingExecutable("odoo").Should().BeFalse();
    }

    // ── Polling on: fail closed before any tick ──────────────────────────────────────────────

    [Theory]
    [InlineData(SchedulerReasons.NotConfigured)]
    [InlineData(SchedulerReasons.WrongIdentity)]
    public async Task PollingOn_UnusableConfiguration_RefusesTheScheduler_WithNoFallback(string reason)
    {
        var (scheduler, authority, funnel, _, status, _) = Build(refuseCreation: reason);

        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeFalse();
        (await scheduler.TickAsync(CancellationToken.None)).Outcome.Should().Be(SchedulerTickOutcome.NotRunning);

        status.State.Should().Be(SchedulerRuntimeState.Refused);
        status.Reason.Should().Be(reason);
        status.IsPollingExecutable("odoo").Should().BeFalse();
        authority.Acquisitions.Should().Be(0);
        funnel.SyncCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(SchedulerReasons.PostureMismatch)]
    [InlineData(SchedulerReasons.Unreachable)]
    [InlineData(SchedulerReasons.AuthFailed)]
    public async Task PollingOn_FailedVerification_RefusesTheScheduler_AndDisposesTheAuthority(string reason)
    {
        var authority = new FakeSchedulerAuthority { VerifyResult = SchedulerVerification.Refused(reason) };
        var (scheduler, _, funnel, _, status, _) = Build(authority: authority);

        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeFalse();
        (await scheduler.TickAsync(CancellationToken.None)).Outcome.Should().Be(SchedulerTickOutcome.NotRunning);

        status.State.Should().Be(SchedulerRuntimeState.Refused);
        status.Reason.Should().Be(reason);
        authority.Disposed.Should().BeTrue();
        authority.Acquisitions.Should().Be(0);
        funnel.SyncCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task PollingOn_Verified_MakesPollingExecutable_ForOdooOnly()
    {
        var (scheduler, _, _, _, status, _) = Build();
        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeTrue();

        status.State.Should().Be(SchedulerRuntimeState.Verified);
        status.IsPollingExecutable("odoo").Should().BeTrue();
        status.IsPollingExecutable("dynamics365_business_central").Should().BeFalse("Business Central has no scheduler");
        status.IsPollingExecutable("Odoo").Should().BeFalse("ordinal, exact");
    }

    // ── Leadership ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NonLeader_SkipsTheWholeTick_WithoutEnumerating()
    {
        var (scheduler, authority, funnel, _) = await ReadyAsync(new SchedulerCandidate(OrgA, Guid.NewGuid()));
        authority.IsLeader = false;

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.NotLeader);
        authority.Enumerations.Should().Be(0);
        authority.LeadershipVerifications.Should().Be(0);
        funnel.SyncCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Leader_HoldsLeadershipUntilEveryCandidateFinished_ThenReleasesIt()
    {
        var c1 = new SchedulerCandidate(OrgA, Guid.NewGuid());
        var c2 = new SchedulerCandidate(OrgB, Guid.NewGuid());
        var (scheduler, authority, funnel, _) = await ReadyAsync(c1, c2);
        // Recorded, not asserted, inside the funnel: the scheduler isolates per-candidate exceptions, so an assertion
        // thrown there would be swallowed as a source failure and prove nothing.
        var releasedDuringCandidates = new List<bool>();
        funnel.SyncBehavior = _ => { releasedDuringCandidates.Add(authority.LeadershipReleased); return null; };

        var tick = await scheduler.TickAsync(CancellationToken.None);

        releasedDuringCandidates.Should().Equal([false, false], "the lock is held while every candidate runs");
        tick.Candidates.Should().OnlyContain(c => c.Outcome == SchedulerCandidateOutcome.Started);
        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        authority.LeadershipReleased.Should().BeTrue();
        authority.LeadershipChecks.Should().Be(2, "leadership is re-checked before EACH candidate starts");
        authority.LeadershipVerifications.Should().Be(1, "the posture is re-proven on the tick's own connection");
    }

    [Fact]
    public async Task LeadershipLost_StopsTheTick_NoFurtherCandidateStarts_AndTheLeaseIsReleased()
    {
        var (scheduler, authority, funnel, _) = await ReadyAsync(
            new SchedulerCandidate(OrgA, Guid.NewGuid()), new SchedulerCandidate(OrgA, Guid.NewGuid()),
            new SchedulerCandidate(OrgB, Guid.NewGuid()));
        authority.LoseLeadershipAfterChecks = 1;

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        tick.Reason.Should().Be("leadership");
        funnel.SyncCalls.Should().HaveCount(1, "the first candidate ran; nothing started after the lock was lost");
        authority.LeadershipReleased.Should().BeTrue();
    }

    [Fact]
    public async Task LeaderPostureDrift_FailsTheTick_BeforeEnumeration_AndRefusesPolling()
    {
        var (scheduler, authority, funnel, _) = await ReadyAsync(new SchedulerCandidate(OrgA, Guid.NewGuid()));
        authority.LeadershipVerifyResult = SchedulerVerification.Refused(SchedulerReasons.PostureMismatch);

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        authority.Enumerations.Should().Be(0);
        funnel.SyncCalls.Should().BeEmpty();
        authority.LeadershipReleased.Should().BeTrue();
    }

    [Fact]
    public async Task EnumerationFailure_IsATickFailure_NeverAnEmptyFleet()
    {
        var (scheduler, authority, funnel, vault) = await ReadyAsync(new SchedulerCandidate(OrgA, Guid.NewGuid()));
        authority.EnumerationThrows = true;

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        tick.Reason.Should().Be("enumeration");
        funnel.SyncCalls.Should().BeEmpty();
        vault.Calls.Should().Be(0);
        authority.LeadershipReleased.Should().BeTrue();
    }

    [Fact]
    public async Task LeaderLockInfrastructureFailure_IsATickFailure()
    {
        var (scheduler, authority, funnel, _) = await ReadyAsync(new SchedulerCandidate(OrgA, Guid.NewGuid()));
        authority.AcquireThrows = true;

        (await scheduler.TickAsync(CancellationToken.None)).Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        funnel.SyncCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Cancellation_StartsNoFurtherCandidate_AndReleasesLeadership()
    {
        using var cts = new CancellationTokenSource();
        var (scheduler, authority, funnel, _) = await ReadyAsync(
            new SchedulerCandidate(OrgA, Guid.NewGuid()), new SchedulerCandidate(OrgB, Guid.NewGuid()));
        funnel.SyncBehavior = _ => { cts.Cancel(); return null; };

        var tick = await scheduler.TickAsync(cts.Token);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Cancelled);
        funnel.SyncCalls.Should().HaveCount(1);
        authority.LeadershipReleased.Should().BeTrue();
    }

    // ── The trusted hand-off into the shared funnel ──────────────────────────────────────────

    [Fact]
    public async Task EachCandidate_ReEntersTheSharedFunnel_AsScheduled_WithASystemContextForItsOwnTenant()
    {
        var a = new SchedulerCandidate(OrgA, Guid.NewGuid());
        var b = new SchedulerCandidate(OrgB, Guid.NewGuid());
        var (scheduler, _, funnel, vault) = await ReadyAsync(a, b);

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Candidates.Select(c => c.Outcome).Should().AllBeEquivalentTo(SchedulerCandidateOutcome.Started);
        funnel.SyncCalls.Should().AllSatisfy(c => c.Trigger.Should().Be(ConnectorSyncTrigger.Scheduled));
        funnel.SyncContexts.Select(c => (c.OrganizationId, c.ConnectorId)).Should().Equal(
            (OrgA.ToString("D"), a.ConnectorId), (OrgB.ToString("D"), b.ConnectorId));
        funnel.SyncContexts.Should().AllSatisfy(c =>
        {
            c.ActorUserId.Should().BeNull();
            c.Provenance.Should().Be(ConnectorRequestProvenance.System);
        });
        vault.Calls.Should().Be(0, "the scheduler itself never touches Vault — only the admitted executor does");
    }

    [Fact]
    public async Task DisabledAfterEnumeration_IsSkippedByAdmission_AndTheTickContinues()
    {
        var disabled = new SchedulerCandidate(OrgA, Guid.NewGuid());
        var other = new SchedulerCandidate(OrgB, Guid.NewGuid());
        var (scheduler, _, funnel, _) = await ReadyAsync(disabled, other);
        funnel.SyncBehavior = ctx => ctx.ConnectorId == disabled.ConnectorId ? throw new ConnectorDisabledException() : null;

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        tick.Candidates[0].Should().Be(new SchedulerCandidateReport(
            OrgA, disabled.ConnectorId, SchedulerCandidateOutcome.SkippedByAdmission, "connector_disabled"));
        tick.Candidates[1].Outcome.Should().Be(SchedulerCandidateOutcome.Started);
    }

    [Fact]
    public async Task OutcomeClassification_IsClosed_AndPerCandidate()
    {
        var ids = Enumerable.Range(0, 6).Select(_ => new SchedulerCandidate(OrgA, Guid.NewGuid())).ToArray();
        var (scheduler, _, funnel, _) = await ReadyAsync(ids);
        funnel.SyncBehavior = ctx =>
        {
            var i = Array.FindIndex(ids, c => c.ConnectorId == ctx.ConnectorId);
            return i switch
            {
                0 => throw new KeyNotFoundException("gone"),
                1 => throw new ConnectorEventTypeCoverageIncompleteException(
                         new EventTypeCoverageResult
                         {
                             Outcome = EventTypeCoverageOutcome.MissingDeclarationTypes,
                             MissingEventTypes = ["sale_order_created"],
                         }),
                2 => new OdooSyncResult(Guid.NewGuid(), 0, "blocked", "skipped", DateTimeOffset.UtcNow, BlockedReason: "not_verified"),
                3 => throw new HttpRequestException("source down"),
                4 => new OdooSyncResult(Guid.NewGuid(), 0, "real", "skipped", DateTimeOffset.UtcNow),
                _ => null,
            };
        };

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed, "one candidate's failure never aborts the others");
        tick.Candidates.Select(c => (c.Outcome, c.Reason)).Take(3).Should().Equal(
            (SchedulerCandidateOutcome.Disappeared, "not_found"),
            (SchedulerCandidateOutcome.SkippedByAdmission, "coverage_incomplete"),
            (SchedulerCandidateOutcome.SkippedByAdmission, "not_verified"));
        tick.Candidates[3].Outcome.Should().Be(SchedulerCandidateOutcome.SourceFailed);
        tick.Candidates[4].Outcome.Should().Be(SchedulerCandidateOutcome.Overlap);
        tick.Candidates[5].Outcome.Should().Be(SchedulerCandidateOutcome.Started);
    }

    [Fact]
    public async Task ActiveSyncs_Overlap_SkipsTheCandidate_AndIsReleasedAfterwards()
    {
        var c = new SchedulerCandidate(OrgA, Guid.NewGuid());
        var (scheduler, _, funnel, _) = await ReadyAsync(c);
        scheduler.ActiveSyncs.TryAdd(c.ConnectorId, 0);

        (await scheduler.TickAsync(CancellationToken.None)).Candidates.Single().Outcome
            .Should().Be(SchedulerCandidateOutcome.Overlap);
        funnel.SyncCalls.Should().BeEmpty();

        scheduler.ActiveSyncs.TryRemove(c.ConnectorId, out _);
        await scheduler.TickAsync(CancellationToken.None);
        scheduler.ActiveSyncs.ContainsKey(c.ConnectorId).Should().BeFalse();
    }

    [Fact]
    public async Task ManualSyncNow_UsesTriggerManual()
    {
        var odooSvc = new InMemoryOdooConnectorService();
        await odooSvc.SyncNowAsync("org-test");
        odooSvc.SyncCalls.Should().ContainSingle(c => c.Trigger == ConnectorSyncTrigger.Manual);
    }
}

/// <summary>A scripted fleet authority: counts every verification, acquisition, check and enumeration.</summary>
internal sealed class FakeSchedulerAuthority : ISchedulerFleetAuthority
{
    public List<SchedulerCandidate> Candidates { get; } = [];
    public SchedulerVerification VerifyResult { get; set; } = SchedulerVerification.Ok();
    public SchedulerVerification LeadershipVerifyResult { get; set; } = SchedulerVerification.Ok();
    public bool IsLeader { get; set; } = true;
    public bool AcquireThrows { get; set; }
    public bool EnumerationThrows { get; set; }
    public int? LoseLeadershipAfterChecks { get; set; }

    public int Verifications { get; private set; }
    public int Acquisitions { get; private set; }
    public int Enumerations { get; set; }
    public int LeadershipChecks { get; set; }
    public int LeadershipVerifications { get; set; }
    public bool LeadershipReleased { get; set; }
    public bool Disposed { get; private set; }

    public Task<SchedulerVerification> VerifyAsync(CancellationToken ct) { Verifications++; return Task.FromResult(VerifyResult); }

    public Task<ISchedulerLeadership?> TryAcquireLeadershipAsync(CancellationToken ct)
    {
        Acquisitions++;
        if (AcquireThrows) throw new InvalidOperationException("connection refused");
        LeadershipReleased = false;
        return Task.FromResult<ISchedulerLeadership?>(IsLeader ? new Lease(this) : null);
    }

    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }

    private sealed class Lease(FakeSchedulerAuthority owner) : ISchedulerLeadership
    {
        public Task<SchedulerVerification> VerifyAsync(CancellationToken ct)
        {
            owner.LeadershipVerifications++;
            return Task.FromResult(owner.LeadershipVerifyResult);
        }

        public Task<IReadOnlyList<SchedulerCandidate>> EnumerateOdooCandidatesAsync(CancellationToken ct)
        {
            owner.Enumerations++;
            if (owner.EnumerationThrows) throw new InvalidOperationException("fleet read failed");
            return Task.FromResult<IReadOnlyList<SchedulerCandidate>>(owner.Candidates.ToList());
        }

        public Task EnsureLeadershipHeldAsync(CancellationToken ct)
        {
            // A released lease is a closed connection: it can no longer prove anything.
            if (owner.LeadershipReleased) throw new ObjectDisposedException("lease");
            owner.LeadershipChecks++;
            if (owner.LoseLeadershipAfterChecks is { } n && owner.LeadershipChecks > n)
                throw new SchedulerLeadershipLostException();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() { owner.LeadershipReleased = true; return ValueTask.CompletedTask; }
    }
}

/// <summary>Counts every secret-store call so "the scheduler never touches Vault" is an assertion.</summary>
internal sealed class CountingSchedulerSecretStore : ISecretStore
{
    public int Calls { get; private set; }

    public Task<bool> HasSecretAsync(CredentialReference reference, string key, CancellationToken ct = default)
    { Calls++; return Task.FromResult(false); }

    public Task<string?> GetSecretAsync(CredentialReference reference, string key, CancellationToken ct = default)
    { Calls++; return Task.FromResult<string?>(null); }

    public Task StoreSecretAsync(CredentialReference reference, string key, string value, CancellationToken ct = default)
    { Calls++; return Task.CompletedTask; }

    public Task ApplySecretChangesAsync(
        CredentialReference reference, IReadOnlyList<SecretFieldChange> changes, CancellationToken ct = default)
    { Calls++; return Task.CompletedTask; }

    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference reference, CancellationToken ct = default)
    { Calls++; return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal)); }
}
