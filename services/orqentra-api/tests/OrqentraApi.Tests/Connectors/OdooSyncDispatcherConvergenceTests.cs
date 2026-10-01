using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O3c — ODOO **SYNC** ON THE GENERIC RAW-EVENT DISPATCHER.
///
/// WHY SYNC IS THE HARDER CUTOVER, AND WHAT IS ACTUALLY AT RISK. Backfill (O3b) is DISPATCH-FIRST and
/// holds no prior claim, so its only question was "is this an acknowledgement". Sync is CLAIM-FIRST: by the
/// time the dispatcher is called this orchestrator already OWNS a fenced row in
/// <c>odoo_synced_records</c>, and the dispatch verdict decides among three very different fates for it —
/// close it terminally, RELEASE it for immediate retry, or RETAIN it for lease recovery. Two of those three
/// are unsafe if the verdict is misread, and they are unsafe in opposite directions.
///
/// THE TWO CLOSED PAIRS, AND WHY NEITHER MAY BE A SINGLE FIELD.
///
///   * <c>Accepted + Acknowledged</c> is the ONLY success. <c>Accepted</c> is the PRE-EXISTING ZERO value of
///     <see cref="ConnectorDispatchOutcome"/>, so <c>default(ConnectorDispatchResult)</c> reads as an
///     acceptance carrying a null message — and an acceptance here writes the one state O1's lease never
///     reclaims.
///   * <c>TransientFailed + DefinitelyNotSent</c> is the ONLY result-based release. Releasing makes a record
///     immediately re-dispatchable, and downstream duplicate suppression is a finite Redis window rather than
///     an exactly-once guarantee, so a false "never sent" PUBLISHES A DUPLICATE while a false "ambiguous"
///     merely costs one lease of delay.
///
/// A predicate reading <see cref="ConnectorDeliveryCertainty"/> ALONE would accept
/// <c>Accepted + DefinitelyNotSent</c> — a pair no factory produces but the public record struct permits —
/// as proof of non-delivery and release a live claim on it. The result matrix below drives every such
/// contradictory pair through the REAL orchestrator and asserts the row was neither closed nor released.
///
/// CANCELLATION IS A SEPARATE CONTRACT, NOT A RESULT. <see cref="ConnectorDispatchCanceledException"/>
/// carries no outcome, because a cancellation is not a verdict about the event; its certainty is the whole
/// authority, and it replaced a coarse pre-send check this orchestrator used to perform itself.
///
/// IDENTITY IS BYTES. orqentra-ingest derives an event's downstream identity from <c>source_system</c>,
/// <c>connector_id</c>, the <c>event_time</c> STRING and <c>JSON.stringify(payload)</c>, so property order,
/// explicit nulls and number spelling are load-bearing. The parity tests re-run the SAME production adapter
/// and serialize exactly as the orchestrator did BEFORE cutover, then compare ordinally.
/// </summary>
public sealed class OdooSyncDispatcherConvergenceTests
{
    private const string OrgId = "0c3c0000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("0c3c0000-0000-4000-8000-0000000000c1");
    private const string Model = "sale.order";
    private static readonly DateTime Origin = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

    // ════════════════════════════════════════════════════════════════════════
    // 1. THE RESULT MATRIX — every pair, against the REAL orchestrator
    // ════════════════════════════════════════════════════════════════════════

    private static ConnectorDispatchResult Pair(
        ConnectorDispatchOutcome outcome, ConnectorDeliveryCertainty certainty)
        => new(outcome, "fixture") { Certainty = certainty };

    /// <summary>
    /// THE ONE ACKNOWLEDGEMENT. Both fields agree, so the claim is closed with this worker's own token.
    /// </summary>
    [Fact]
    public async Task AcceptedAndAcknowledged_ClosesTheClaim_FencedByTheAcquiredToken()
    {
        var rig = new Rig { Dispatcher = new ScriptedDispatcher(ConnectorDispatchResult.Accepted()) };
        rig.Put(1);
        var acquired = rig.CaptureAcquiredToken();

        var outcome = await rig.RunAsync();

        outcome.TotalDispatched.Should().Be(1);
        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("dispatched");
        rig.History.Marks.Should().ContainSingle().Which.Should()
            .Match<(string Key, Guid Token, string Transition, bool Matched)>(
                m => m.Transition == "dispatched" && m.Matched && m.Token == acquired.Value,
                "the terminal write is fenced by the token the acquisition committed");
    }

    /// <summary>
    /// THE ONE RELEASE. <c>TransientFailed + DefinitelyNotSent</c> is the only pair that releases. Since Item 12
    /// S5a it is not the only pair carrying <see cref="ConnectorDeliveryCertainty.DefinitelyNotSent"/> —
    /// <c>ProtocolFailedBeforeSend</c> carries it too, and RETAINS (see
    /// <c>ProtocolFailedBeforeSend_RetainsTheClaim_EvenThoughNothingWasSent</c>).
    /// </summary>
    [Fact]
    public async Task TransientFailedAndDefinitelyNotSent_ReleasesTheClaim_FencedAndReacquirable()
    {
        var rig = new Rig
        {
            Dispatcher = new ScriptedDispatcher(
                ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent)),
        };
        rig.Put(1);
        var acquired = rig.CaptureAcquiredToken();

        var outcome = await rig.RunAsync();

        outcome.TotalDispatched.Should().Be(0);
        outcome.TotalFailed.Should().Be(1, "a released record is still not a confirmed delivery");

        // "Released" and "marked failed" are the SAME fenced write here: status = 'failed', token cleared.
        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("failed");
        rig.History.GetClaimToken(rig.Key(1)).Should().BeNull("a released claim owns no token");
        rig.History.Marks.Should().ContainSingle().Which.Should()
            .Match<(string Key, Guid Token, string Transition, bool Matched)>(
                m => m.Transition == "failed" && m.Matched && m.Token == acquired.Value);
    }

    /// <summary>
    /// EVERY OTHER PAIR RETAINS — including four the production factories never construct.
    ///
    /// The contradictory ones are the reason both predicates read TWO fields. <c>Accepted +
    /// DefinitelyNotSent</c> is the sharpest: a release predicate reading certainty alone would treat it as
    /// proof of non-delivery, and a success predicate reading outcome alone would treat it as a delivery.
    /// Here it must do neither.
    /// </summary>
    [Theory]
    // ── the DEFAULT struct: Accepted + PossiblyDelivered, Message null ──
    [InlineData(ConnectorDispatchOutcome.Accepted,          ConnectorDeliveryCertainty.PossiblyDelivered)]
    // ── contradictory: no factory produces these, the public type permits them ──
    [InlineData(ConnectorDispatchOutcome.Accepted,          ConnectorDeliveryCertainty.DefinitelyNotSent)]
    [InlineData(ConnectorDispatchOutcome.TransientFailed,   ConnectorDeliveryCertainty.Acknowledged)]
    [InlineData(ConnectorDispatchOutcome.PermanentRejected, ConnectorDeliveryCertainty.Acknowledged)]
    [InlineData(ConnectorDispatchOutcome.PermanentRejected, ConnectorDeliveryCertainty.DefinitelyNotSent)]
    [InlineData(ConnectorDispatchOutcome.ProtocolFailed,    ConnectorDeliveryCertainty.Acknowledged)]
    // ── Item 12 S5a: ProtocolFailedBeforeSend PRODUCES this pair; it still retains (see the Fact below) ──
    [InlineData(ConnectorDispatchOutcome.ProtocolFailed,    ConnectorDeliveryCertainty.DefinitelyNotSent)]
    // ── ordinary production failures: ambiguous by construction ──
    [InlineData(ConnectorDispatchOutcome.TransientFailed,   ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(ConnectorDispatchOutcome.PermanentRejected, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(ConnectorDispatchOutcome.ProtocolFailed,    ConnectorDeliveryCertainty.PossiblyDelivered)]
    public async Task EveryPairThatIsNeitherClosedPair_RetainsTheClaimForLeaseRecovery(
        ConnectorDispatchOutcome outcome, ConnectorDeliveryCertainty certainty)
    {
        var rig = new Rig { Dispatcher = new ScriptedDispatcher(Pair(outcome, certainty)) };
        rig.Put(1);
        var acquired = rig.CaptureAcquiredToken();

        var result = await rig.RunAsync();

        result.TotalDispatched.Should().Be(0, "only Accepted + Acknowledged is a delivery");
        result.TotalFailed.Should().Be(1, "an unconfirmed record is counted as failed");

        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("claimed",
            "an ambiguous or contradictory verdict writes NO terminal state");
        rig.History.GetClaimToken(rig.Key(1)).Should().Be(acquired.Value,
            "the row keeps THIS worker's token, so only the lease can free it");
        rig.History.Marks.Should().BeEmpty("nothing may be written on a verdict that proves nothing");
    }

    /// <summary>
    /// ITEM 12, S5a — A DEPLOYMENT FAILURE PROVEN BEFORE THE SEND STILL RETAINS.
    ///
    /// <see cref="ConnectorDispatchResult.ProtocolFailedBeforeSend"/> carries DefinitelyNotSent — nothing was
    /// transmitted — yet it must NOT release: the release predicate reads the outcome too, and a deployment
    /// failure (credentials refused, IAM misconfigured) is not "try again at once". Built with the REAL factory,
    /// so a change to its pairing, or a release predicate that reads certainty alone, fails here.
    /// </summary>
    [Fact]
    public async Task ProtocolFailedBeforeSend_RetainsTheClaim_EvenThoughNothingWasSent()
    {
        var verdict = ConnectorDispatchResult.ProtocolFailedBeforeSend();
        verdict.Certainty.Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent, "anti-vacuity");

        var rig = new Rig { Dispatcher = new ScriptedDispatcher(verdict) };
        rig.Put(1);
        var acquired = rig.CaptureAcquiredToken();

        var result = await rig.RunAsync();

        result.TotalDispatched.Should().Be(0);
        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("claimed");
        rig.History.GetClaimToken(rig.Key(1)).Should().Be(acquired.Value);
        rig.History.Marks.Should().BeEmpty("a before-send DEPLOYMENT failure is not a release");
    }

    /// <summary>
    /// THE ZERO-VALUE TRAP ITSELF, CONSTRUCTED THE WAY A REGRESSION WOULD PRODUCE IT.
    ///
    /// This is <c>default(ConnectorDispatchResult)</c> verbatim, not a hand-assembled equivalent: outcome
    /// <c>Accepted</c>, certainty <c>PossiblyDelivered</c>, and a NULL message. A success predicate written
    /// as <c>IsAccepted</c> would close a terminal row on it.
    /// </summary>
    [Fact]
    public async Task TheDefaultDispatchResult_IsNeverTreatedAsADelivery()
    {
        var rig = new Rig { Dispatcher = new ScriptedDispatcher(default(ConnectorDispatchResult)) };
        rig.Put(1);

        var result = await rig.RunAsync();

        default(ConnectorDispatchResult).Outcome.Should().Be(ConnectorDispatchOutcome.Accepted,
            "anti-vacuity: this test is only meaningful while Accepted is the enum's zero value");
        default(ConnectorDispatchResult).IsAccepted.Should().BeTrue(
            "anti-vacuity: IsAccepted is exactly the shortcut this orchestrator must not use");

        result.TotalDispatched.Should().Be(0);
        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("claimed");
        rig.History.Marks.Should().BeEmpty();
    }

    // ════════════════════════════════════════════════════════════════════════
    // 2. CANCELLATION — the typed contract, by certainty
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// CANCELLED BEFORE THE SEND WAS ENTERED: affirmative proof, so the claim is released and the
    /// cancellation still propagates. Nothing is converted into an ordinary row outcome.
    /// </summary>
    [Fact]
    public async Task TypedCancellationBeforeTheSend_ReleasesTheClaim_ThenRethrows()
    {
        // THE REAL DISPATCHER PRODUCES THE VERDICT. ConnectorDispatchCanceledException is internal and its
        // certainty is decided inside DispatchAsync, so a hand-thrown stand-in would only test the stand-in.
        // The token is cancelled from the claim hook instead — after the claim is owned, before the
        // dispatcher is entered — which is deterministic and needs no timing at all.
        var rig = new Rig();
        rig.Put(1);
        var cts = new CancellationTokenSource();
        var acquired = rig.CaptureAcquiredToken(alsoDo: cts.Cancel);

        var act = async () => await rig.RunAsync(cts);

        await act.Should().ThrowAsync<OperationCanceledException>(
            "a cancellation is never swallowed and never becomes a RowOutcome");

        rig.Ingest.Bodies.Should().BeEmpty(
            "anti-vacuity: the send must genuinely never have been entered");

        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("failed");
        rig.History.GetClaimToken(rig.Key(1)).Should().BeNull();
        rig.History.Marks.Should().ContainSingle().Which.Should()
            .Match<(string Key, Guid Token, string Transition, bool Matched)>(
                m => m.Transition == "failed" && m.Matched && m.Token == acquired.Value,
                "the release is fenced exactly like every other terminal write");
    }

    /// <summary>
    /// CANCELLED ONCE THE SEND HAD BEGUN: delivery cannot be ruled out, so the claim STAYS OWNED and the
    /// lease decides. This is the pair-wise opposite of the test above and the reason certainty exists.
    /// </summary>
    [Fact]
    public async Task TypedCancellationAfterTheSend_RetainsTheClaim_ThenRethrows()
    {
        // ORDERING MADE DETERMINISTIC, NEVER TIMED (Item 11, O3a's rule). The fake handler cancels the
        // caller's token from INSIDE its own send, so "cancelled after the send began" is a fact of the
        // execution rather than a race between a delay and a dispatch.
        var rig = new Rig();
        rig.Put(1);
        var cts = new CancellationTokenSource();
        rig.Ingest.DuringSend = cts.Cancel;
        var acquired = rig.CaptureAcquiredToken();

        var act = async () => await rig.RunAsync(cts);

        await act.Should().ThrowAsync<OperationCanceledException>();

        rig.Ingest.Bodies.Should().ContainSingle(
            "anti-vacuity: the send must genuinely have been entered for this to be the post-send case");

        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("claimed",
            "the request may already have been published, so releasing it could duplicate an event");
        rig.History.GetClaimToken(rig.Key(1)).Should().Be(acquired.Value);
        rig.History.Marks.Should().BeEmpty("a fenced claim is never marked on a guess");
    }

    // ════════════════════════════════════════════════════════════════════════
    // 3. CLAIM, LEASE AND RETRY
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// ONE CLAIMED RECORD IS ONE DISPATCH. No outcome, certainty or deadline re-sends inside the loop: a
    /// second delivery is a later run's business, never this one's.
    /// </summary>
    [Theory]
    [InlineData(ConnectorDispatchOutcome.TransientFailed,   ConnectorDeliveryCertainty.DefinitelyNotSent)]
    [InlineData(ConnectorDispatchOutcome.TransientFailed,   ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(ConnectorDispatchOutcome.ProtocolFailed,    ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(ConnectorDispatchOutcome.PermanentRejected, ConnectorDeliveryCertainty.PossiblyDelivered)]
    public async Task OneClaimedRecord_ProducesExactlyOneDispatch_WithNoInLoopRetry(
        ConnectorDispatchOutcome outcome, ConnectorDeliveryCertainty certainty)
    {
        var scripted = new ScriptedDispatcher(Pair(outcome, certainty));
        var rig = new Rig { Dispatcher = scripted };
        rig.Put(1);

        await rig.RunAsync();

        scripted.Calls.Should().Be(1, "no failure shape may be retried inside the same attempt");
        rig.History.ClaimAttempts.Should().ContainSingle("one record, one claim acquisition");
    }

    /// <summary>
    /// A RETAINED CLAIM IS NOT REUSABLE UNTIL ITS LEASE EXPIRES, AND A RELEASED ONE IS REUSABLE AT ONCE.
    /// That difference is the entire operational value of the DefinitelyNotSent proof, so it is asserted as
    /// behaviour of the real store rather than described in a comment.
    /// </summary>
    [Fact]
    public async Task ARetainedClaimWaitsForTheLease_WhileAReleasedOneIsReacquiredImmediately()
    {
        // ── retained (ambiguous) ──
        var retained = new Rig
        {
            Dispatcher = new ScriptedDispatcher(
                ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.PossiblyDelivered)),
        };
        retained.Put(1);
        await retained.RunAsync();

        var second = await retained.RunAsync();
        second.TotalDispatched.Should().Be(0);
        retained.History.ClaimAttempts[^1].Outcome.Should().Be(OdooClaimAcquisitionStatus.InFlight,
            "the row is still owned by the previous attempt's token, so the next run must leave it alone");

        // Same row, once the lease has passed: now reclaimable.
        retained.History.Clock = () => DateTimeOffset.UtcNow + OdooClaimLease.Duration + TimeSpan.FromMinutes(1);
        await retained.RunAsync();
        retained.History.ClaimAttempts[^1].Outcome.Should().Be(OdooClaimAcquisitionStatus.Acquired,
            "lease expiry is what recovers an ambiguous record");

        // ── released (provably never sent) ──
        var released = new Rig
        {
            Dispatcher = new ScriptedDispatcher(
                ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent)),
        };
        released.Put(1);
        await released.RunAsync();

        await released.RunAsync();
        released.History.ClaimAttempts[^1].Outcome.Should().Be(OdooClaimAcquisitionStatus.Acquired,
            "a released record retries on the very next run, with no lease to wait out");
    }

    /// <summary>
    /// EVERY ATTEMPT MINTS A FRESH TOKEN. A worker that stalls past its lease and resumes must not be able
    /// to overwrite whoever reclaimed the row.
    /// </summary>
    [Fact]
    public async Task EveryClaimAttempt_UsesAFreshToken()
    {
        var rig = new Rig
        {
            Dispatcher = new ScriptedDispatcher(
                ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent)),
        };
        rig.Put(1);

        await rig.RunAsync();
        await rig.RunAsync();

        rig.History.ClaimAttempts.Should().HaveCount(2);
        rig.History.ClaimAttempts[0].CandidateToken.Should()
            .NotBe(rig.History.ClaimAttempts[1].CandidateToken);
    }

    /// <summary>
    /// A NON-ACKNOWLEDGEMENT NEVER MOVES THE SOURCE WATERMARK. The terminal prefix holds at the first record
    /// that did not finish, so the next run re-reads it rather than skipping past an unconfirmed event.
    /// </summary>
    [Fact]
    public async Task ANonAcknowledgedRecord_DoesNotAdvanceTheWatermark()
    {
        var rig = new Rig
        {
            Dispatcher = new ScriptedDispatcher(
                ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.PossiblyDelivered)),
        };
        rig.Put(1);

        await rig.RunAsync();

        rig.History.GetModelSyncStateAsync(OrgId, ConnectorId, Model).GetAwaiter().GetResult()
            .Should().BeNull("no record reached a terminal claim, so no closed second exists to record");
    }

    /// <summary>
    /// ACKNOWLEDGED, THEN OWNERSHIP LOST BEFORE THE MARK. The delivery HAPPENED, so it is never re-sent and
    /// never recorded as a non-delivery; the row is simply not this worker's to close. Driven through the
    /// real fence — the lease expires and a competitor reclaims — rather than through a test-only flag.
    /// </summary>
    [Fact]
    public async Task AnAcknowledgedDispatchWhoseMarkLosesOwnership_WritesNothingUnfenced()
    {
        var rig = new Rig();
        rig.Put(1);

        // Between the acquisition and the mark, the lease expires and another owner takes the row.
        rig.History.AfterClaimAttempt = (key, acq) =>
        {
            if (!acq.IsAcquired) return;
            rig.History.SeedClaim(key, OrgId, ConnectorId, Model, "claimed", Guid.NewGuid(), DateTimeOffset.UtcNow);
        };
        rig.Dispatcher = new ScriptedDispatcher(ConnectorDispatchResult.Accepted());

        var outcome = await rig.RunAsync();

        outcome.TotalDispatched.Should().Be(1, "the event WAS acknowledged; bookkeeping does not undo that");
        rig.History.Marks.Should().ContainSingle().Which.Matched.Should().BeFalse(
            "the fenced mark affected zero rows, which is exactly the protection working");
        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("claimed",
            "the competing owner's row is untouched — nothing was overwritten");
    }

    // ════════════════════════════════════════════════════════════════════════
    // 4. IDENTITY PARITY — bytes, against the pre-cutover algorithm
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// THE WHOLE ENVELOPE, BYTE FOR BYTE. The expectation is produced by running the REAL adapter over the
    /// same source record and serializing exactly as the orchestrator did before O3c — the pre-cutover
    /// algorithm expressed once, in a test, instead of a second production serializer kept alive to diff
    /// against. A reordered property, a dropped null, a reformatted number or a canonicalized timestamp all
    /// fail here and would all pass a semantic object comparison.
    /// </summary>
    [Fact]
    public async Task TheDispatchedEnvelope_IsByteIdenticalToThePreCutoverDocument()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);
        rig.PutNumericallyRichRecord(2);

        await rig.RunAsync();

        rig.Ingest.Bodies.Should().HaveCount(2);
        rig.Ingest.Bodies[0].Should().Be(rig.ExpectedPreCutoverBody(1),
            "convergence decomposes the adapter's envelope; it must not re-author a single byte of it");
        rig.Ingest.Bodies[1].Should().Be(rig.ExpectedPreCutoverBody(2));
    }

    /// <summary>
    /// <c>payload</c> IS IDENTITY, AND SO IS ITS ORDER. Compared as RAW TEXT, with the explicit-null
    /// property NAMES asserted separately so a failure says which one vanished.
    /// </summary>
    [Fact]
    public async Task ThePayloadObject_KeepsItsOrderItsNullsAndItsNumberSpellings()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);

        await rig.RunAsync();

        var sent = JsonDocument.Parse(rig.Ingest.Bodies.Should().ContainSingle().Subject)
            .RootElement.GetProperty("payload");
        var expected = JsonDocument.Parse(rig.ExpectedPreCutoverBody(1)).RootElement.GetProperty("payload");

        sent.GetRawText().Should().Be(expected.GetRawText(),
            "JSON.stringify(payload) feeds ingest's idempotency preimage, so these are identity bytes");

        sent.EnumerateObject().Select(p => p.Name).Should().Equal(
            expected.EnumerateObject().Select(p => p.Name), "property ORDER is part of the preimage");

        var expectedNulls = expected.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Null).Select(p => p.Name).ToList();
        expectedNulls.Should().NotBeEmpty("anti-vacuity: the fixture must actually carry explicit nulls");
        sent.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Null).Select(p => p.Name)
            .Should().Equal(expectedNulls, "an explicit null dropped from the payload re-identifies the event");
    }

    /// <summary>
    /// BOTH <c>event_time</c> SPELLINGS SURVIVE VERBATIM. Odoo's <c>iso8601_with_timezone</c> parse branch
    /// renders a <see cref="DateTime"/> ending in <c>Z</c>; every other branch and both fallbacks render a
    /// <see cref="DateTimeOffset"/> ending in <c>+00:00</c>. Which appears depends on WHICH PARSER BRANCH
    /// RAN, not on the instant — and both parse back to the same zero-offset value, so a typed comparison
    /// would pass while every event was silently re-identified.
    /// </summary>
    [Fact]
    public async Task BothEventTimeSpellings_ReachIngestExactlyAsTheAdapterProducedThem()
    {
        var rig = new Rig();
        rig.Put(1);
        rig.Put(2);

        await rig.RunAsync();

        for (var i = 0; i < 2; i++)
        {
            var sent = JsonDocument.Parse(rig.Ingest.Bodies[i]).RootElement
                .GetProperty("event_time").GetString();
            var expected = JsonDocument.Parse(rig.ExpectedPreCutoverBody(i + 1)).RootElement
                .GetProperty("event_time").GetString();

            sent.Should().Be(expected, "ingest hashes this string VERBATIM");
            sent.Should().Match(s => s!.EndsWith("Z", StringComparison.Ordinal)
                                  || s.EndsWith("+00:00", StringComparison.Ordinal),
                "one of the two spellings Odoo actually emits");
        }
    }

    /// <summary>
    /// THE SEVEN FIELDS, AND THE TWO THE PLATFORM OWNS. <c>organization_id</c> and <c>connector_id</c> come
    /// from TRUSTED EXECUTION STATE, never from the mapped document and never re-resolved by
    /// <c>source_system</c> — an organization may own several Odoo connectors, so resolving by source system
    /// would lose the instance, and reading them back out of the envelope would make a mapper bug a
    /// tenant-isolation bug.
    /// </summary>
    [Fact]
    public async Task TheEnvelopeCarriesAllSevenFields_WithTenantAndInstanceFromExecutionState()
    {
        var rig = new Rig();
        rig.Put(1);

        await rig.RunAsync();

        var root = JsonDocument.Parse(rig.Ingest.Bodies.Should().ContainSingle().Subject).RootElement;

        root.EnumerateObject().Select(p => p.Name).Should().Equal(
            ["organization_id", "connector_id", "event_time", "source_category",
             "source_system", "source_raw", "payload"]);

        root.GetProperty("organization_id").GetString().Should().Be(OrgId);
        root.GetProperty("connector_id").GetString().Should().Be(ConnectorId.ToString("D"),
            "the EXACT connector instance, not one inferred from the source system");
        root.GetProperty("source_system").GetString().Should().Be("odoo");
        root.GetProperty("source_category").GetString().Should().NotBeNullOrWhiteSpace();
        root.GetProperty("source_raw").GetString().Should()
            .Be(JsonDocument.Parse(rig.ExpectedPreCutoverBody(1)).RootElement
                .GetProperty("source_raw").GetString());
    }

    /// <summary>
    /// THE IDEMPOTENCY PREIMAGE ITSELF. Ingest derives identity from
    /// <c>source_system:connector_id:event_time:JSON.stringify(payload)</c>, so the test composes exactly
    /// that from the bytes that reached ingest and compares it to the same composition over the pre-cutover
    /// document. This is the assertion that would fail if any of the four parts drifted together.
    /// </summary>
    [Fact]
    public async Task TheIngestIdempotencyPreimage_IsUnchangedByConvergence()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);

        await rig.RunAsync();

        static string Preimage(string body)
        {
            var r = JsonDocument.Parse(body).RootElement;
            return string.Join(':',
                r.GetProperty("source_system").GetString(),
                r.GetProperty("connector_id").GetString(),
                r.GetProperty("event_time").GetString(),
                r.GetProperty("payload").GetRawText());
        }

        Preimage(rig.Ingest.Bodies.Should().ContainSingle().Subject)
            .Should().Be(Preimage(rig.ExpectedPreCutoverBody(1)),
                "a changed preimage silently re-identifies every event this connector has ever sent");
    }

    // ════════════════════════════════════════════════════════════════════════
    // 5. THE BOUNDARY'S DISCIPLINE, THROUGH THE REAL DISPATCHER
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// NO RESPONSE BODY IS EVER READ, FOR ANY STATUS. Proven with a body that THROWS when read, so a decode
    /// fails the test loudly instead of leaking quietly.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task NoDispatchResponseBody_IsEverRead(HttpStatusCode status)
    {
        var rig = new Rig();
        rig.Ingest.Status = status;
        rig.Ingest.ExplodeOnBodyRead = true;
        rig.Put(1);

        var act = async () => await rig.RunAsync();

        await act.Should().NotThrowAsync("acceptance is the STATUS; a body not read is one fewer unbounded stream");
    }

    /// <summary>
    /// A NON-202 IS NEVER AN ACKNOWLEDGEMENT AND NEVER A RELEASE — including the other 2xx codes, which are
    /// the ones a permissive <c>IsSuccessStatusCode</c> would wave through.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task OnlyAnExact202_ClosesAClaim(HttpStatusCode status)
    {
        var rig = new Rig();
        rig.Ingest.Status = status;
        rig.Put(1);

        var outcome = await rig.RunAsync();

        outcome.TotalDispatched.Should().Be(0);
        rig.History.GetKeyStatus(rig.Key(1)).Should().Be("claimed",
            "a received answer cannot establish non-delivery, so the row keeps its claim");
        rig.History.Marks.Should().BeEmpty();
    }

    /// <summary>
    /// THE FIXED FAILURE SENTENCE SURVIVES, AND NOTHING FROM THE BOUNDARY JOINS IT. The dispatcher's
    /// <c>Message</c>, its outcome names, its certainty names, the HTTP status and the destination must not
    /// reach the orchestrator's logs — the status is no longer even KNOWN here.
    /// </summary>
    [Fact]
    public async Task TheOrchestratorLogs_CarryNoTransportDetail_OnANonAcknowledgement()
    {
        var logs = new ConvergenceLogCapture();
        var rig = new Rig { Logger = logs };
        rig.Ingest.Status = HttpStatusCode.BadGateway;
        rig.Put(1);

        await rig.RunAsync();

        var text = logs.AllText();
        text.Should().Contain("not acknowledged", "the operator still learns what happened");

        foreach (var forbidden in new[]
                 {
                     // Destination and transport detail.
                     "ingest.invalid", "502", "BadGateway", "status=", "/v1/events", "connector-ingest",
                     // The dispatcher's closed vocabulary: outcome names, certainty names, and its Message.
                     "TransientFailed", "ProtocolFailed", "PermanentRejected",
                     "PossiblyDelivered", "DefinitelyNotSent", "certainty=", "Certainty",
                     ConnectorDispatchMessages.TransientFailed, ConnectorDispatchMessages.ProtocolFailed,
                     ConnectorDispatchMessages.Accepted, ConnectorDispatchMessages.PermanentRejected,
                 })
        {
            text.Should().NotContain(forbidden,
                $"'{forbidden}' is transport or boundary detail the consumer must not surface");
        }

        // "Acknowledged" is deliberately NOT in that list: it is a substring of the APPROVED fixed kind
        // OdooFailureKind.IngestNotAcknowledged, which this line must keep carrying. The certainty names
        // that are unambiguous are forbidden above, and the kind is asserted positively here instead.
        //
        // READ BY REFLECTION, NOT PASTED. OdooFailureKind is internal and this repository has no
        // InternalsVisibleTo; a literal copied into the test would keep passing while production renamed
        // the kind underneath it.
        text.Should().Contain(IngestNotAcknowledgedKindName(),
            "the fixed Odoo failure kind is the operator-facing classification and survives convergence");
    }

    /// <summary>
    /// PLATFORM DELIVERY FAILURE IS NOT SOURCE HEALTH, AND THE SEPARATION IS STRUCTURAL: this orchestrator
    /// holds no health writer, so it could not contaminate source health even by mistake.
    /// </summary>
    [Fact]
    public void TheOrchestrator_HoldsNoHealthWriter()
        => typeof(OdooModelSyncOrchestrator).GetConstructors().Single()
            .GetParameters().Should().NotContain(
                p => p.ParameterType.Name.Contains("HealthWriter", StringComparison.Ordinal),
                "an ingest failure is a platform fact, never a statement about Odoo");

    // ════════════════════════════════════════════════════════════════════════
    // 6. STRUCTURAL CUTOVER
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// THE DEPENDENCY SET IS THE GUARANTEE. Some invariants cannot be mutated into existence without first
    /// re-adding a dependency: an orchestrator holding no <see cref="IHttpClientFactory"/> cannot open its
    /// own connection or read a response body, and one holding no <c>IConfiguration</c> cannot resolve its
    /// own ingest address. Pinning the exact constructor set makes those properties of the class rather than
    /// of its current flow.
    /// </summary>
    [Fact]
    public void TheSyncOrchestrator_DependsOnTheDispatcher_AndOnNoTransportOfItsOwn()
    {
        var parameters = typeof(OdooModelSyncOrchestrator).GetConstructors().Single().GetParameters();

        parameters.Should().ContainSingle(p => p.ParameterType == typeof(IConnectorRawEventDispatcher),
            "delivery belongs to the shared boundary now");

        parameters.Select(p => p.ParameterType).Should().BeEquivalentTo(new[]
        {
            typeof(IOdooSyncHistoryRepository),
            typeof(IOdooDiscoveryRepository),
            typeof(IConnectorRawEventDispatcher),
            typeof(Microsoft.Extensions.Logging.ILogger<OdooModelSyncOrchestrator>),
            typeof(TimeProvider),
            typeof(OrqentraApi.Connectors.Odoo.OdooScanLimits),
        }, "IHttpClientFactory, IConfiguration, OdooHttpDeadlines and OdooResponseLimits are all gone");
    }

    /// <summary>
    /// THE EXECUTOR THAT FEEDS IT NO LONGER RESOLVES AN INGEST ADDRESS EITHER. Its private
    /// <c>IngestBaseUrl()</c> and its whole <c>IConfiguration</c> dependency are deleted, so the destination
    /// can only come from the platform's own validated setting.
    /// </summary>
    [Fact]
    public void TheSyncExecutor_HoldsNoConfiguration_AndResolvesNoIngestAddress()
    {
        typeof(OdooSyncExecutor).GetConstructors().Single().GetParameters()
            .Should().NotContain(p => p.ParameterType == typeof(Microsoft.Extensions.Configuration.IConfiguration),
                "its only remaining use was the ingest URL the dispatcher now owns");

        var source = ProductionSource("OdooSyncExecutor.cs");
        source.Should().NotContain("Odoo:IngestUrl");
        source.Should().NotContain("IngestBaseUrl()");
    }

    /// <summary>
    /// THE REACHABLE MODERN SYNC PATH HOLDS NO HTTP TRANSPORT CAPABILITY AT ALL.
    ///
    /// THE RULE IS CAPABILITY, NOT CONSEQUENCE — AND A PROBE IS WHY. An earlier version of this test named
    /// only the ingest vocabulary (<c>SendIngestAsync</c>, <c>IHttpClientFactory</c>, <c>/v1/events</c>, …).
    /// A mutation that constructed its OWN <c>HttpClient</c> on the reachable non-acknowledged branch, read
    /// the response with <c>Content.ReadAsStringAsync</c> and then DISCARDED the result survived all 993
    /// tests: it logged nothing, so no privacy rule fired; it changed no state, so no behavioural assertion
    /// fired; and it named none of the listed identifiers. A sibling variant that LOGGED the body was caught
    /// only because of the logging, which means the body-read prohibition itself was not being enforced.
    ///
    /// So the forbidden set is now the CAPABILITY to obtain and read an HTTP response body, whatever is
    /// subsequently done with it. Reading a body and throwing it away is still reading it.
    ///
    /// SCOPED TO THE TWO MODERN FILES ON PURPOSE. This is NOT a repository-wide ban on
    /// <see cref="HttpClient"/>: Odoo's source-side API clients legitimately speak HTTP to the tenant's own
    /// instance, which is why the prohibition names files rather than the repository.
    ///
    /// THE ANTI-VACUITY ANCHOR MOVED IN O4. At O3c completion the anchor was the dead legacy
    /// <c>RunMockSyncAsync</c>, which still held <c>odoo-ingest</c> and <c>OdooTransport.SendIngestAsync</c>;
    /// asserting they were still findable there proved the scan was narrow rather than vacuous. O4 retired
    /// that path and both of those symbols, so that anchor could no longer prove anything. It now points at
    /// the capability that legitimately SURVIVES — see
    /// <see cref="SourceSideOdooTransport_StillSpeaksHttp_SoTheScopedScanIsMeaningful"/>.
    ///
    /// MATCHING IS TOKEN-AWARE, NOT SUBSTRING. A naive <c>.Content</c> search matches
    /// <c>SkipReason.Contention</c>, which is legitimate domain vocabulary in this very file; the word
    /// boundary keeps <c>response.Content</c> forbidden and <c>.Contention</c> allowed. Full-line comments
    /// are stripped first, because a comment confers no capability — the rule is about code.
    /// </summary>
    /// <param name="file">A modern Sync production file.</param>
    /// <param name="mustContain">
    /// The POSITIVE CONTROL for that file — a symbol that only the converged source can contain. The
    /// orchestrator holds the dispatcher itself; the executor does not, and must not, because it reaches
    /// ingest only by delegating to the converged orchestrator. Without a per-file control, a scan of an
    /// empty or wrong file would report every forbidden name absent and prove nothing.
    /// </param>
    [Theory]
    [InlineData("OdooModelSyncOrchestrator.cs", "IConnectorRawEventDispatcher")]
    // H1b: the executor now runs the plan frozen at admission (RunFrozenAsync); the anchor follows the real call.
    [InlineData("OdooSyncExecutor.cs",          "modelSync.RunFrozenAsync")]
    public void TheModernSyncFiles_HoldNoHttpTransportCapability(string file, string mustContain)
    {
        var code = CodeWithoutComments(ProductionSource(file));

        code.Should().Contain(mustContain,
            $"{file} must be the converged modern Sync source; a scan of an empty or wrong file would "
            + "report every forbidden name absent and prove nothing");

        // ── The capability to OBTAIN an HTTP response ────────────────────────
        foreach (var forbidden in new[]
                 {
                     "IHttpClientFactory", "HttpClient", "HttpRequestMessage", "HttpResponseMessage",
                     "StringContent", "SendIngestAsync", "OdooIngestClient",
                     "OdooHttpDeadlines", "OdooResponseLimits", "ingestBaseUrl",
                 })
        {
            Regex.IsMatch(code, $@"\b{Regex.Escape(forbidden)}\b").Should().BeFalse(
                $"'{forbidden}' would give modern Sync its own transport, which the generic dispatcher owns");
        }

        // ── The capability to READ a response body, discarded or not ─────────
        foreach (var forbidden in new[]
                 {
                     "ReadAsStringAsync", "ReadAsByteArrayAsync", "ReadAsStreamAsync", "ReadFromJsonAsync",
                 })
        {
            Regex.IsMatch(code, $@"\b{Regex.Escape(forbidden)}\b").Should().BeFalse(
                $"'{forbidden}' reads a response body; discarding the result does not make it not a read");
        }

        // `.Content` on a word boundary: forbids `response.Content`, permits `SkipReason.Contention`.
        Regex.IsMatch(code, @"\.Content\b").Should().BeFalse(
            "a response Content accessor is the gateway to every body read; SkipReason.Contention is "
            + "deliberately still allowed and is why this match is token-aware");

        code.Should().NotContain("/v1/events",
            "the ingest route belongs to the dispatcher, which composes it from validated configuration");
    }

    /// <summary>
    /// ANTI-VACUITY FOR THE TOKEN-AWARE MATCHING ITSELF. If <c>\.Content\b</c> ever started matching
    /// <c>SkipReason.Contention</c>, the scan above would fail for a reason that has nothing to do with
    /// HTTP — and someone would "fix" it by weakening the rule. This pins both halves.
    /// </summary>
    [Fact]
    public void TheContentMatcher_ForbidsAResponseBodyAccessor_AndPermitsContention()
    {
        Regex.IsMatch("var s = await response.Content.ReadAsStringAsync();", @"\.Content\b")
            .Should().BeTrue("a real response-body accessor must be caught");
        Regex.IsMatch("skippedReason = SkipReason.Contention;", @"\.Content\b")
            .Should().BeFalse("legitimate domain vocabulary must not be caught");

        // And the orchestrator really does contain the false-positive shape, so this is not hypothetical.
        ProductionSource("OdooModelSyncOrchestrator.cs").Should().Contain("SkipReason.Contention");
    }

    /// <summary>
    /// Strips FULL-LINE comments only. Trailing comments and string literals are left intact, because
    /// cutting at the first <c>//</c> would also truncate a URL such as <c>"http://…"</c> and could hide
    /// real code that follows it on the same line.
    /// </summary>
    private static string CodeWithoutComments(string source)
        => string.Join('\n', source
            .Split('\n')
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    /// <summary>
    /// ANTI-VACUITY FOR THE TEST ABOVE, RE-ANCHORED BY O4.
    ///
    /// Until O4 this pointed at the dead legacy <c>RunMockSyncAsync</c> path, which still held the ingest
    /// vocabulary the scan forbids. That path is now deleted, so the anchor moves to the capability that
    /// legitimately SURVIVES: Odoo's source-side transport. Odoo genuinely speaks HTTP to the tenant's
    /// own instance, and the modern-Sync prohibition is narrow precisely because of that. Without this
    /// anchor the scan above could pass merely because HTTP vocabulary had vanished from the repository,
    /// which would mean the connector had stopped working rather than that the rule was being honoured.
    /// </summary>
    [Fact]
    public void SourceSideOdooTransport_StillSpeaksHttp_SoTheScopedScanIsMeaningful()
    {
        var transport = ProductionSource("Outbound/OdooTransport.cs");
        transport.Should().Contain("SendAsync", "the source-side exchange survives O4");
        transport.Should().Contain("HttpClient", "it genuinely speaks HTTP to the tenant's Odoo");
        transport.Should().NotContain("SendIngestAsync", "only the ingest variant was retired");

        var client = ProductionSource("OdooApiClient/OdooXmlRpcClient.cs");
        client.Should().Contain("OdooTransport.SendAsync",
            "a real source API client still reaches Odoo through that surviving exchange");
    }

    /// <summary>
    /// ITEM 11, O3c — THE LEASE/DEADLINE COUPLING, PINNED AT THE SYMBOL AND NOT AT THE NUMBER.
    ///
    /// A VALUE ASSERTION CANNOT PROVE THIS, AND A PROBE SAID SO. At O3c,
    /// <c>OdooHttpDeadlines.Default.Ingest</c> and <see cref="ConnectorRawEventDispatcher.DispatchDeadline"/>
    /// were BOTH 15 seconds, so <c>AssumedIngestTimeout.Should().Be(...)</c> passed whichever of the two the
    /// property was written against. The O3c probe that repointed it back at the Odoo deadline was NOT
    /// DETECTED by that assertion alone — the suite stayed green while the lease tracked a deadline that no
    /// longer governed any claim.
    ///
    /// O4 then removed the Odoo <c>Ingest</c> member outright, so those two constants can no longer coincide.
    /// The source pin below is kept anyway, because what it defends against is a FUTURE second deadline
    /// silently decoupling the arithmetic again — which is exactly how this gap arose the first time.
    ///
    /// So the authority is asserted where it is actually expressed: in the source. After O3b and O3c the only
    /// dispatch that can hold an Odoo claim open is the generic one, and this is what makes a future edit to
    /// either deadline fail loudly instead of silently decoupling the arithmetic.
    /// </summary>
    [Fact]
    public void TheLeaseCoupling_NamesTheGenericDispatcherDeadline_InSource()
    {
        var code = string.Join('\n', ProductionSource("OdooStateOwnership.cs")
            .Split('\n')
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        code.Should().Contain(
            "AssumedIngestTimeout => ConnectorRawEventDispatcher.DispatchDeadline",
            "the lease must be anchored to the deadline that actually bounds a claim-owning dispatch");

        code.Should().NotContain("OdooHttpDeadlines",
            "referencing Odoo's own ingest deadline here would let the arithmetic drift away from the "
            + "generic bound without any test noticing, because the two numbers agree today");

        // And the value relationship still holds, which is what the arithmetic below actually consumes.
        OdooClaimLease.AssumedIngestTimeout.Should().Be(ConnectorRawEventDispatcher.DispatchDeadline);
    }

    /// <summary>
    /// TENANT AND INSTANCE IDENTITY COME FROM EXECUTION STATE, AND THAT IS PROVEN STRUCTURALLY.
    ///
    /// WHY NOT BEHAVIOURALLY. The adapter derives the envelope's <c>organization_id</c> and
    /// <c>connector_id</c> from the very arguments the orchestrator passes it, so a version that read them
    /// BACK out of the envelope would produce identical bytes in every honest test — the two values agree by
    /// construction. A behavioural assertion therefore cannot distinguish the safe code from the unsafe code,
    /// and only the absence of the read can. Reading them from the document would make a mapper bug a
    /// tenant-isolation bug, and re-resolving by <c>source_system</c> would lose the instance entirely for an
    /// organization that owns several Odoo connectors.
    /// </summary>
    [Fact]
    public void TheDecomposition_NeverReadsTenantOrInstanceIdentityFromTheEnvelope()
    {
        var source = ProductionSource("OdooModelSyncOrchestrator.cs");

        var code = string.Join('\n', source
            .Split('\n')
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        // The field NAMES themselves must not appear in code at all: the only way to read them out of the
        // envelope is to name them, so forbidding the literal is strictly stronger than forbidding one
        // accessor spelling, and it cannot be side-stepped by switching GetProperty for TryGetProperty.
        code.Should().NotContain("\"organization_id\"",
            "the tenant is trusted execution state, never a value lifted back out of the mapped document");
        code.Should().NotContain("\"connector_id\"",
            "the connector INSTANCE is trusted execution state; an organization may own several Odoo "
            + "connectors, so resolving by source system would lose which one produced this event");

        // Anti-vacuity: the five fields that ARE lifted from the envelope must still be read that way,
        // otherwise this scan would pass merely because the decomposition stopped reading anything.
        foreach (var lifted in new[] { "event_time", "source_category", "source_system", "source_raw", "payload" })
            code.Should().Contain($"TryGetProperty(\"{lifted}\"",
                $"'{lifted}' is the adapter's own value and must still be lifted verbatim");
    }

    /// <summary>
    /// THE SAFE-RELEASE PREDICATE READS BOTH FIELDS, AS TEXT. The behavioural matrix above proves what the
    /// orchestrator DOES; this proves the rule is expressed as a closed pair, so a future edit that widens it
    /// to certainty alone fails here as well as there.
    /// </summary>
    [Fact]
    public void TheReleasePredicate_IsAClosedPair_NotACertaintyTest()
    {
        var source = ProductionSource("OdooModelSyncOrchestrator.cs");

        // Whitespace-normalised and comment-stripped, so the assertion is about the RULE rather than about
        // the file's current line breaks — and so a mention of IsAccepted inside the doc comment that
        // explains why it is not used cannot be mistaken for a call to it.
        var code = System.Text.RegularExpressions.Regex.Replace(
            string.Join(' ', source
                .Split('\n')
                .Select(l => l.Trim())
                .Where(l => !l.StartsWith("//", StringComparison.Ordinal))),
            @"\s+", " ");

        code.Should().Contain(
            "dispatch.Outcome == ConnectorDispatchOutcome.TransientFailed "
            + "&& dispatch.Certainty == ConnectorDeliveryCertainty.DefinitelyNotSent",
            "release requires the complete production-valid pair, never certainty alone");

        code.Should().Contain(
            "dispatch.Outcome == ConnectorDispatchOutcome.Accepted "
            + "&& dispatch.Certainty == ConnectorDeliveryCertainty.Acknowledged",
            "success requires the complete pair too, because Accepted is the enum's zero value");

        code.Should().NotContain("IsAccepted",
            "the success shortcut is exactly what a default-constructed result defeats; it may be NAMED in "
            + "a comment explaining why it is not used, but never CALLED");
    }

    /// <summary>
    /// The name of the fixed ingest failure kind, read from the production assembly rather than copied.
    /// <c>OdooFailureKind</c> is internal on purpose and stays that way.
    /// </summary>
    private static string IngestNotAcknowledgedKindName()
    {
        var kind = typeof(OdooModelSyncOrchestrator).Assembly
            .GetType("OrqentraApi.Connectors.Odoo.Outbound.OdooFailureKind", throwOnError: true)!;
        var name = Enum.GetNames(kind)
            .SingleOrDefault(n => n.Contains("NotAcknowledged", StringComparison.Ordinal));
        name.Should().NotBeNull("the connector must still classify an unacknowledged ingest dispatch");
        return name!;
    }

    private static string ProductionSource(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the test must be able to find the production tree");
        var path = Path.Combine(
            dir!.FullName, "src", "OrqentraApi", "Connectors", "Odoo", fileName);
        File.Exists(path).Should().BeTrue($"{fileName} must exist at {path}");
        return File.ReadAllText(path);
    }

    // ── Test doubles and rig ─────────────────────────────────────────────────

    /// <summary>
    /// A dispatcher that answers with EXACTLY the result a test names — including pairs no production
    /// factory produces. This is the only place such values exist, and it is why the consumer can be
    /// hardened against the public TYPE rather than against the factories alone.
    /// </summary>
    private sealed class ScriptedDispatcher(ConnectorDispatchResult result) : IConnectorRawEventDispatcher
    {
        public int Calls { get; private set; }

        /// <summary>H1c-F3: the fence each dispatch carried.</summary>
        public List<ConnectorEventTypeFence> Fences { get; } = [];

        public Task<ConnectorDispatchResult> DispatchAsync(
            ConnectorRawEvent rawEvent, ConnectorEventTypeFence fence, ConnectorRequestProvenance provenance,
            CancellationToken ct = default)
        {
            Calls++;
            Fences.Add(fence);
            return Task.FromResult(result);
        }
    }

    private sealed class ConvergenceLogCapture : Microsoft.Extensions.Logging.ILogger<OdooModelSyncOrchestrator>
    {
        private readonly List<string> _entries = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _entries.Add(formatter(state, exception));
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                foreach (var p in pairs)
                    _entries.Add($"{p.Key}={p.Value}");
            if (exception is not null)
                _entries.Add(exception.ToString());
        }

        public string AllText() => string.Join("\n", _entries);
    }

    private sealed class Rig
    {
        public StatefulOdooSource Source { get; } = new();
        public InMemoryOdooSyncHistoryRepository History { get; } = new();
        public CapturingSyncIngest Ingest { get; } = new();

        /// <summary>Null means "use the REAL generic dispatcher over <see cref="Ingest"/>".</summary>
        public IConnectorRawEventDispatcher? Dispatcher { get; set; }

        public Microsoft.Extensions.Logging.ILogger<OdooModelSyncOrchestrator> Logger { get; set; }
            = NullLogger<OdooModelSyncOrchestrator>.Instance;

        public void Put(int id) => Source.Put(Model, id, Origin.AddSeconds(id));

        /// <summary>
        /// Numerically awkward values, injected through the adapter's own accessors so every byte still
        /// flows through the REAL mapping path. The spellings that survive a naive reserialization are
        /// exactly the ones that would prove nothing, so these are chosen to NOT survive one:
        /// 0.1 + 0.2 (the binary artifact), seventeen significant digits, 2^53 as a bare integer, and a
        /// small magnitude where decimal-versus-exponential notation becomes visible.
        /// </summary>
        public void PutNumericallyRichRecord(int id) =>
            Source.Put(Model, id, Origin.AddSeconds(id), customize: r =>
            {
                if (id == 1)
                {
                    r["amount_total"]   = 0.1d + 0.2d;
                    r["amount_untaxed"] = 1234567890.1234567d;
                }
                else
                {
                    r["amount_total"]   = 9007199254740992d;
                    r["amount_untaxed"] = 0.0000001d;
                }
            });

        public string Key(int id)
        {
            OdooAdapterRegistry.TryGet(Model, out var adapter).Should().BeTrue();
            var mapped = adapter!.MapRecord(Source.Get(Model, id), ConnectorId.ToString(), OrgId, null, null)!;
            var input = $"{OrgId}:{ConnectorId}:odoo:{Model}:{mapped.RecordId}:{mapped.EventType}:{mapped.WriteDate}";
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
        }

        /// <summary>
        /// The pre-cutover document for a record: the REAL adapter's envelope, serialized exactly as the
        /// orchestrator did before O3c. The characterization baseline, never a hand-written literal.
        /// </summary>
        public string ExpectedPreCutoverBody(int id)
        {
            OdooAdapterRegistry.TryGet(Model, out var adapter).Should().BeTrue();
            var mapped = adapter!.MapRecord(Source.Get(Model, id), ConnectorId.ToString(), OrgId, null, null);
            mapped.Should().NotBeNull();
            return JsonSerializer.SerializeToElement(
                mapped!.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetRawText();
        }

        /// <summary>
        /// Records the token the first successful acquisition committed, for fence assertions.
        /// <paramref name="alsoDo"/> runs at that same point, which is the deterministic seam a cancellation
        /// test uses to cancel AFTER the claim is owned and BEFORE the dispatcher is entered.
        /// </summary>
        public Lazy<Guid> CaptureAcquiredToken(Action? alsoDo = null)
        {
            Guid? captured = null;
            History.AfterClaimAttempt = (_, acq) =>
            {
                if (!acq.IsAcquired) return;
                captured ??= acq.ClaimToken;
                alsoDo?.Invoke();
            };
            return new Lazy<Guid>(() => captured
                ?? throw new InvalidOperationException("no claim was acquired"));
        }

        public Task<MultiModelSyncOutcome> RunAsync(CancellationTokenSource? cts = null)
            => new OdooModelSyncOrchestrator(
                    History, new FixedDiscovery(null),
                    Dispatcher ?? OdooSyncDispatchHarness.Real(Ingest),
                    Logger, new ManualClock())
                .RunAsync(Guid.NewGuid(), ConnectorId, OrgId, Source, 7, "fixture-key", "db",
                    null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, cts?.Token ?? CancellationToken.None);
    }

    /// <summary>Captures the exact bytes that reached ingest, which is the only place identity is visible.</summary>
    private sealed class CapturingSyncIngest : IHttpClientFactory
    {
        private readonly Handler _handler;
        public CapturingSyncIngest() => _handler = new Handler(this);

        public List<string> Bodies { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Accepted;
        public bool ExplodeOnBodyRead { get; set; }

        /// <summary>
        /// Runs INSIDE the send, after the request body has been captured. The deterministic seam for
        /// "cancelled once the send had begun" — never a timed race.
        /// </summary>
        public Action? DuringSend { get; set; }

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        private sealed class Handler(CapturingSyncIngest owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                owner.Bodies.Add(await request.Content!.ReadAsStringAsync(CancellationToken.None));

                if (owner.DuringSend is { } during)
                {
                    during();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var response = new HttpResponseMessage(owner.Status);
                response.Content = owner.ExplodeOnBodyRead
                    ? new StreamContent(new ThrowingStream())
                    : new StringContent("{}");
                return response;
            }
        }

        /// <summary>A body that THROWS when read, so non-collection is proven rather than described.</summary>
        private sealed class ThrowingStream : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count)
                => throw new InvalidOperationException("the dispatch response body must never be read");
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
