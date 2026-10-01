using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O2b — AN OPERATION BUDGET BOUNDS WORK ALREADY IN FLIGHT, not only work not yet started.
///
/// O1 checks its 10-minute model budget BETWEEN pages and discovery had no budget at all, so a source that
/// answered slowly — or an ingest that stopped answering — could run either operation far past the time it was
/// given: the check simply never came round again. Both budgets are now TOKENS as well as checks, linked to the
/// caller's, so every exchange underneath is bounded by min(its category deadline, what is left of the budget).
///
/// WHOSE TOKEN FIRED DECIDES WHAT IT MEANS, and these tests separate the three cases that look identical in a
/// stack trace: the caller went away (propagates), Orqentra's own budget ended (partial, with fixed text, no
/// source blamed) and one exchange timed out (that call failed, the operation continues).
///
/// Every test is wrapped in a safety window that FAILS rather than letting the suite hang, because the
/// regression these guard against is precisely "it never comes back".
/// </summary>
public sealed class OdooOperationBudgetTests
{
    private const string OrgId = "0f2b0000-0000-4000-8000-00000000000b";
    private static readonly Guid ConnectorId = Guid.Parse("0f2b0000-0000-4000-8000-0000000000c1");
    private static readonly TimeSpan SafetyWindow = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The production sentence for a catalog constant. O2c's failure catalog is INTERNAL to `OrqentraApi`, so
    /// this reads the real constant by reflection rather than asking production to be public or pasting a copy
    /// here that could drift.
    /// </summary>
    private static string Msg(string constantName) => OdooInternals.Message(constantName);


    // ── DISCOVERY: the operation budget ───────────────────────────────────────

    [Fact]
    public async Task AWalkThatOutlastsItsBudget_IsPartial_AndOmitsTheModelsItNeverAttempted()
    {
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) };
        var snapshots = new InMemoryOdooDiscoveryRepository();

        var snapshot = await WithinWindow(() => RunDiscoveryAsync(
            client, snapshots, TimeSpan.FromMilliseconds(400)));

        snapshot.Status.Should().Be("partial");
        snapshot.Error.Should().Be(OdooTransportMessages.DiscoveryBudgetExhausted);

        var models = snapshot.SyncPlan!.Domains.SelectMany(d => d.Models).ToList();
        models.Should().NotBeEmpty("what the walk did read is real and is kept");
        models.Should().HaveCount(client.Calls,
            "a model that was never attempted is OMITTED, never recorded as unavailable");
        models.Should().OnlyContain(m => m.Available && m.Accessible,
            "the budget is Orqentra's own limit and must never be reported as a source refusal");
    }

    [Fact]
    public async Task NoModelIsStartedAfterTheBudgetHasGone()
    {
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) };

        await WithinWindow(() => RunDiscoveryAsync(
            client, new InMemoryOdooDiscoveryRepository(), TimeSpan.FromMilliseconds(400)));

        var before = client.Calls;
        await Task.Delay(300);
        client.Calls.Should().Be(before, "the walk stopped; nothing is still dialling out");
        client.Calls.Should().BeLessThan(46, "the full catalogue cannot have been walked inside the budget");
    }

    [Fact]
    public async Task ASingleSlowModel_IsEndedByWhatIsLeftOfTheBudget_NotAllowedToRunOn()
    {
        // ONE model that answers far slower than the whole budget. The per-call deadline is not what bounds
        // this — the remaining budget is — which is the clamp min(category deadline, remaining budget).
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromSeconds(8) };

        var started = System.Diagnostics.Stopwatch.StartNew();
        var snapshot = await WithinWindow(() => RunDiscoveryAsync(
            client, new InMemoryOdooDiscoveryRepository(), TimeSpan.FromMilliseconds(300)));
        started.Stop();

        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(4),
            "the model's call had to end when the budget did, not when the model felt like answering");
        snapshot.Status.Should().Be("partial");
        client.Calls.Should().Be(0, "no model completed, so none is recorded at all");
    }

    [Fact]
    public async Task ABudgetedWalk_IsStillPersisted()
    {
        var snapshots = new InMemoryOdooDiscoveryRepository();

        await WithinWindow(() => RunDiscoveryAsync(
            new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) },
            snapshots, TimeSpan.FromMilliseconds(400)));

        // The database write keeps the CALLER's token, so the budget cannot throw the walk away.
        var stored = await snapshots.GetLatestSnapshotAsync(OrgId, ConnectorId);
        stored.Should().NotBeNull();
        stored!.Status.Should().Be("partial");
    }

    [Fact]
    public async Task AWalkThatFinishesInsideItsBudget_IsStillASuccess()
    {
        var snapshot = await WithinWindow(() => RunDiscoveryAsync(
            new PacedDiscoveryClient(), new InMemoryOdooDiscoveryRepository(), TimeSpan.FromMinutes(5)));

        snapshot.Status.Should().Be("success");
        snapshot.Error.Should().BeNull();
    }

    [Fact]
    public async Task ACallerWhoGoesAway_IsNotADiscoveryOutcome_AndPersistsNothing()
    {
        var client = new PacedDiscoveryClient { PerModel = TimeSpan.FromMilliseconds(40) };
        var snapshots = new InMemoryOdooDiscoveryRepository();
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var act = async () => await RunDiscoveryAsync(
            client, snapshots, TimeSpan.FromMinutes(5), caller.Token);

        await WithinWindow(async () =>
        {
            await act.Should().ThrowAsync<OperationCanceledException>(
                "a cancelled caller gets no snapshot at all — partial would be a claim about Odoo");
            return 0;
        });

        // The BUDGET persists what it read; a CANCELLED CALLER does not. The two must not be conflated.
        var stored = await snapshots.GetLatestSnapshotAsync(OrgId, ConnectorId);
        stored.Should().BeNull("nobody asked for this walk any more, so nothing of it is written");
    }

    // ── SYNC: the model budget, extended over work in flight ──────────────────

    [Fact]
    public async Task AStalledProbe_CannotOutliveTheModelBudget()
    {
        var source = new StallingSource { StallFrom = 1 };
        var rig = new BudgetRig { Source = source, ModelBudget = TimeSpan.FromMilliseconds(300) };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle()
            .Which.Status.Should().Be("failed", "nothing could be read, so the model made no progress");
        outcome.Warnings.Should().Contain(w => w.Contains("time budget"));
    }

    [Fact]
    public async Task AStalledPageRead_EndsTheModelAsPartialSuccess_NotAsASourceFailure()
    {
        // The probe answers; the first page then never does.
        var source = new StallingSource { StallFrom = 2 };
        var rig = new BudgetRig { Source = source, ModelBudget = TimeSpan.FromMilliseconds(300) };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");
        outcome.Warnings.Should().Contain(w => w.Contains("time budget"));
    }

    [Fact]
    public async Task AStalledIngestDispatch_CannotOutliveTheModelBudget()
    {
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig
        {
            Source      = source,
            ModelBudget = TimeSpan.FromMilliseconds(400),
            // A dispatch deadline far longer than the budget: only the budget can end this run.
            DispatchDeadline = TimeSpan.FromMinutes(5),
            IngestStalls = true,
        };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");
        outcome.TotalDispatched.Should().Be(0);

        // AMBIGUOUS DELIVERY IS NEVER MARKED FAILED: the claim stays owned for lease recovery.
        var claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        claim.Should().Be(OdooClaimState.Claimed);
    }

    [Fact]
    public async Task ADispatchThatTimesOutOnItsOwn_LeavesTheClaimOwned_BecauseDeliveryIsAmBiguous()
    {
        // A DEADLINE MEANS NO ANSWER ARRIVED, NOT THAT NOTHING WAS DELIVERED. Ingest answers 202 once it has
        // enqueued, so a slow answer and a lost one look identical from here; downstream suppression is a
        // one-hour Redis window, not an exactly-once guarantee. O1a's rule therefore applies: a fenced claim is
        // never marked on a guess.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig
        {
            Source       = source,
            ModelBudget  = TimeSpan.FromMinutes(10),
            DispatchDeadline = TimeSpan.FromMilliseconds(200),
            IngestStalls = true,
        };

        var outcome = await WithinWindow(() => rig.RunAsync());

        var model = outcome.Models.Should().ContainSingle().Subject;
        model.FailedRecords.Should().Be(1, "it is not confirmed delivered, so it is not counted as dispatched");
        model.Status.Should().Be("failed");

        var claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        claim.Should().Be(OdooClaimState.Claimed,
            "nothing is written for an ambiguous dispatch: status stays 'claimed' and the token stays ours, so " +
            "only the 15-minute lease can release it — marking it failed would invite an immediate replay");
    }

    /// <summary>
    /// THE CLASSIFICATION MATRIX, IN PERSISTED TERMS.
    ///
    /// There are exactly two outcomes for the claim row, and both are writes the fence performs — or does not:
    ///
    ///   * MARKED FAILED — the fenced update sets <c>status = 'failed'</c>, <c>dispatch_failed_at = NOW()</c>
    ///     and <c>claim_token = NULL</c>. A failed row is reclaimable IMMEDIATELY (O1a's reclaim rule admits
    ///     <c>status = 'failed'</c> without waiting for any lease), so the very next run may send it again.
    ///     That is a statement that the record was never delivered.
    ///
    ///   * LEFT CLAIMED — nothing is written at all. <c>status</c> stays <c>'claimed'</c>, the claim token
    ///     stays this worker's, <c>claimed_at</c> is untouched, and the row becomes reclaimable only once the
    ///     15-minute lease has passed on the database clock.
    ///
    /// So "marked failed" is the aggressive outcome, not the safe one, and it needs AFFIRMATIVE evidence that
    /// no request byte was written. These cases pin exactly where that line is — and where it is not.
    /// </summary>
    [Theory]
    // PROOF: a code that cannot occur once a connection exists, carried as the DIRECT inner exception.
    [InlineData("ConnectionError+ConnectionRefused",    true)]
    [InlineData("ConnectionError+AddressNotAvailable",  true)]
    [InlineData("NameResolutionError",                  true)]
    // NOT PROOF: every one of these can follow a request that was already written. HostUnreachable and
    // NetworkUnreachable are ICMP-derived and the socket API permits them on a send over a connected socket,
    // so they were removed from the whitelist during review.
    [InlineData("ConnectionError+HostUnreachable",      false)]
    [InlineData("ConnectionError+NetworkUnreachable",   false)]
    [InlineData("ConnectionError+ConnectionReset",      false)]
    [InlineData("ConnectionError+TimedOut",             false)]
    [InlineData("ConnectionError+nested",               false)]
    [InlineData("ConnectionError+noInner",              false)]
    [InlineData("ConnectionError+ioOnly",               false)]
    [InlineData("SecureConnectionError",                false)]
    [InlineData("ProxyTunnelError",                     false)]
    [InlineData("Unknown+reset",                        false)]
    [InlineData("HttpProtocolError",                    false)]
    public async Task OnlyAnImpossibleDelivery_MarksTheRecordFailed(string shape, bool markedFailed)
    {
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig { Source = source, IngestThrows = () => Failure(shape) };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.FailedRecords.Should().Be(1,
            "the record is COUNTED as failed either way — what differs is what the claim row says");

        var claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        claim.Should().Be(markedFailed ? OdooClaimState.Failed : OdooClaimState.Claimed,
            markedFailed
                ? "delivery was impossible, so status='failed' and the token is cleared for an immediate retry"
                : "delivery may have happened, so nothing is written and the lease decides when it retries");
    }

    /// <summary>The exception shapes .NET raises, built exactly as it builds them.</summary>
    private static Exception Failure(string shape) => shape switch
    {
        "ConnectionError+ConnectionRefused"   => Connect(SocketError.ConnectionRefused),
        "ConnectionError+HostUnreachable"     => Connect(SocketError.HostUnreachable),
        "ConnectionError+NetworkUnreachable"  => Connect(SocketError.NetworkUnreachable),
        "ConnectionError+AddressNotAvailable" => Connect(SocketError.AddressNotAvailable),
        "ConnectionError+ConnectionReset"     => Connect(SocketError.ConnectionReset),
        "ConnectionError+TimedOut"            => Connect(SocketError.TimedOut),

        // The POST-SEND shape: the socket error is real but buried under the stream's IOException.
        "ConnectionError+nested" => new HttpRequestException(
            HttpRequestError.ConnectionError, "lost",
            new IOException("stream", new SocketException((int)SocketError.ConnectionRefused))),

        "ConnectionError+noInner" => new HttpRequestException(HttpRequestError.ConnectionError, "no inner"),
        "ConnectionError+ioOnly"  => new HttpRequestException(
            HttpRequestError.ConnectionError, "io", new IOException("stream")),

        "NameResolutionError"   => new HttpRequestException(
            HttpRequestError.NameResolutionError, "dns",
            new SocketException((int)SocketError.HostNotFound)),

        "SecureConnectionError" => new HttpRequestException(
            HttpRequestError.SecureConnectionError, "tls", new IOException("handshake")),
        "ProxyTunnelError"      => new HttpRequestException(HttpRequestError.ProxyTunnelError, "tunnel"),
        "HttpProtocolError"     => new HttpRequestException(HttpRequestError.HttpProtocolError, "h2"),

        "Unknown+reset" => new HttpRequestException(
            HttpRequestError.Unknown, "reset",
            new IOException("stream", new SocketException((int)SocketError.ConnectionReset))),

        _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "unknown shape"),
    };

    private static HttpRequestException Connect(SocketError code) =>
        new(HttpRequestError.ConnectionError, "connect", new SocketException((int)code));

    /// <summary>
    /// THE HTTP ANSWER IS A VERDICT ONLY WHEN IT IS 202.
    ///
    /// Ingest answers 202 Accepted only after its Kafka send has resolved, so that one status acknowledges an
    /// enqueue. Nothing else does. A 4xx is not proof of rejection-before-enqueue and a 5xx is not proof of a
    /// failed enqueue: the configured address may traverse a gateway that synthesises the status, and ingest
    /// has no try/catch around its producer, so a rejected send becomes a 500 without proving the broker
    /// refused the batch. Every non-202 therefore writes NOTHING to the claim row.
    /// </summary>
    [Theory]
    // other 2xx — a different contract, or an intermediary's answer
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(204)]
    // redirects are never followed (O2a), so a 3xx simply arrives as a status
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    // 4xx: an endpoint refused SOMETHING; which endpoint, and before or after the enqueue, is unknown
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(405)]
    // 409 is excluded since H1c-F3: it is the ingest fence refusal (definitely not sent), pinned in EventTypeFencePropagationTests.
    [InlineData(422)]
    [InlineData(429)]
    // 5xx: ingest's own producer failure looks exactly like a gateway's
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    // anything a future contract or an intermediary invents
    [InlineData(599)]
    public async Task AnyStatusOtherThan202_WritesNothingToTheClaimRow(int status)
    {
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig { Source = source, IngestStatus = (HttpStatusCode)status };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.TotalDispatched.Should().Be(0, "only 202 acknowledges an enqueue");
        outcome.Models.Should().ContainSingle().Which.FailedRecords.Should().Be(1);

        var key = rig.KeyFor(1);
        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;

        rig.History.Marks.Should().BeEmpty(
            "no fenced write happens at all, so claimed_at and dispatch_failed_at are untouched");
        rig.History.GetKeyStatus(key).Should().Be("claimed");
        rig.History.GetClaimToken(key).Should().Be(attempt.CandidateToken,
            "the row still belongs to this worker until its lease expires");
    }

    [Fact]
    public async Task Exactly202_MarksTheRecordDispatched()
    {
        // The positive half of the same rule, asserted through the fenced write rather than through a boolean
        // on the transport: a 200 must NOT be able to satisfy this test.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig { Source = source, IngestStatus = HttpStatusCode.Accepted };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.TotalDispatched.Should().Be(1);
        var key = rig.KeyFor(1);
        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;

        rig.History.Marks.Should().ContainSingle().Which.Should().Be(
            (key, attempt.CandidateToken, "dispatched", true),
            "the dispatched transition is the fenced write with the owned token");
        rig.History.GetKeyStatus(key).Should().Be("dispatched");
        rig.History.GetClaimToken(key).Should().BeNull("a terminal row belongs to nobody");
    }

    // ── the same boundary, against the real runtime rather than a constructed exception ──

    [Fact]
    public async Task AgainstTheRealRuntime_NothingListening_MarksTheRecordFailed()
    {
        // No fake handler anywhere: a real SocketsHttpHandler dials a loopback port nothing is listening on,
        // and whatever .NET raises for that is what the classification has to survive.
        //
        // NO FREE-PORT RACE. An ephemeral port that was bound and released could in principle be taken by
        // another process between the two steps, so an unexpected SUCCESS is retried on a fresh port rather
        // than failing the run; only a claim state that contradicts the classification fails the test.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        OdooClaimState claim = OdooClaimState.Absent;
        var attempts = 0;
        for (; attempts < 5; attempts++)
        {
            var rig = new BudgetRig
            {
                Source = source,
                RealIngestBaseUrl = $"http://127.0.0.1:{ClosedLoopbackPort()}",
            };

            var outcome = await WithinWindow(() => rig.RunAsync());
            claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));

            // Somebody else had taken the port and answered: not this test's subject, so try another.
            if (outcome.TotalDispatched > 0) continue;

            outcome.Models.Should().ContainSingle().Which.FailedRecords.Should().Be(1);
            break;
        }

        attempts.Should().BeLessThan(5, "a loopback port that nothing listens on must be obtainable");
        claim.Should().Be(OdooClaimState.Failed,
            "the connect attempt itself was refused, so the row is marked failed and reclaimable at once");
    }

    [Theory]
    [InlineData(true)]   // RST
    [InlineData(false)]  // FIN
    public async Task AgainstTheRealRuntime_APeerThatReadsTheRequestThenDropsIt_LeavesTheRowClaimed(bool reset)
    {
        // The peer RECEIVES the whole request and only then drops the connection: ingest could have enqueued
        // it. Whatever .NET reports for that, the claim must stay owned.
        using var peer = new RequestSwallowingPeer(reset);
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        var rig = new BudgetRig { Source = source, RealIngestBaseUrl = $"http://127.0.0.1:{peer.Port}" };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.FailedRecords.Should().Be(1);
        peer.BytesReceived.Should().BeGreaterThan(0, "the request reached the peer before it was dropped");

        var claim = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        claim.Should().Be(OdooClaimState.Claimed,
            "delivery is ambiguous once the bytes have left, so nothing is written and the lease decides");
    }

    /// <summary>A loopback port with nothing listening on it.</summary>
    private static int ClosedLoopbackPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public async Task ABudgetThatExpiresBeforeADispatchStarts_MarksThatRecordFailed_SoItRetriesAtOnce()
    {
        // Row 1 is dispatched while the budget quietly runs out; row 2 is therefore reached with the budget
        // already gone and is never sent at all. A record nobody tried to send must not hold its claim.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));
        source.Put("sale.order", 2, StatefulOdooSource.Utc("2030-01-01 09:00:01"));

        var rig = new BudgetRig
        {
            Source      = source,
            ModelBudget = TimeSpan.FromMilliseconds(250),
            // The first dispatch deliberately ignores the token and outlives the budget; the second is never
            // started, because the budget has gone by the time it is reached.
            SlowFirstDispatch = TimeSpan.FromMilliseconds(600),
        };

        var outcome = await WithinWindow(() => rig.RunAsync());

        outcome.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");

        var dispatched = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(1));
        var unstarted  = await rig.History.GetSyncedRecordClaimStateAsync(OrgId, ConnectorId, rig.KeyFor(2));

        dispatched.Should().Be(OdooClaimState.Dispatched);
        unstarted.Should().Be(OdooClaimState.Failed,
            "nothing was sent for it: the same fenced write clears the token, so the next run claims it at once");
    }

    // ── BACKFILL: the same budget, over a republish ───────────────────────────

    [Fact]
    public async Task ABackfillDispatchThatStalls_CannotOutliveTheModelBudget()
    {
        var rig = new BackfillBudgetRig
        {
            ModelBudget  = TimeSpan.FromMilliseconds(400),
            DispatchDeadline = TimeSpan.FromMinutes(5),
            IngestStalls = true,
        };

        var result = await WithinWindow(() => rig.RunAsync());

        result.Status.Should().Be("partial_success");
        result.Models.Should().ContainSingle().Which.Status.Should().Be("partial_success");
        result.Warnings.Should().Contain(w => w.Contains("time budget"));
        result.TotalEventsRepublished.Should().Be(0);
    }

    [Fact]
    public async Task ABackfillDispatchThatTimesOutOnItsOwn_IsAFailedRecord_WithFixedText()
    {
        var rig = new BackfillBudgetRig
        {
            ModelBudget  = TimeSpan.FromMinutes(10),
            DispatchDeadline = TimeSpan.FromMilliseconds(200),
            IngestStalls = true,
        };

        var result = await WithinWindow(() => rig.RunAsync());

        var model = result.Models.Should().ContainSingle().Subject;
        model.FailedRecords.Should().Be(1);
        // O2c: a dispatch that times out is reported by the ONE neutral sentence for "no acknowledgement",
        // which names no internal service and does not claim the event was not delivered.
        model.Error.Should().Be(Msg("IngestNotAcknowledged"));
        model.Error.Should().NotContain("odoo.example.com").And.NotContain("ingest.invalid");
        model.Error.Should().NotContain("ingest").And.NotContain("Kafka");
    }

    // ── BACKFILL: the same acknowledgement, a different persisted model ───────

    /// <summary>
    /// Backfill dispatches WITHOUT a prior claim and only records one afterwards, so its success write is
    /// <c>RecordRepublishedAsync</c>: acquire a fresh claim, then mark it dispatched — a TERMINAL row that O1
    /// never reclaims. Writing that on an unproven delivery would be worse than sync's case, because terminal
    /// is final. Only 202 may do it; every other answer writes nothing and leaves the record republishable.
    /// </summary>
    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(204)]
    [InlineData(400)]
    // 409 is excluded since H1c-F3: it is the ingest fence refusal (definitely not sent), pinned in EventTypeFencePropagationTests.
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task ABackfillAnswerOtherThan202_RecordsNoRepublish(int status)
    {
        var rig = new BackfillBudgetRig { IngestStatus = (HttpStatusCode)status };

        var result = await WithinWindow(() => rig.RunAsync());

        result.TotalEventsRepublished.Should().Be(0, "only 202 says the event was enqueued");
        var model = result.Models.Should().ContainSingle().Subject;
        model.FailedRecords.Should().Be(1);
        model.Error.Should().Contain("did not acknowledge");

        rig.History.ClaimAttempts.Should().BeEmpty(
            "a republish that was never acknowledged claims nothing, so nothing can be marked terminal");
        rig.History.Marks.Should().BeEmpty();
    }

    [Fact]
    public async Task ABackfillAnswerOf202_RecordsTheRepublishAsDispatched()
    {
        var rig = new BackfillBudgetRig { IngestStatus = HttpStatusCode.Accepted };

        var result = await WithinWindow(() => rig.RunAsync());

        result.TotalEventsRepublished.Should().Be(1);
        result.Models.Should().ContainSingle().Which.FailedRecords.Should().Be(0);

        var attempt = rig.History.ClaimAttempts.Should().ContainSingle().Subject;
        rig.History.Marks.Should().ContainSingle().Which.Should().Be(
            (attempt.Key, attempt.CandidateToken, "dispatched", true),
            "the republish is recorded through the fenced terminal write, with the token it just acquired");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static async Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        IOdooApiClient client, IOdooDiscoveryRepository snapshots, TimeSpan budget,
        CancellationToken ct = default)
    {
        var secrets = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
        await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

        var executor = new OdooDiscoveryExecutor(
            secrets, new FixedClientFactory(client), snapshots,
            NullLogger<OdooDiscoveryExecutor>.Instance,
            OdooHttpDeadlines.Default with { DiscoveryOperation = budget });

        return await executor.ExecuteAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
            new OdooRuntimeConfiguration
            {
                Scope                 = OdooConfigurationScope.Generic,
                Url                   = "https://odoo.example.com",
                Database              = "db",
                Username              = "user",
                ApiMode               = OdooApiMode.XmlRpc,
                CredentialReference   = reference,
                ConfigurationRevision = 5,
            },
            default,
            TestEventTypeFences.One,
            ct);
    }

    /// <summary>Runs work that must END — the window FAILS the test instead of letting the suite hang.</summary>
    private static async Task<T> WithinWindow<T>(Func<Task<T>> work)
    {
        var task = work();
        var finished = await Task.WhenAny(task, Task.Delay(SafetyWindow));
        finished.Should().BeSameAs(task, "the operation must end at its own budget rather than hang");
        return await task;
    }

    /// <summary>One sync run with the budget, the deadlines and the ingest behaviour under test.</summary>
    private sealed class BudgetRig
    {
        public required IOdooApiClient Source { get; init; }
        public TimeSpan ModelBudget { get; init; } = TimeSpan.FromMinutes(10);
        // ITEM 11, O4. The per-dispatch bound belongs to the GENERIC dispatcher, so the rig carries a
        // plain TimeSpan. It used to borrow OdooHttpDeadlines.Ingest purely as a carrier; that member
        // is retired with the dead legacy client, and keeping it alive for a fixture would have been
        // test-only baggage masquerading as a production bound.
        public TimeSpan DispatchDeadline { get; init; } = ConnectorRawEventDispatcher.DispatchDeadline;
        public bool IngestStalls { get; init; }

        /// <summary>The exact exception the ingest transport raises, for the classification matrix.</summary>
        public Func<Exception>? IngestThrows { get; init; }

        /// <summary>When set, a REAL HttpClient dials this address — no fake handler in the path at all.</summary>
        public string? RealIngestBaseUrl { get; init; }

        /// <summary>The exact status the ingest boundary answers with, for the acknowledgement matrix.</summary>
        public HttpStatusCode? IngestStatus { get; init; }

        public TimeSpan? SlowFirstDispatch { get; init; }

        public InMemoryOdooSyncHistoryRepository History { get; } = new();

        public Task<MultiModelSyncOutcome> RunAsync(CancellationToken ct = default)
        {
            if (IngestThrows is { } thrower)
            {
                return Run(new ThrowingIngest(thrower));
            }

            if (RealIngestBaseUrl is not null)
            {
                return Run(new RealIngestClients(), RealIngestBaseUrl);
            }

            var ingest = new RecordingIngest();
            if (IngestStatus is { } status) ingest.StatusFor = _ => status;
            if (IngestStalls) ingest.DuringSend = (_, token) => Task.Delay(Timeout.Infinite, token);
            if (SlowFirstDispatch is { } slow)
            {
                var calls = 0;
                // Deliberately does NOT observe the token: this dispatch completes, and the budget expires
                // underneath it, which is the only way to reach the next record with the budget already gone.
                ingest.DuringSend = (_, _) =>
                    Interlocked.Increment(ref calls) == 1 ? Task.Delay(slow) : Task.CompletedTask;
            }

            return Run(ingest);

            Task<MultiModelSyncOutcome> Run(IHttpClientFactory clients, string ingestUrl = "http://ingest.invalid")
                // ITEM 11, O3c: the per-dispatch bound is the DISPATCHER's now, so the millisecond value
                // this rig drives is injected there instead of into the orchestrator. DispatchDeadline
                // remains the rig's way of naming it, exactly as the Backfill rig does since O3b.
                => new OdooModelSyncOrchestrator(
                    History, new FixedDiscovery(null),
                    OdooSyncDispatchHarness.Real(clients, ingestUrl, deadline: DispatchDeadline),
                    NullLogger<OdooModelSyncOrchestrator>.Instance, TimeProvider.System,
                    OdooScanLimits.Default with { ModelTimeBudget = ModelBudget })
                .RunAsync(Guid.NewGuid(), ConnectorId, OrgId, Source, 7, "fixture-key", "db",
                    null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, ct);
        }

        public string KeyFor(int id) => OdooBudgetKeys.For(OrgId, ConnectorId, Source, id);
    }

    /// <summary>One force_republish backfill of a single record, with the budget and deadlines under test.</summary>
    private sealed class BackfillBudgetRig
    {
        public TimeSpan ModelBudget { get; init; } = TimeSpan.FromMinutes(10);
        // ITEM 11, O4. The per-dispatch bound belongs to the GENERIC dispatcher, so the rig carries a
        // plain TimeSpan. It used to borrow OdooHttpDeadlines.Ingest purely as a carrier; that member
        // is retired with the dead legacy client, and keeping it alive for a fixture would have been
        // test-only baggage masquerading as a production bound.
        public TimeSpan DispatchDeadline { get; init; } = ConnectorRawEventDispatcher.DispatchDeadline;
        public bool IngestStalls { get; init; }

        /// <summary>The exact status the ingest boundary answers with, for the acknowledgement matrix.</summary>
        public HttpStatusCode? IngestStatus { get; init; }

        /// <summary>The claim store, so a test can assert what the republish did — or did not — write.</summary>
        public InMemoryOdooSyncHistoryRepository History { get; } = new();

        public async Task<OdooBackfillResult> RunAsync()
        {
            var source = new StatefulOdooSource();
            source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

            var secrets = new InMemorySecretStore();
            var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
            await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

            var ingest = new RecordingIngest();
            if (IngestStatus is { } status) ingest.StatusFor = _ => status;
            if (IngestStalls) ingest.DuringSend = (_, token) => Task.Delay(Timeout.Infinite, token);

            var executor = new OdooBackfillExecutor(
                secrets, new FixedClientFactory(source), History,
                new InMemoryEventRepository(),
                // ITEM 11, O3b. The ingest deadline moved OUT of this executor: the generic dispatcher owns
                // it now, so the budget rig drives it there instead of through an Odoo deadline record. The
                // model budget still clamps the call, so the effective bound is unchanged.
                OdooBackfillDispatchHarness.Real(ingest, deadline: DispatchDeadline),
                NullLogger<OdooBackfillExecutor>.Instance, TimeProvider.System,
                OdooScanLimits.Default with { ModelTimeBudget = ModelBudget });

            return await executor.ExecuteAsync(
                ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
                new OdooRuntimeConfiguration
                {
                    Scope                 = OdooConfigurationScope.Generic,
                    Url                   = "https://odoo.example.com",
                    Database              = "db",
                    Username              = "user",
                    ApiMode               = OdooApiMode.XmlRpc,
                    CredentialReference   = reference,
                    ConfigurationRevision = 5,
                },
                new OdooBackfillExecution
                {
                    Mode   = ConnectorBackfillMode.ForceRepublish,
                    DryRun = false,
                    Plan   = new OdooBackfillPlan
                    {
                        Models   = ["sale.order"],
                        Warnings = [],
                        AvailableFieldsByModel =
                            new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                    },
                }, TestEventTypeFences.One);
        }
    }
}

/// <summary>Raises one exact transport exception, so the classification is tested against a known shape.</summary>
file sealed class ThrowingIngest(Func<Exception> fault) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(new Handler(fault));

    private sealed class Handler(Func<Exception> fault) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
            => throw fault();
    }
}

/// <summary>
/// The production client shape with NO fake handler: whatever .NET itself raises for a real socket is what
/// the classification has to live with.
/// </summary>
file sealed class RealIngestClients : IHttpClientFactory
{
    public HttpClient CreateClient(string name) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
}

/// <summary>
/// A peer that READS THE WHOLE REQUEST and only then drops the connection — the shape where ingest may
/// already have enqueued the event.
/// </summary>
file sealed class RequestSwallowingPeer : IDisposable
{
    private readonly TcpListener _listener;
    private int _bytes;

    public RequestSwallowingPeer(bool reset)
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _ = Task.Run(async () =>
        {
            try
            {
                using var socket = await _listener.AcceptSocketAsync();
                var buffer = new byte[16 * 1024];
                var total = 0;
                // Read until the request stops arriving: headers and the whole JSON body.
                while (true)
                {
                    using var idle = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    int read;
                    try { read = await socket.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, idle.Token); }
                    catch (OperationCanceledException) { break; }
                    if (read == 0) break;
                    total += read;
                }
                Interlocked.Exchange(ref _bytes, total);
                if (reset) socket.LingerState = new LingerOption(true, 0);
                socket.Close();
            }
            catch (Exception) { /* the listener was disposed */ }
        });
    }

    public int Port { get; }

    public int BytesReceived => Volatile.Read(ref _bytes);

    public void Dispose() => _listener.Stop();
}

/// <summary>The idempotency key the orchestrator computes, recomputed the same way for assertions.</summary>
file static class OdooBudgetKeys
{
    public static string For(string organizationId, Guid connectorId, IOdooApiClient source, int id)
    {
        var stateful = (StatefulOdooSource)source;
        OdooAdapterRegistry.TryGet("sale.order", out var adapter);
        var mapped = adapter!.MapRecord(stateful.Get("sale.order", id), connectorId.ToString(), organizationId, null, null)!;
        var input = $"{organizationId}:{connectorId}:odoo:sale.order:{mapped.RecordId}:{mapped.EventType}:{mapped.WriteDate}";
        return Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(input)))
            .ToLowerInvariant();
    }
}

/// <summary>
/// A source that answers the first <c>StallFrom - 1</c> reads and then never answers again — the shape a slow
/// Odoo instance takes once it stops making progress.
/// </summary>
file sealed class StallingSource : IOdooApiClient
{
    private int _calls;

    /// <summary>The 1-based call number from which every read stalls until its token says otherwise.</summary>
    public required int StallFrom { get; init; }

    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo(null, null, null));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => throw new NotSupportedException("this source is only used for sync");

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
        => throw new NotSupportedException("paged sync never calls this");

    public async Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
    {
        var call = Interlocked.Increment(ref _calls);
        if (call >= StallFrom)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }

        // The probe: one row, so the window has a cutoff and the scan proceeds to a page.
        return new OdooFetchRecordsResult(true,
        [
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = 1,
                ["write_date"] = "2030-01-01 09:00:00",
            },
        ], null);
    }
}

/// <summary>Discovers every model, taking <see cref="PerModel"/> over each one, and counts what it was asked.</summary>
file sealed class PacedDiscoveryClient : IOdooApiClient
{
    private int _calls;

    public TimeSpan PerModel { get; init; } = TimeSpan.Zero;

    public int Calls => Volatile.Read(ref _calls);

    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 7, "17.0", null));

    public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("Europe/Beirut", "en_US", "Acme"));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

    public async Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
    {
        if (PerModel > TimeSpan.Zero) await Task.Delay(PerModel, ct);
        Interlocked.Increment(ref _calls);

        return new ModelDiscoveryInfo(model, true, true, new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "name", "state", "date_order", "partner_id", "amount_total", "email", "tz",
            "symbol", "code", "sequence", "move_type", "body", "res_model", "res_id",
            "message_type", "order_id", "product_id", "price_unit", "product_uom_qty",
            "expected_revenue", "stage_id",
        }, null);
    }

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
        => throw new NotSupportedException("discovery never fetches records");

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
        => throw new NotSupportedException("discovery never fetches records");
}
