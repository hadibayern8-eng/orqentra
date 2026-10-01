using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O3b — ODOO BACKFILL ON THE GENERIC RAW-EVENT DISPATCHER.
///
/// WHAT CONVERGENCE HAD TO NOT BREAK. Backfill did not build a raw event field by field: its adapter
/// already produced the COMPLETE seven-field ingest envelope and the executor POSTed that document
/// verbatim. So O3b is a DECOMPOSITION, and the danger is silent re-authoring — orqentra-ingest derives an
/// event's downstream identity from <c>source_system</c>, <c>connector_id</c>, the <c>event_time</c> STRING
/// and <c>JSON.stringify(payload)</c>, which means property order, explicit nulls and number spelling
/// inside <c>payload</c> are load-bearing BYTES, not formatting.
///
/// HOW THAT IS PROVEN HERE. The parity tests re-run the SAME production adapter the executor uses and
/// serialize its envelope with the SAME options the executor used before cutover, then compare the result
/// to what actually reached ingest — ordinally, as text. That is the pre-cutover algorithm expressed once,
/// in a test, rather than a second production serializer kept alive for comparison.
///
/// AND WHAT CONVERGENCE MUST NOT HAVE ADOPTED. Backfill is DISPATCH-FIRST and holds no prior claim, so the
/// dispatcher's failure vocabulary is not a state machine for it: nothing but an acknowledgement may write,
/// and an acknowledgement is the CLOSED PAIR, never the outcome alone — <c>Accepted</c> is the pre-existing
/// ZERO value of its enum, so a default result reads as an acceptance nobody decided.
/// </summary>
public sealed class OdooBackfillDispatcherConvergenceTests
{
    private const string OrgId = "0b3b0000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("0b3b0000-0000-4000-8000-0000000000c1");
    private const string Model = "sale.order";
    private static readonly DateTime Origin = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

    // ── 1. RAW-EVENT IDENTITY PARITY ─────────────────────────────────────────

    /// <summary>
    /// THE WHOLE ENVELOPE, BYTE FOR BYTE, AGAINST THE PRE-CUTOVER ALGORITHM.
    ///
    /// The expectation is not hand-written: it is produced by running the real adapter over the same source
    /// record and serializing its envelope exactly as the executor did before O3b. If decomposition
    /// re-orders a property, drops an explicit null, reformats a number or canonicalizes the timestamp,
    /// this comparison fails — which is precisely what a semantic "are these objects equal" assertion would
    /// have missed.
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
            "ingest hashes this document's event_time and payload verbatim into the event's identity");
        rig.Ingest.Bodies[1].Should().Be(rig.ExpectedPreCutoverBody(2));

        // NAMED SEPARATELY so a numeric-formatting regression says WHICH class of value moved, rather
        // than only that some byte did. Each of these is inside JSON.stringify(payload).
        var one = JsonDocument.Parse(rig.Ingest.Bodies[0]).RootElement
            .GetProperty("payload").GetProperty("_payload");
        var two = JsonDocument.Parse(rig.Ingest.Bodies[1]).RootElement
            .GetProperty("payload").GetProperty("_payload");

        one.GetProperty("amount_total").GetRawText().Should().Be("0.30000000000000004",
            "the binary artifact must survive; 0.3 would mean a shortened numeric format");
        one.GetProperty("amount_untaxed").GetRawText().Should().Be("1234567890.1234567",
            "seventeen significant digits must survive a reserialization");
        two.GetProperty("amount_total").GetRawText().Should().Be("9007199254740992",
            "2^53 must stay a bare integer literal, never exponential");
        two.GetProperty("amount_untaxed").GetRawText().Should().Be("1E-07",
            "and a small magnitude must keep the serializer's own notation");
    }

    /// <summary>
    /// THE FIELD SET AND ITS ORDER. Named separately from the byte comparison so a failure says WHICH
    /// property moved rather than only that something did.
    /// </summary>
    [Fact]
    public async Task TheEnvelope_KeepsItsSevenFieldsInOrder()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);

        await rig.RunAsync();

        var body = JsonDocument.Parse(rig.Ingest.Bodies.Single()).RootElement;
        body.EnumerateObject().Select(p => p.Name).Should().Equal(
            "organization_id", "connector_id", "event_time", "source_category",
            "source_system", "source_raw", "payload");

        body.GetProperty("organization_id").GetString().Should().Be(OrgId);
        body.GetProperty("connector_id").GetString().Should().Be(ConnectorId.ToString("D"));
        body.GetProperty("source_category").GetString().Should().Be("erp");
        body.GetProperty("source_system").GetString().Should().Be("odoo");
    }

    /// <summary>
    /// <c>event_time</c> IS IDENTITY. Odoo emits two spellings of the same instant and which one appears
    /// depends on which parser branch ran, not on the instant, so the exact text must survive rather than
    /// be re-rendered from the typed value.
    /// </summary>
    [Fact]
    public async Task TheEventTime_IsThePreservedOdooSpelling_NotAReformattedInstant()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);

        await rig.RunAsync();

        var onWire = JsonDocument.Parse(rig.Ingest.Bodies.Single()).RootElement
            .GetProperty("event_time").GetString()!;
        var expected = JsonDocument.Parse(rig.ExpectedPreCutoverBody(1)).RootElement
            .GetProperty("event_time").GetString()!;

        onWire.Should().Be(expected);
        onWire.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}(Z|\+00:00)$",
            "seven fractional digits with an explicit UTC designator is what Odoo has always emitted");
        // The generic default format (milliseconds + Z) would silently re-identify every existing event.
        onWire.Should().NotMatchRegex(@"\.\d{3}Z$");
    }

    /// <summary>
    /// THE PAYLOAD IS THE OTHER HALF OF THE IDENTITY PREIMAGE, and ingest hashes
    /// <c>JSON.stringify(payload)</c> of the PARSED object — so wire order and explicit nulls decide the key.
    /// </summary>
    [Fact]
    public async Task ThePayload_KeepsItsPropertyOrderAndItsExplicitNulls()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);

        await rig.RunAsync();

        var actual   = JsonDocument.Parse(rig.Ingest.Bodies.Single()).RootElement.GetProperty("payload");
        var expected = JsonDocument.Parse(rig.ExpectedPreCutoverBody(1)).RootElement.GetProperty("payload");

        actual.GetRawText().Should().Be(expected.GetRawText(), "this text IS the identity material");
        actual.EnumerateObject().Select(p => p.Name).Should()
            .Equal(expected.EnumerateObject().Select(p => p.Name));
        actual.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Null).Select(p => p.Name)
            .Should().Equal(expected.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Null).Select(p => p.Name),
                "a dropped null shortens the preimage and re-identifies the event");
        actual.GetProperty("_payload").GetRawText().Should().Be(expected.GetProperty("_payload").GetRawText(),
            "the nested raw record's own ordering and number spelling are inside the hash too");
    }

    /// <summary><c>source_raw</c> is contract surface even though it is not in the identity preimage.</summary>
    [Fact]
    public async Task TheSourceRaw_IsPassedThroughUnchanged()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);

        await rig.RunAsync();

        JsonDocument.Parse(rig.Ingest.Bodies.Single()).RootElement.GetProperty("source_raw").GetString()
            .Should().Be(JsonDocument.Parse(rig.ExpectedPreCutoverBody(1)).RootElement
                .GetProperty("source_raw").GetString());
    }

    /// <summary>
    /// THE EXACT INSTANCE, NOT "THE TENANT'S ODOO CONNECTOR". Identity comes from the execution state the
    /// orchestrator already proved, never from the mapped document, so a mapper fault cannot become a
    /// tenant-isolation fault.
    /// </summary>
    [Fact]
    public async Task TheConnectorIdentity_ComesFromExecutionState()
    {
        var rig = new Rig();
        rig.PutNumericallyRichRecord(1);

        await rig.RunAsync();

        var body = JsonDocument.Parse(rig.Ingest.Bodies.Single()).RootElement;
        body.GetProperty("connector_id").GetString().Should().Be(ConnectorId.ToString("D"));
        body.GetProperty("organization_id").GetString().Should().Be(OrgId);
    }

    // ── 2. ACKNOWLEDGEMENT IS THE CLOSED PAIR ────────────────────────────────

    /// <summary>
    /// THE CONSUMER-HARDENING MATRIX. Production factories never emit a contradictory pair, but
    /// <c>ConnectorDispatchResult</c> is a public record struct with a public positional constructor and a
    /// public init-only member, so the TYPE permits them — and a default one reads as an acceptance with a
    /// null message because <c>Accepted</c> is the legacy zero value. Backfill turns an acceptance into a
    /// TERMINAL dispatched row, so it must refuse anything that is not the proven pair.
    /// </summary>
    public static TheoryData<string, ConnectorDispatchResult> NonAcknowledgements() => new()
    {
        { "default(result) — Accepted is the legacy ZERO value", default },
        { "Accepted + PossiblyDelivered", new ConnectorDispatchResult(ConnectorDispatchOutcome.Accepted, "x") { Certainty = ConnectorDeliveryCertainty.PossiblyDelivered } },
        { "Accepted + DefinitelyNotSent", new ConnectorDispatchResult(ConnectorDispatchOutcome.Accepted, "x") { Certainty = ConnectorDeliveryCertainty.DefinitelyNotSent } },
        { "TransientFailed + Acknowledged", new ConnectorDispatchResult(ConnectorDispatchOutcome.TransientFailed, "x") { Certainty = ConnectorDeliveryCertainty.Acknowledged } },
        { "PermanentRejected (real factory)", ConnectorDispatchResult.PermanentRejected() },
        { "ProtocolFailed (real factory)", ConnectorDispatchResult.ProtocolFailed() },
        { "TransientFailed (real factory)", ConnectorDispatchResult.TransientFailed() },
        { "TransientFailed + DefinitelyNotSent (real factory)", ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent) },
    };

    [Theory]
    [MemberData(nameof(NonAcknowledgements))]
    public async Task OnlyTheClosedPair_Republishes(string label, ConnectorDispatchResult result)
    {
        _ = label;
        var scripted = new ScriptedDispatcher(result);
        var rig = new Rig { Dispatcher = scripted };
        rig.Source.Put(Model, 1, Origin);

        var outcome = await rig.RunAsync();

        scripted.Calls.Should().Be(1, "exactly one attempt, whatever it answered");
        rig.History.ClaimAttempts.Should().BeEmpty("a non-acknowledgement claims nothing");
        rig.History.Marks.Should().BeEmpty("and marks nothing");
        rig.History.StateWrites.Should().BeEmpty("and moves no watermark");
        outcome.Models.Single().EventsRepublished.Should().Be(0);
        outcome.Models.Single().FailedRecords.Should().Be(1);
    }

    [Fact]
    public async Task TheProvenPair_Republishes()
    {
        var scripted = new ScriptedDispatcher(ConnectorDispatchResult.Accepted());
        var rig = new Rig { Dispatcher = scripted };
        rig.Source.Put(Model, 1, Origin);

        var outcome = await rig.RunAsync();

        scripted.Calls.Should().Be(1);
        outcome.Models.Single().EventsRepublished.Should().Be(1);
        rig.History.Marks.Should().ContainSingle().Which.Transition.Should().Be("dispatched");
    }

    /// <summary>The fixed connector-authored sentence, never the dispatcher's own message.</summary>
    [Fact]
    public async Task ANonAcknowledgement_ReportsTheFixedOdooSentence()
    {
        var rig = new Rig { Dispatcher = new ScriptedDispatcher(ConnectorDispatchResult.ProtocolFailed()) };
        rig.Source.Put(Model, 1, Origin);

        var outcome = await rig.RunAsync();

        outcome.Models.Single().Error.Should().Be(OdooInternals.Message("IngestNotAcknowledged"));
        outcome.Models.Single().Error.Should().NotBe(ConnectorDispatchMessages.ProtocolFailed);
        outcome.Models.Single().Error.Should().NotContain("ingest.test.invalid");
    }

    // ── 3. DISPATCH-FIRST OWNERSHIP, UNCHANGED ───────────────────────────────

    /// <summary>
    /// NO PRE-DISPATCH CLAIM. Backfill exists to re-emit versions a claim already records as dispatched, so
    /// taking a claim before delivery would be the Sync model, not this one.
    /// </summary>
    [Fact]
    public async Task NothingIsClaimedBeforeTheDispatch()
    {
        var rig = new Rig();
        rig.Source.Put(Model, 1, Origin);
        rig.Ingest.OnSend = () =>
        {
            rig.History.ClaimAttempts.Should().BeEmpty("the claim belongs AFTER the acknowledgement");
            rig.History.Marks.Should().BeEmpty();
        };

        await rig.RunAsync();

        rig.History.ClaimAttempts.Should().ContainSingle("and exactly one claim follows it");
    }

    [Fact]
    public async Task AnAcknowledgedRecord_ClaimsThenMarks_Once()
    {
        var rig = new Rig();
        rig.Source.Put(Model, 1, Origin);

        await rig.RunAsync();

        rig.History.ClaimAttempts.Should().ContainSingle();
        rig.History.Marks.Should().ContainSingle().Which.Should()
            .Match<(string Key, Guid Token, string Transition, bool Matched)>(
                m => m.Transition == "dispatched" && m.Matched
                  && m.Token == rig.History.ClaimAttempts[0].CandidateToken,
                "the terminal write is fenced by the claim token just acquired");
    }

    /// <summary>
    /// ACKNOWLEDGED DELIVERY STAYS ACKNOWLEDGED EVEN WHEN LOCAL BOOKKEEPING CANNOT FINISH. A claim that
    /// cannot be taken, or ownership lost before the mark, is not evidence the event was not delivered —
    /// so it must never provoke a second POST.
    /// </summary>
    /// <summary>
    /// A SECOND force_republish DELIVERS AGAIN AND CLAIMS NOTHING NEW. The first run left the record
    /// TERMINALLY dispatched, so the second run's claim is refused — and that refusal arrives AFTER the
    /// POST, which is the whole point of the mode: force_republish exists to re-emit versions a claim
    /// already records as dispatched, so dedup state must never gate delivery.
    /// </summary>
    [Fact]
    public async Task ASecondForceRepublish_DispatchesAgain_ButClaimsNothingNew()
    {
        var rig = new Rig();
        rig.Source.Put(Model, 1, Origin);

        await rig.RunAsync();
        await rig.RunAsync();

        rig.Ingest.Bodies.Should().HaveCount(2, "prior dedup state must not suppress a forced republish");
        rig.Ingest.Bodies[1].Should().Be(rig.Ingest.Bodies[0], "and the bytes are the same event");
        rig.History.ClaimAttempts.Should().HaveCount(2);
        rig.History.ClaimAttempts[1].Outcome.Should().Be(OdooClaimAcquisitionStatus.AlreadyDispatched);
        rig.History.Marks.Should().ContainSingle("the refused claim wrote nothing, and nothing re-dispatched");
    }

    /// <summary>
    /// ACKNOWLEDGED, THEN OWNERSHIP LOST BEFORE THE MARK. A competing writer steals the claim in the
    /// instant after Backfill takes it, so the fenced mark cannot match. That is a bookkeeping loss, not
    /// evidence of non-delivery, so it must warn and stop — never POST a second time.
    /// </summary>
    [Fact]
    public async Task AcknowledgedThenOwnershipLost_MarksNothing_AndDoesNotRedispatch()
    {
        var rig = new Rig();
        rig.Source.Put(Model, 1, Origin);

        var stealing = false;
        rig.History.AfterClaimAttempt = (key, acquisition) =>
        {
            if (stealing || acquisition.Status != OdooClaimAcquisitionStatus.Acquired) return;
            stealing = true;

            // The lease Backfill just took lapses, and a competing writer reclaims the record — so the
            // token Backfill is about to fence its mark with is no longer the current one.
            var taken = rig.History.Clock();
            rig.History.Clock = () => taken.AddDays(1);
            rig.History.AcquireSyncedRecordClaimAsync(
                OrgId, ConnectorId, Model, "1", key, Guid.NewGuid(), TimeSpan.FromMinutes(5),
                CancellationToken.None).GetAwaiter().GetResult();
        };

        await rig.RunAsync();

        rig.Ingest.Bodies.Should().ContainSingle("delivery happened exactly once and stays delivered");
        rig.History.Marks.Should().ContainSingle().Which.Matched.Should().BeFalse(
            "the fence held: an unowned terminal write was refused");
    }

    // ── 4. EXACTLY ONE ATTEMPT, WHATEVER HAPPENS ─────────────────────────────

    public static TheoryData<string, ConnectorDispatchResult> EveryResult() => new()
    {
        { "acknowledged", ConnectorDispatchResult.Accepted() },
        { "permanent", ConnectorDispatchResult.PermanentRejected() },
        { "protocol", ConnectorDispatchResult.ProtocolFailed() },
        { "transient/ambiguous", ConnectorDispatchResult.TransientFailed() },
        { "transient/definitely-not-sent", ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent) },
        { "default", default },
    };

    [Theory]
    [MemberData(nameof(EveryResult))]
    public async Task OneRecord_IsExactlyOneDispatch(string label, ConnectorDispatchResult result)
    {
        _ = label;
        var scripted = new ScriptedDispatcher(result);
        var rig = new Rig { Dispatcher = scripted };
        rig.Source.Put(Model, 1, Origin);

        await rig.RunAsync();

        scripted.Calls.Should().Be(1, "a re-send is a later run's decision, never a loop inside this one");
    }

    [Fact]
    public async Task ATransportThrow_IsNotRetried()
    {
        var scripted = new ScriptedDispatcher(_ => throw new HttpRequestException("transport"));
        var rig = new Rig { Dispatcher = scripted };
        rig.Source.Put(Model, 1, Origin);

        var outcome = await rig.RunAsync();

        scripted.Calls.Should().Be(1);
        outcome.Models.Single().Error.Should().Be(OdooInternals.Message("IngestNotAcknowledged"));
        rig.History.ClaimAttempts.Should().BeEmpty();
    }

    /// <summary>Caller cancellation still propagates and still unwinds nothing.</summary>
    [Fact]
    public async Task CallerCancellation_Propagates_AndWritesNothing()
    {
        using var cts = new CancellationTokenSource();
        var scripted = new ScriptedDispatcher(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var rig = new Rig { Dispatcher = scripted };
        rig.Source.Put(Model, 1, Origin);

        var act = () => rig.RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        scripted.Calls.Should().Be(1);
        rig.History.ClaimAttempts.Should().BeEmpty();
        rig.History.Marks.Should().BeEmpty();
    }

    // ── 5. THE BOUNDARY STAYS THE FRAMEWORK'S ────────────────────────────────

    /// <summary>
    /// ZERO BODY READ, THROUGH THE REAL DISPATCHER. The handler answers with content that throws on first
    /// read, so any diagnostic peek at a response body — at any status — surfaces as a failure here.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task TheVerdict_NeverReadsAResponseBody(HttpStatusCode status)
    {
        var rig = new Rig();
        rig.Ingest.Status = status;
        rig.Ingest.ExplodeOnBodyRead = true;
        rig.Source.Put(Model, 1, Origin);

        var act = () => rig.RunAsync();

        await act.Should().NotThrowAsync();
    }

    /// <summary>Platform delivery failure is not a SOURCE fault: Backfill writes no connector health at all.</summary>
    [Fact]
    public async Task ADeliveryFailure_WritesNoSourceHealth()
    {
        var rig = new Rig { Dispatcher = new ScriptedDispatcher(ConnectorDispatchResult.TransientFailed()) };
        rig.Source.Put(Model, 1, Origin);

        await rig.RunAsync();

        rig.History.StateWrites.Should().BeEmpty("no watermark, and backfill never wrote health or a run row");
    }

    // ── 6. STRUCTURAL CUTOVER GATE ───────────────────────────────────────────

    /// <summary>
    /// THE REACHABLE BACKFILL SOURCE NO LONGER OWNS A TRANSPORT. Asserted against the file because a
    /// behavioural test cannot prove the ABSENCE of a second path someone might add later.
    ///
    /// WHY THE SCOPE IS ONE EXECUTOR, AND WHY IT STAYS THAT WAY. When this was written, Sync still used the
    /// Odoo-specific ingest path — it owned <c>odoo-ingest</c> and <c>OdooTransport.SendIngestAsync</c> until
    /// O3c — so a repository-wide assertion would have been false. O3c subsequently converged Sync onto the
    /// generic dispatcher, and O4 later retired the now-dead legacy transport outright. The scope stays on
    /// this one executor regardless, because Odoo's source-side API clients legitimately speak HTTP to the
    /// tenant's instance. The assertions below are unchanged.
    /// </summary>
    [Fact]
    public void TheBackfillExecutor_HoldsNoIngestTransportOfItsOwn()
    {
        var source = File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/Odoo/OdooBackfillExecutor.cs"));

        source.Should().Contain("IConnectorRawEventDispatcher", "backfill dispatches through the framework");

        source.Should().NotContain("OdooTransport.SendIngestAsync");
        source.Should().NotContain("OdooIngestClient");
        source.Should().NotContain("IngestBaseUrl");
        source.Should().NotContain("HttpRequestMessage");
        source.Should().NotContain("/v1/events");
        source.Should().NotContain("IHttpClientFactory");
    }

    /// <summary>Locates the orqentra-api project root from the test output directory.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    // ── Harness ──────────────────────────────────────────────────────────────

    /// <summary>
    /// A dispatcher that answers with EXACTLY the result a test names — including pairs no production
    /// factory produces. This is the only place such values exist, and it is why the consumer can be
    /// hardened against the public type rather than against the factories alone.
    /// </summary>
    private sealed class ScriptedDispatcher : IConnectorRawEventDispatcher
    {
        private readonly Func<ConnectorRawEvent, ConnectorDispatchResult> _answer;

        public ScriptedDispatcher(ConnectorDispatchResult result) => _answer = _ => result;
        public ScriptedDispatcher(Func<ConnectorRawEvent, ConnectorDispatchResult> answer) => _answer = answer;

        public int Calls { get; private set; }

        /// <summary>H1c-F3: the fence each dispatch carried.</summary>
        public List<ConnectorEventTypeFence> Fences { get; } = [];

        public Task<ConnectorDispatchResult> DispatchAsync(
            ConnectorRawEvent rawEvent, ConnectorEventTypeFence fence, ConnectorRequestProvenance provenance,
            CancellationToken ct = default)
        {
            Calls++;
            Fences.Add(fence);
            return Task.FromResult(_answer(rawEvent));
        }
    }

    /// <summary>Captures the exact bytes that reached ingest, which is the only place identity is visible.</summary>
    private sealed class CapturingIngest : IHttpClientFactory
    {
        private readonly Handler _handler;
        public CapturingIngest() => _handler = new Handler(this);

        public List<string> Bodies { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Accepted;
        public bool ExplodeOnBodyRead { get; set; }
        public Action? OnSend { get; set; }

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        private sealed class Handler(CapturingIngest owner) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                owner.OnSend?.Invoke();
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                lock (owner.Bodies) owner.Bodies.Add(body);

                var response = new HttpResponseMessage(owner.Status);
                if (owner.ExplodeOnBodyRead) response.Content = new ExplodingContent();
                return response;
            }
        }

        private sealed class ExplodingContent : HttpContent
        {
            protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
                => throw new InvalidOperationException("the dispatch verdict must never read a response body");
            protected override bool TryComputeLength(out long length) { length = 0; return false; }
            protected override Task<Stream> CreateContentReadStreamAsync()
                => throw new InvalidOperationException("the dispatch verdict must never read a response body");
        }
    }

    private sealed class Rig
    {
        private readonly InMemorySecretStore _secrets = new();

        public Rig()
        {
            Reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);
            _secrets.StoreSecretAsync(Reference, "api_key", "fixture-not-a-real-credential").GetAwaiter().GetResult();
        }

        public StatefulOdooSource Source { get; } = new();

        /// <summary>
        /// A record whose NUMBERS can expose a serializer change, inserted through the fixture's existing
        /// <c>customize</c> hook so every value still flows through the real adapter accessors.
        ///
        /// WHY THESE VALUES. The identity preimage contains <c>JSON.stringify(payload)</c>, so a number's
        /// SERIALIZED SPELLING is part of the event's identity — and the spellings that survive a naive
        /// reserialization are exactly the ones that prove nothing. `sale.order` maps its two money fields
        /// through <c>GetDouble</c> and has no <c>decimal</c>- or <c>long</c>-typed field, so these are the
        /// strongest values the REAL mapping path can carry:
        ///
        ///   * record 1 <c>amount_total</c> = 0.1 + 0.2 — the classic binary artifact. It serializes as
        ///     0.30000000000000004 and collapses to 0.3 under any shortened numeric format.
        ///   * record 1 <c>amount_untaxed</c> = 1234567890.1234567 — seventeen significant digits, which a
        ///     round-trip through a lower-precision format silently truncates.
        ///   * record 2 <c>amount_total</c> = 9007199254740992 — 2^53, the largest integer a double holds
        ///     exactly. It must appear as a bare integer literal, not in exponential form.
        ///   * record 2 <c>amount_untaxed</c> = 1E-07 — small magnitude, where the serializer's choice
        ///     between decimal and exponential notation becomes visible.
        /// </summary>
        public void PutNumericallyRichRecord(int id) =>
            Source.Put(Model, id, Origin, customize: r =>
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
        public InMemoryOdooSyncHistoryRepository History { get; } = new();
        public InMemoryEventRepository Events { get; } = new();
        public CapturingIngest Ingest { get; } = new();
        public CredentialReference Reference { get; }

        /// <summary>Null means "use the real generic dispatcher over <see cref="Ingest"/>".</summary>
        public IConnectorRawEventDispatcher? Dispatcher { get; init; }

        /// <summary>
        /// The pre-cutover document for a record, produced by the REAL adapter and serialized exactly as
        /// the executor did before O3b. This is the characterization baseline, not a hand-written literal.
        /// </summary>
        public string ExpectedPreCutoverBody(int id)
        {
            OdooAdapterRegistry.TryGet(Model, out var adapter).Should().BeTrue();
            var record = Source.Get(Model, id);
            var mapped = adapter!.MapRecord(record, ConnectorId.ToString(), OrgId, null, null);
            mapped.Should().NotBeNull();
            return JsonSerializer.SerializeToElement(
                mapped!.Payload, new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetRawText();
        }

        public Task<OdooBackfillResult> RunAsync(CancellationToken ct = default)
        {
            var executor = new OdooBackfillExecutor(
                _secrets, new FixedClientFactory(Source), History, Events,
                Dispatcher ?? OdooBackfillDispatchHarness.Real(Ingest),
                NullLogger<OdooBackfillExecutor>.Instance, new ManualClock(), OdooScanLimits.Default);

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
                    Mode = ConnectorBackfillMode.ForceRepublish,
                    DryRun = false,
                    Plan = new OdooBackfillPlan
                    {
                        Models = [Model],
                        Warnings = [],
                        AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                    },
                },
                TestEventTypeFences.One,
                ct);
        }
    }
}
