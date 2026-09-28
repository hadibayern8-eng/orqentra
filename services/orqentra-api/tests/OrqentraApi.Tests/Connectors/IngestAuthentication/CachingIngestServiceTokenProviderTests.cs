using System.Collections.Concurrent;
using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 — the per-organization cache (frozen D1), single flight, and the process-wide credential
/// back-off (frozen D2), driven through a controllable exchange and a manual clock.
/// </summary>
public sealed class CachingIngestServiceTokenProviderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A fake IAM exchange. By default it answers at once with a 300-second token for the REQUESTED
    /// organization, anchored at the clock's current time. It can be scripted per call and gated.
    /// </summary>
    private sealed class FakeExchange(S4Clock clock) : IIamServiceTokenExchange
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public Func<string, IngestServiceTokenResult>? Next { get; set; }
        public TaskCompletionSource? Gate { get; set; }
        public int Issued;

        public async Task<IngestServiceTokenResult> ExchangeAsync(string organizationId, CancellationToken ct = default)
        {
            Calls.Enqueue(organizationId);
            var started = clock.GetUtcNow();
            if (Gate is { } gate)
                await gate.Task.WaitAsync(ct);
            if (Next is { } next)
                return next(organizationId);
            var n = Interlocked.Increment(ref Issued);
            return IngestServiceTokenResult.Acquired(
                new IngestServiceToken(S4.Jws($"tok{n}"), organizationId, started.AddSeconds(300)));
        }
    }

    private static (CachingIngestServiceTokenProvider Provider, FakeExchange Iam, S4Clock Clock) Build()
    {
        var clock = new S4Clock(T0);
        var iam = new FakeExchange(clock);
        return (new CachingIngestServiceTokenProvider(iam, clock), iam, clock);
    }

    private static IngestServiceTokenResult Failure(IngestServiceTokenFailure kind) => IngestServiceTokenResult.Failed(kind);

    private static int CachedCount(CachingIngestServiceTokenProvider provider)
        => ((ConcurrentDictionary<string, IngestServiceToken>)typeof(CachingIngestServiceTokenProvider)
            .GetField("_tokens", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(provider)!).Count;

    // ── Cache ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheSameOrganization_ReusesItsToken()
    {
        var (provider, iam, _) = Build();

        var first = await provider.GetAsync(S4.OrgA);
        var second = await provider.GetAsync(S4.OrgA);

        second.Token.Should().BeSameAs(first.Token);
        iam.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task OneOrganizationsToken_NeverReachesAnother()
    {
        var (provider, iam, _) = Build();

        var a = await provider.GetAsync(S4.OrgA);
        var b = await provider.GetAsync(S4.OrgB);

        b.Token.Should().NotBeSameAs(a.Token);
        a.Token!.OrganizationId.Should().Be(S4.OrgA);
        b.Token!.OrganizationId.Should().Be(S4.OrgB);
        iam.Calls.Should().Equal(S4.OrgA, S4.OrgB);
    }

    [Fact]
    public async Task ATokenIssuedForAnotherOrganization_IsNeverFiledOrReturned()
    {
        var (provider, iam, clock) = Build();
        iam.Next = _ => IngestServiceTokenResult.Acquired(new IngestServiceToken(S4.Jws(), S4.OrgB, clock.GetUtcNow().AddSeconds(300)));

        var result = await provider.GetAsync(S4.OrgA);

        result.Failure.Should().Be(IngestServiceTokenFailure.MalformedResponse);
        CachedCount(provider).Should().Be(0);
    }

    [Theory]
    [InlineData(269, true)]    // 31 s remain → reused
    [InlineData(270, false)]   // exactly 30 s remain → never returned
    [InlineData(271, false)]   // 29 s remain
    [InlineData(300, false)]   // expired
    [InlineData(400, false)]   // long expired
    public async Task TheThirtySecondFloor_DecidesReuse(int secondsLater, bool reused)
    {
        var (provider, iam, clock) = Build();
        var first = await provider.GetAsync(S4.OrgA);

        clock.Advance(TimeSpan.FromSeconds(secondsLater));
        var second = await provider.GetAsync(S4.OrgA);

        if (reused)
        {
            second.Token.Should().BeSameAs(first.Token);
            iam.Calls.Should().HaveCount(1);
        }
        else
        {
            second.Token.Should().NotBeSameAs(first.Token);
            (second.Token!.ExpiresAt - clock.GetUtcNow()).Should().BeGreaterThan(CachingIngestServiceTokenProvider.RefreshFloor);
            iam.Calls.Should().HaveCount(2);
        }
    }

    [Fact]
    public async Task ExpiredEntries_AreRemoved_NotRetained()
    {
        var (provider, _, clock) = Build();
        await provider.GetAsync(S4.OrgA);
        await provider.GetAsync(S4.OrgB);
        CachedCount(provider).Should().Be(2);

        clock.Advance(TimeSpan.FromSeconds(290));
        await provider.GetAsync(S4.OrgC); // a new acquisition sweeps the expired entries

        CachedCount(provider).Should().Be(1);
    }

    [Fact]
    public async Task AFailedAcquisition_IsNeverCachedAsAToken()
    {
        var (provider, iam, _) = Build();
        iam.Next = _ => Failure(IngestServiceTokenFailure.Unavailable);

        (await provider.GetAsync(S4.OrgA)).Failure.Should().Be(IngestServiceTokenFailure.Unavailable);
        CachedCount(provider).Should().Be(0);

        iam.Next = null;
        (await provider.GetAsync(S4.OrgA)).Succeeded.Should().BeTrue();
        iam.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task AThrowingExchange_IsAFailure_NeverAToken()
    {
        var (provider, iam, _) = Build();
        iam.Next = _ => throw new InvalidOperationException(S4.BodyCanary);

        var result = await provider.GetAsync(S4.OrgA);

        result.Succeeded.Should().BeFalse();
        result.ToString().Should().NotContain(S4.BodyCanary);
        CachedCount(provider).Should().Be(0);
    }

    [Fact]
    public async Task ANewProvider_HasNoPriorToken()
    {
        var (provider, iam, clock) = Build();
        await provider.GetAsync(S4.OrgA);

        var restarted = new CachingIngestServiceTokenProvider(iam, clock);
        await restarted.GetAsync(S4.OrgA);

        iam.Calls.Should().HaveCount(2);
    }

    [Theory]
    [InlineData("5B1D4A8E-2F6C-4D3A-9E7B-1C2D3E4F5A6B")]
    [InlineData("{5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b}")]
    [InlineData("5b1d4a8e2f6c4d3a9e7b1c2d3e4f5a6b")]
    public async Task ANonCanonicalOrganization_NeverReachesTheExchange(string organizationId)
    {
        var (provider, iam, _) = Build();

        (await provider.GetAsync(organizationId)).Failure.Should().Be(IngestServiceTokenFailure.NonCanonicalOrganization);
        iam.Calls.Should().BeEmpty();
    }

    // ── Single flight ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ConcurrentCallersForOneOrganization_ShareOneAcquisition()
    {
        var (provider, iam, _) = Build();
        iam.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var callers = Enumerable.Range(0, 16).Select(_ => provider.GetAsync(S4.OrgA)).ToArray();
        await Task.Delay(100);
        iam.Gate.SetResult();
        var results = await Task.WhenAll(callers).WaitAsync(Wait);

        iam.Calls.Should().ContainSingle();
        results.Select(r => r.Token).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task OneWaiterCancelling_DoesNotCancelTheOthers()
    {
        var (provider, iam, _) = Build();
        iam.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var impatient = new CancellationTokenSource();

        var quitter = provider.GetAsync(S4.OrgA, impatient.Token);
        var patient = provider.GetAsync(S4.OrgA);
        impatient.Cancel();

        await FluentActions.Awaiting(() => quitter).Should().ThrowAsync<OperationCanceledException>();
        iam.Gate.SetResult();
        (await patient.WaitAsync(Wait)).Succeeded.Should().BeTrue();
        iam.Calls.Should().ContainSingle();
    }

    // ── Credential back-off (D2) ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IngestServiceTokenFailure.CredentialsRejected)]
    [InlineData(IngestServiceTokenFailure.Forbidden)]
    public async Task ACredentialFailure_StartsAProcessWideBackoff(IngestServiceTokenFailure kind)
    {
        var (provider, iam, clock) = Build();
        iam.Next = _ => Failure(kind);

        (await provider.GetAsync(S4.OrgA)).Failure.Should().Be(kind);
        iam.Next = null;

        clock.Advance(TimeSpan.FromSeconds(59));
        (await provider.GetAsync(S4.OrgB)).Failure.Should().Be(IngestServiceTokenFailure.CredentialBackoff);
        (await provider.GetAsync(S4.OrgC)).Failure.Should().Be(IngestServiceTokenFailure.CredentialBackoff);
        (await provider.GetAsync(S4.OrgA)).Failure.Should().Be(IngestServiceTokenFailure.CredentialBackoff);
        iam.Calls.Should().ContainSingle("no credential request is sent during the back-off");

        clock.Advance(TimeSpan.FromSeconds(1));
        (await provider.GetAsync(S4.OrgB)).Succeeded.Should().BeTrue();
        iam.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task DuringBackoff_AValidCachedToken_IsStillServed_UntilTheFloor()
    {
        var (provider, iam, clock) = Build();
        var cached = await provider.GetAsync(S4.OrgC);           // token for C expires at T0+300

        clock.Advance(TimeSpan.FromSeconds(250));
        iam.Next = _ => Failure(IngestServiceTokenFailure.CredentialsRejected);
        await provider.GetAsync(S4.OrgA);                         // back-off until T0+310

        (await provider.GetAsync(S4.OrgC)).Token.Should().BeSameAs(cached.Token, "50 s remain");

        clock.Advance(TimeSpan.FromSeconds(20));                  // 30 s remain: at the floor
        (await provider.GetAsync(S4.OrgC)).Failure.Should().Be(IngestServiceTokenFailure.CredentialBackoff);
        iam.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task AtTheBackoffBoundary_OnlyOneCredentialProbeRuns_AcrossTheProcess()
    {
        var (provider, iam, clock) = Build();
        iam.Next = _ => Failure(IngestServiceTokenFailure.CredentialsRejected);
        await provider.GetAsync(S4.OrgA);
        clock.Advance(TimeSpan.FromSeconds(61));

        iam.Next = null;
        iam.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var orgs = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid().ToString("D")).ToArray();
        var callers = orgs.Select(o => provider.GetAsync(o)).ToArray();
        await Task.Delay(200);
        iam.Gate.SetResult();
        var results = await Task.WhenAll(callers).WaitAsync(Wait);

        iam.Calls.Should().HaveCount(2, "the original failure plus exactly ONE re-probe");
        results.Count(r => r.Succeeded).Should().Be(1);
        results.Where(r => !r.Succeeded).Should().OnlyContain(r => r.Failure == IngestServiceTokenFailure.CredentialBackoff);

        // The successful probe released the gate: other organizations acquire normally again.
        iam.Gate = null;
        var later = await Task.WhenAll(orgs.Take(3).Select(o => provider.GetAsync(o))).WaitAsync(Wait);
        later.Should().OnlyContain(r => r.Succeeded);
    }

    [Fact]
    public async Task AFailedReprobe_StartsANewWindow()
    {
        var (provider, iam, clock) = Build();
        iam.Next = _ => Failure(IngestServiceTokenFailure.CredentialsRejected);
        await provider.GetAsync(S4.OrgA);

        clock.Advance(TimeSpan.FromSeconds(61));
        (await provider.GetAsync(S4.OrgB)).Failure.Should().Be(IngestServiceTokenFailure.CredentialsRejected);

        clock.Advance(TimeSpan.FromSeconds(30));
        iam.Next = null;
        (await provider.GetAsync(S4.OrgC)).Failure.Should().Be(IngestServiceTokenFailure.CredentialBackoff);
        iam.Calls.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(IngestServiceTokenFailure.RateLimited)]
    [InlineData(IngestServiceTokenFailure.Unavailable)]
    [InlineData(IngestServiceTokenFailure.Transport)]
    [InlineData(IngestServiceTokenFailure.Timeout)]
    [InlineData(IngestServiceTokenFailure.BadRequest)]
    [InlineData(IngestServiceTokenFailure.NotFound)]
    public async Task NonCredentialFailures_DoNotStartTheBackoff(IngestServiceTokenFailure kind)
    {
        var (provider, iam, _) = Build();
        iam.Next = _ => Failure(kind);
        await provider.GetAsync(S4.OrgA);

        iam.Next = null;
        (await provider.GetAsync(S4.OrgB)).Succeeded.Should().BeTrue();
        iam.Calls.Should().HaveCount(2);
    }

    [Fact]
    public void TheFrozenConstants()
    {
        CachingIngestServiceTokenProvider.RefreshFloor.Should().Be(TimeSpan.FromSeconds(30));
        CachingIngestServiceTokenProvider.CredentialBackoff.Should().Be(TimeSpan.FromSeconds(60));
    }
}
