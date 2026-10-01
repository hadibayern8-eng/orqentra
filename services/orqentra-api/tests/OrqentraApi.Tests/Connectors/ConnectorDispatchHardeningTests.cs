using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O3a — THE HARDENED GENERIC DISPATCH BOUNDARY.
///
/// WHAT THESE PROVE, AND WHY THEY ARE GENERIC RATHER THAN ODOO TESTS. O3a does not converge Odoo; it makes
/// the shared boundary safe enough for Odoo to converge onto in O3b/O3c. Every rule below is therefore
/// asserted against the GENERIC dispatcher, because a generic unit test is the stronger proof: it holds for
/// the second connector and the fifth, not only for the one that happened to need it first.
///
/// THE FOUR THINGS A CLAIM-OWNING CALLER NEEDS, which the pre-O3a contract could not express:
///   1. exactly 202 is acceptance — already true, and pinned here against regression;
///   2. whether a FAILED dispatch transmitted anything (delivery certainty);
///   3. whether CANCELLATION happened before or after the send began;
///   4. that its event's downstream identity did not change underneath it.
/// </summary>
public sealed class ConnectorDispatchHardeningTests
{
    // ── Harness ──────────────────────────────────────────────────────────────

    /// <summary>
    /// A handler that answers, throws, or stalls — and COUNTS ATTEMPTS, because "exactly one HTTP attempt
    /// per DispatchAsync" is itself one of the invariants under test.
    /// </summary>
    private sealed class DispatchHandler : HttpMessageHandler
    {
        private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _answer;

        public int Attempts { get; private set; }
        public List<string> Bodies { get; } = [];
        public List<Uri> Uris { get; } = [];
        public List<string?> AuthorizationHeaders { get; } = [];

        public DispatchHandler Status(HttpStatusCode status, string body = "{}")
        {
            _answer = (_, _) => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
            return this;
        }

        /// <summary>A response whose body THROWS on first read — proof the verdict never touches it.</summary>
        public DispatchHandler StatusWithUnreadableBody(HttpStatusCode status)
        {
            _answer = (_, _) => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new ExplodingContent(),
            });
            return this;
        }

        public DispatchHandler Throw(Exception ex)
        {
            _answer = (_, _) => Task.FromException<HttpResponseMessage>(ex);
            return this;
        }

        /// <summary>
        /// Does not answer until the token it was given is cancelled.
        ///
        /// THE STALL IS BOUNDED AND CANCELLATION IS SWALLOWED, on purpose. An unbounded stall that rethrows
        /// from a background continuation becomes an UNOBSERVED task exception the moment a test stops
        /// awaiting it, and an unobserved exception takes the whole test host down — which reads as "crashed",
        /// not as the clean named failure a probe is supposed to produce. The bound is far above any deadline
        /// under test, so it never decides a healthy run.
        /// </summary>
        public DispatchHandler Stall()
        {
            _answer = async (_, token) =>
            {
                try { await Task.Delay(TimeSpan.FromSeconds(60), token); }
                catch (OperationCanceledException) { }

                token.ThrowIfCancellationRequested();
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            };
            return this;
        }

        /// <summary>Cancels <paramref name="cts"/> once the send has been entered, then stalls.</summary>
        public DispatchHandler CancelOnceSendingThenStall(CancellationTokenSource cts)
        {
            _answer = async (_, token) =>
            {
                await cts.CancelAsync();

                try { await Task.Delay(TimeSpan.FromSeconds(60), token); }
                catch (OperationCanceledException) { }

                token.ThrowIfCancellationRequested();
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            };
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Attempts++;
            Uris.Add(request.RequestUri!);
            AuthorizationHeaders.Add(request.Headers.Authorization?.ToString());
            if (request.Content is not null)
                Bodies.Add(await request.Content.ReadAsStringAsync(CancellationToken.None));

            return await _answer!(request, cancellationToken);
        }
    }

    private sealed class ExplodingContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => throw new InvalidOperationException("the dispatch verdict must never read a response body");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
            => throw new InvalidOperationException("the dispatch verdict must never read a response body");
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Captures what actually reached the logging pipeline, rendered text and structure alike.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(string Rendered, Exception? Exception, object? State)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((formatter(state, exception), exception, state));
    }

    private static ConnectorRawEvent Event(
        DateTimeOffset? eventTime = null, string? wire = null) => new ConnectorRawEvent
        {
            OrganizationId = "0bcb0000-0000-4000-8000-0000000000a1",
            ConnectorId    = Guid.Parse("0bcb0000-0000-4000-8000-000000000001"),
            EventTime      = eventTime ?? new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero),
            SourceCategory = "erp",
            SourceSystem   = "odoo",
            SourceRaw      = "sale.order/42",
            Payload        = new JsonObject { ["_source_event_type"] = "order_created" },
        }.WithWire(wire);

    private static ConnectorRawEventDispatcher Dispatcher(
        DispatchHandler handler,
        ILogger<ConnectorRawEventDispatcher>? logger = null,
        TimeSpan? deadline = null)
        => new(new SingleClientFactory(handler),
               Options.Create(new ConnectorIngestOptions { IngestBaseUrl = "http://ingest.internal:3001" }),
               new TestIngestServiceTokens(),
               logger ?? NullLogger<ConnectorRawEventDispatcher>.Instance,
               deadline);

    // ── 1. EXACT 202 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Exactly202_IsAcknowledged()
    {
        var handler = new DispatchHandler().Status(HttpStatusCode.Accepted);

        var result = await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted);
        result.Certainty.Should().Be(ConnectorDeliveryCertainty.Acknowledged);
    }

    /// <summary>
    /// EVERY OTHER STATUS IS CONSERVATIVE ABOUT DELIVERY. A status means SOMETHING answered, and ingest has
    /// no try/catch around its producer, so a refusal never proves the broker did not persist the batch.
    /// Only a transport proof may ever say DefinitelyNotSent — with ONE contracted exception: since H1c-F3, 409 on the
    /// event endpoint is the ingest fence refusal, which ingest issues before any publish (pinned separately in
    /// EventTypeFencePropagationTests), so it is deliberately absent from this theory.
    /// </summary>
    [Theory]
    [InlineData(200)] [InlineData(201)] [InlineData(204)] [InlineData(206)]
    [InlineData(301)] [InlineData(302)] [InlineData(307)] [InlineData(308)]
    [InlineData(400)] [InlineData(401)] [InlineData(403)] [InlineData(404)]
    [InlineData(422)] [InlineData(429)]
    [InlineData(500)] [InlineData(502)] [InlineData(503)] [InlineData(504)]
    public async Task EveryNon202Status_IsNotAccepted_AndNeverProvesNonDelivery(int status)
    {
        var handler = new DispatchHandler().Status((HttpStatusCode)status);

        var result = await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().NotBe(ConnectorDispatchOutcome.Accepted,
            "only 202 evidences the durable accept-and-publish contract");
        result.Certainty.Should().NotBe(ConnectorDeliveryCertainty.DefinitelyNotSent,
            "an endpoint answered, so non-delivery is not proven");
        result.Certainty.Should().NotBe(ConnectorDeliveryCertainty.Acknowledged);
    }

    /// <summary>
    /// THE FACTORIES ARE THE INVARIANT. The type is a public record struct with a public positional
    /// constructor and a public init-only certainty, so the compiler cannot forbid a contradictory pair —
    /// what makes the pairing trustworthy is that EVERY production result comes from one of these four
    /// factories. This pins each pairing so a future edit cannot quietly decouple them.
    /// </summary>
    [Fact]
    public void EveryProductionFactory_PairsItsOutcomeWithATruthfulCertainty()
    {
        ConnectorDispatchResult.Accepted().Outcome.Should().Be(ConnectorDispatchOutcome.Accepted);
        ConnectorDispatchResult.Accepted().Certainty.Should().Be(ConnectorDeliveryCertainty.Acknowledged);

        ConnectorDispatchResult.PermanentRejected().Certainty
            .Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered, "the boundary ANSWERED");
        ConnectorDispatchResult.ProtocolFailed().Certainty
            .Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered, "the boundary ANSWERED");
        ConnectorDispatchResult.TransientFailed().Certainty
            .Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered, "the conservative default");

        // Acknowledged is reachable ONLY through Accepted().
        foreach (var result in new[]
                 {
                     ConnectorDispatchResult.PermanentRejected(),
                     ConnectorDispatchResult.ProtocolFailed(),
                     ConnectorDispatchResult.TransientFailed(),
                     ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent),
                 })
        {
            result.Outcome.Should().NotBe(ConnectorDispatchOutcome.Accepted);
            result.Certainty.Should().NotBe(ConnectorDeliveryCertainty.Acknowledged);
        }
    }

    /// <summary>
    /// A DEFAULT IS NOT A VERDICT, AND THIS PINS THE TRAP RATHER THAN PRETENDING IT AWAY.
    /// <see cref="ConnectorDispatchOutcome.Accepted"/> is its enum's zero value, so a zero-initialized
    /// struct reads as ACCEPTED with a null message — which a claim-owning caller would turn into a terminal
    /// MarkDispatched. Nothing in production constructs one; this test exists so that if a future caller ever
    /// introduces a `default` path, the danger is already documented and discoverable rather than surprising.
    /// </summary>
    [Fact]
    public void ADefaultConstructedResult_IsNotAVerdict_AndReadsAsAcceptedWhichIsWhyNothingMayProduceOne()
    {
        var uninitialized = default(ConnectorDispatchResult);

        uninitialized.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted,
            "Accepted is the zero value — a default is the most dangerous possible reading, not a safe one");
        uninitialized.Certainty.Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered);
        uninitialized.Message.Should().BeNull();

        // The contradiction is the point: a genuine acceptance always carries Acknowledged.
        ConnectorDispatchResult.Accepted().Certainty.Should().NotBe(uninitialized.Certainty);
    }

    // ── 2. TRANSPORT CERTAINTY ───────────────────────────────────────────────

    private static HttpRequestException Transport(HttpRequestError error, Exception? inner = null)
        => new(error, "transport", inner);

    [Fact]
    public async Task NameResolutionFailure_ProvesNothingWasSent()
    {
        var handler = new DispatchHandler().Throw(Transport(HttpRequestError.NameResolutionError));

        (await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Certainty
            .Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent,
                "no address was resolved, so no connection was attempted");
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused)]
    [InlineData(SocketError.AddressNotAvailable)]
    public async Task ADirectConnectAttemptFailure_ProvesNothingWasSent(SocketError code)
    {
        var handler = new DispatchHandler().Throw(
            Transport(HttpRequestError.ConnectionError, new SocketException((int)code)));

        (await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Certainty
            .Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent,
                "the connection never reached ESTABLISHED, so no application byte was written");
    }

    /// <summary>
    /// THE DELIBERATELY EXCLUDED CODES. Each can occur on a SEND over an already-connected socket, so none
    /// is proof on its own — admitting them would trade a delay for a duplicate.
    /// </summary>
    [Theory]
    [InlineData(SocketError.HostUnreachable)]
    [InlineData(SocketError.NetworkUnreachable)]
    [InlineData(SocketError.ConnectionReset)]
    [InlineData(SocketError.ConnectionAborted)]
    [InlineData(SocketError.TimedOut)]
    [InlineData(SocketError.Shutdown)]
    [InlineData(SocketError.OperationAborted)]
    public async Task AnUnprovenSocketCode_StaysAmbiguous(SocketError code)
    {
        var handler = new DispatchHandler().Throw(
            Transport(HttpRequestError.ConnectionError, new SocketException((int)code)));

        (await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Certainty
            .Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered);
    }

    /// <summary>
    /// DEPTH IS EVIDENCE THAT SOMETHING ELSE HANDLED THE FAILURE FIRST, and that something may itself have
    /// been mid-exchange. The classifier reads the DIRECT inner exception and never walks the chain.
    /// </summary>
    [Fact]
    public async Task ANestedConnectionRefused_IsNotProof()
    {
        var nested = new IOException("wrapped", new SocketException((int)SocketError.ConnectionRefused));
        var handler = new DispatchHandler().Throw(
            Transport(HttpRequestError.ConnectionError, nested));

        (await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Certainty
            .Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered,
                "chain walking would trust a wrapper's shape to rule out the post-send case");
    }

    [Theory]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.ProxyTunnelError)]
    [InlineData(HttpRequestError.HttpProtocolError)]
    [InlineData(HttpRequestError.ResponseEnded)]
    [InlineData(HttpRequestError.InvalidResponse)]
    [InlineData(HttpRequestError.Unknown)]
    public async Task EveryOtherTransportError_StaysAmbiguous(HttpRequestError error)
    {
        var handler = new DispatchHandler().Throw(Transport(error));

        (await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Certainty
            .Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered);
    }

    [Fact]
    public async Task AConnectionErrorWithNoInnerSocketException_StaysAmbiguous()
    {
        var handler = new DispatchHandler().Throw(Transport(HttpRequestError.ConnectionError));

        (await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Certainty
            .Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered);
    }

    /// <summary>
    /// A transport failure is TRANSIENT whatever its certainty: certainty answers "may it have arrived",
    /// not "what should happen to the record". Business Central reads only the outcome and is unaffected.
    /// </summary>
    [Fact]
    public async Task TransportFailures_StayTransient_WhateverTheirCertainty()
    {
        var refused = new DispatchHandler().Throw(
            Transport(HttpRequestError.ConnectionError, new SocketException((int)SocketError.ConnectionRefused)));
        var reset = new DispatchHandler().Throw(
            Transport(HttpRequestError.ConnectionError, new SocketException((int)SocketError.ConnectionReset)));

        (await Dispatcher(refused).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Outcome
            .Should().Be(ConnectorDispatchOutcome.TransientFailed);
        (await Dispatcher(reset).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Outcome
            .Should().Be(ConnectorDispatchOutcome.TransientFailed);
    }

    // ── 3. CANCELLATION ──────────────────────────────────────────────────────

    [Fact]
    public async Task CallerCancellationBeforeTheSend_PropagatesAndProvesNothingWasSent()
    {
        var handler = new DispatchHandler().Status(HttpStatusCode.Accepted);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System, cts.Token));

        thrown.IsDispatchCancellation().Should().BeTrue();
        thrown.CertaintyOf().Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent);
        handler.Attempts.Should().Be(0, "the send was never entered");
    }

    /// <summary>
    /// CANCELLED ONCE THE SEND WAS UNDER WAY. The handler cancels the caller's token from INSIDE the send,
    /// which is the only way to place cancellation unambiguously after the send began — no wall-clock timing
    /// is involved, so this cannot flake under a loaded CI machine.
    /// </summary>
    [Fact]
    public async Task CallerCancellationAfterTheSendBegan_PropagatesButStaysAmbiguous()
    {
        using var cts = new CancellationTokenSource();
        var handler = new DispatchHandler().CancelOnceSendingThenStall(cts);

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System, cts.Token));

        thrown.IsDispatchCancellation().Should().BeTrue();
        thrown.CertaintyOf().Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered,
            "once the request is under way, nothing observable proves it was not accepted");
        handler.Attempts.Should().Be(1);
    }

    /// <summary>
    /// A cancelled caller keeps receiving a CANCELLATION. Turning it into an ordinary failure result would
    /// let a caller read "you stopped me" as "the platform refused", and would break every existing
    /// catch (OperationCanceledException) written against this boundary.
    /// </summary>
    [Fact]
    public async Task CallerCancellation_IsNeverReturnedAsAnOrdinaryResult()
    {
        var handler = new DispatchHandler().Status(HttpStatusCode.Accepted);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── 4. THE DISPATCHER'S OWN DEADLINE ─────────────────────────────────────

    /// <summary>
    /// THE WATCHDOG IS NOT THE ASSERTION — it is the difference between a failing test and a hanging one.
    /// The handler stalls until its token fires, so if the dispatcher's deadline were ever deleted nothing
    /// would ever complete and these two tests would hang the whole run rather than fail it.
    ///
    /// IT IS A CALLER TOKEN, NOT A `WaitAsync` — deliberately. Abandoning the task would leave the handler's
    /// infinite delay running with nothing to cancel it; cancelling the CALLER ends the dispatch for real, so
    /// the run stays clean. It is orders of magnitude longer than the 50 ms deadline under test, so it can
    /// never decide a healthy run, and it exists only so a MISSING deadline is REPORTED as a failure.
    /// </summary>
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task TheOwnDeadline_EndsTheDispatch_AsAnAmbiguousTransientResult()
    {
        var handler = new DispatchHandler().Stall();
        using var watchdog = new CancellationTokenSource(Watchdog);

        var result = await Dispatcher(handler, deadline: TimeSpan.FromMilliseconds(50))
            .DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System, watchdog.Token);

        result.Outcome.Should().Be(ConnectorDispatchOutcome.TransientFailed);
        result.Certainty.Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered,
            "the timer says no ANSWER arrived, which is not evidence the request did not");
        watchdog.IsCancellationRequested.Should().BeFalse(
            "the dispatcher's own deadline must be what ended this, not the watchdog");
    }

    /// <summary>
    /// THE OWN DEADLINE IS NOT CALLER CANCELLATION. If the dispatcher let its own timer surface as a
    /// cancellation, a caller would unwind a record it should have counted and classified.
    /// </summary>
    [Fact]
    public async Task TheOwnDeadline_IsNotReportedAsCallerCancellation()
    {
        var handler = new DispatchHandler().Stall();
        using var cts = new CancellationTokenSource(Watchdog);

        var act = () => Dispatcher(handler, deadline: TimeSpan.FromMilliseconds(50))
            .DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System, cts.Token);

        await act.Should().NotThrowAsync();
        cts.IsCancellationRequested.Should().BeFalse(
            "the 50 ms dispatcher deadline must win long before the watchdog");
    }

    // ── 5. ONE TIMER, ONE ATTEMPT ────────────────────────────────────────────

    /// <summary>
    /// The production client carries NO timeout of its own, so the dispatcher's linked deadline is the only
    /// timer. A second one would race it to classify the same stall — and the client's timer surfaces as a
    /// bare cancellation carrying no delivery evidence at all.
    /// </summary>
    [Fact]
    public void TheDispatcherOwnsExactlyOneDeadline_AndItIsFifteenSeconds()
        => ConnectorRawEventDispatcher.DispatchDeadline.Should().Be(TimeSpan.FromSeconds(15));

    [Fact]
    public async Task OneDispatch_IsExactlyOneHttpAttempt()
    {
        var handler = new DispatchHandler().Status(HttpStatusCode.ServiceUnavailable);

        await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        handler.Attempts.Should().Be(1, "there is no same-run retry; a later run re-sends the same key");
    }

    [Fact]
    public async Task ATransportFailure_IsNotRetried()
    {
        var handler = new DispatchHandler().Throw(Transport(HttpRequestError.ConnectionError));

        await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        handler.Attempts.Should().Be(1);
    }

    // ── 6. ZERO RESPONSE-BODY READ ───────────────────────────────────────────

    [Theory]
    [InlineData(202)] [InlineData(200)] [InlineData(400)] [InlineData(500)] [InlineData(307)]
    public async Task TheVerdict_NeverTouchesTheResponseBody(int status)
    {
        var handler = new DispatchHandler().StatusWithUnreadableBody((HttpStatusCode)status);

        var act = () => Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        await act.Should().NotThrowAsync(
            "the verdict is the status line; a body that throws on read must never be reached");
    }

    // ── 7. PRIVACY ───────────────────────────────────────────────────────────

    /// <summary>
    /// NO EXCEPTION OBJECT REACHES THE LOGGER, and no sentinel from the transport failure reaches the
    /// rendered text, the structured state or the returned result. HttpRequestException.ToString() prints
    /// inner exceptions, and the inner here names the INTERNAL ingest address — classify then drop.
    /// </summary>
    [Fact]
    public async Task ATransportFailure_LeaksNothingIntoAnySink()
    {
        const string Sentinel = "SENTINEL-ingest.internal-3001-secret";
        var logger = new CapturingLogger<ConnectorRawEventDispatcher>();
        var handler = new DispatchHandler().Throw(
            new HttpRequestException(
                HttpRequestError.ConnectionError,
                Sentinel,
                new SocketException((int)SocketError.ConnectionRefused)));

        var result = await Dispatcher(handler, logger).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        logger.Entries.Should().NotBeEmpty();
        logger.Entries.Should().OnlyContain(e => e.Exception == null,
            "an exception object prints its inner exceptions, which name the internal destination");

        foreach (var entry in logger.Entries)
        {
            entry.Rendered.Should().NotContain(Sentinel);
            entry.Rendered.Should().NotContain("ingest.internal");
            entry.Rendered.Should().NotContain("3001");
            entry.State!.ToString().Should().NotContain(Sentinel);
        }

        result.Message.Should().NotContain(Sentinel);
        result.Message.Should().Be(ConnectorDispatchMessages.TransientFailed);
    }

    [Fact]
    public async Task ADeadlineExpiry_LogsNoExceptionObject()
    {
        var logger = new CapturingLogger<ConnectorRawEventDispatcher>();
        var handler = new DispatchHandler().Stall();

        await Dispatcher(handler, logger, TimeSpan.FromMilliseconds(50)).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        logger.Entries.Should().OnlyContain(e => e.Exception == null);
    }

    [Fact]
    public async Task AStatusRefusal_LogsTheStatusButNeverTheDestination()
    {
        var logger = new CapturingLogger<ConnectorRawEventDispatcher>();
        var handler = new DispatchHandler().StatusWithUnreadableBody(HttpStatusCode.InternalServerError);

        await Dispatcher(handler, logger).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        logger.Entries.Should().OnlyContain(e => e.Exception == null);
        logger.Entries.Should().Contain(e => e.Rendered.Contains("500"),
            "the status integer is the input the exact-202 rule is decided from");
        logger.Entries.Should().NotContain(e => e.Rendered.Contains("ingest.internal"));
    }

    // ── 8. EVENT_TIME IDENTITY ───────────────────────────────────────────────

    private static async Task<string> EventTimeOnTheWire(ConnectorRawEvent rawEvent)
    {
        var handler = new DispatchHandler().Status(HttpStatusCode.Accepted);
        await Dispatcher(handler).DispatchAsync(rawEvent, TestEventTypeFences.One, ConnectorRequestProvenance.System);
        return JsonDocument.Parse(handler.Bodies.Single())
            .RootElement.GetProperty("event_time").GetString()!;
    }

    /// <summary>
    /// THE PLATFORM DEFAULT IS UNCHANGED BY O3a. Business Central passes no wire text, so its bytes are
    /// exactly what they were before this slice — which is why O3a needed no Business Central edit.
    /// </summary>
    [Fact]
    public async Task WithNoWireText_TheDefaultMillisecondFormat_IsUnchanged()
        => (await EventTimeOnTheWire(Event()))
            .Should().Be("2026-03-01T10:00:00.500Z");

    /// <summary>
    /// THE TWO REPRESENTATIONS ODOO EMITS TODAY, both preserved byte-for-byte. They denote the SAME INSTANT
    /// and differ only in spelling — which is exactly why no enum over the typed timestamp could reproduce
    /// them: parsing either one back into a DateTimeOffset yields a zero offset and loses the distinction.
    /// </summary>
    [Theory]
    [InlineData("2026-03-01T10:00:00.5000000Z")]
    [InlineData("2026-03-01T10:00:00.5000000+00:00")]
    public async Task WithWireText_TheExactBytesSurvive(string wire)
        => (await EventTimeOnTheWire(Event(wire: wire)))
            .Should().Be(wire, "ingest hashes this string verbatim into the event's downstream identity");

    /// <summary>
    /// THE POINT OF THE WHOLE MECHANISM, stated as a test. Identical instant, identical connector, identical
    /// payload — and three different <c>event_time</c> strings, each of which orqentra-ingest would hash into
    /// a DIFFERENT source_idempotency_key. This is what silently canonicalizing Odoo would have cost.
    /// </summary>
    [Fact]
    public async Task TheSameInstant_HasThreeDistinctWireSpellings_AndEachIsADistinctEventIdentity()
    {
        var instant = new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero);

        var platform = await EventTimeOnTheWire(Event(instant));
        var odooZ    = await EventTimeOnTheWire(Event(instant, "2026-03-01T10:00:00.5000000Z"));
        var odooOff  = await EventTimeOnTheWire(Event(instant, "2026-03-01T10:00:00.5000000+00:00"));

        new[] { platform, odooZ, odooOff }.Should().OnlyHaveUniqueItems(
            "the ingest idempotency preimage uses event_time verbatim, so a spelling IS an identity");

        // Same instant, three spellings — the divergence is textual, never temporal.
        foreach (var text in new[] { platform, odooZ, odooOff })
        {
            DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind)
                .UtcTicks.Should().Be(instant.UtcTicks);
        }
    }

    // ── 9. EVENT_TIME VALIDATION — FAIL CLOSED ───────────────────────────────

    [Fact]
    public async Task AWireTextNamingADifferentInstant_FailsClosed()
    {
        var act = () => EventTimeOnTheWire(
            Event(new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero),
                  "2026-03-01T10:00:01.5000000Z"));

        await act.Should().ThrowAsync<InvalidOperationException>(
            "the typed instant is the meaning; the wire text is only its agreed spelling");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-timestamp")]
    [InlineData("2026-03-01 10:00:00.5000000Z")]
    [InlineData("01/03/2026 10:00:00")]
    public async Task AMalformedWireText_FailsClosed(string wire)
    {
        var act = () => EventTimeOnTheWire(Event(wire: wire));

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>
    /// THE HOLE THE PRE-COMMIT REVIEW FOUND. The `K` format specifier MATCHES AN EMPTY OFFSET, so a
    /// timestamp carrying no timezone at all parses — and is handed the HOST's local offset. A zero-offset
    /// rule alone therefore rejects it on a developer machine at UTC+03 and ACCEPTS it in a container whose
    /// local zone is UTC, which is where this service actually runs. Downstream an ISO-8601 string with no
    /// designator is read as LOCAL time, so the instant and the derived idempotency key would both be wrong.
    ///
    /// The designator is now checked against the TEXT, so this outcome cannot depend on where the process runs.
    /// </summary>
    /// THE ASSERTION NAMES THE RULE, AND THAT IS WHAT MAKES IT HOST-INDEPENDENT. Merely asserting "it
    /// throws" would pass on a UTC+03 developer machine even with the designator check deleted, because the
    /// zero-offset rule would catch it by accident — and would then pass on a UTC runner too, with the hole
    /// wide open. Requiring the DESIGNATOR refusal specifically fails on every host if the check is removed.
    [Theory]
    [InlineData("2026-03-01T10:00:00.5000000")]
    [InlineData("2026-03-01T10:00:00")]
    public void AWireTextWithNoTimezoneDesignator_FailsClosed_WhateverTheHostTimezone(string wire)
    {
        var instant = new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero);

        var act = () => ConnectorDispatchInternals.ValidateWire(wire, instant);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*explicit UTC designator*",
                "the refusal must come from the DESIGNATOR rule, not incidentally from the zero-offset rule "
                + "on a host that happens not to be UTC");
    }

    /// <summary>A negative non-zero offset is UTC-equivalent in instant but not in spelling.</summary>
    [Fact]
    public void AWireTextWithANegativeOffset_FailsClosed()
    {
        var instant = new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero);

        var act = () => ConnectorDispatchInternals.ValidateWire("2026-03-01T09:00:00.5000000-01:00", instant);

        act.Should().Throw<InvalidOperationException>();
    }

    /// <summary>Precision beyond the closed format set is refused rather than silently truncated.</summary>
    [Fact]
    public void AWireTextWithExcessFractionalPrecision_FailsClosed()
    {
        var instant = new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero);

        var act = () => ConnectorDispatchInternals.ValidateWire("2026-03-01T10:00:00.50000000Z", instant);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ANonUtcWireText_FailsClosed()
    {
        // 11:00+01:00 IS the same instant as 10:00Z, so this is rejected for its OFFSET, not its value:
        // the platform contract is UTC, and admitting local spellings would make identity ambiguous.
        var act = () => EventTimeOnTheWire(
            Event(new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero),
                  "2026-03-01T11:00:00.5000000+01:00"));

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task AnOversizedWireText_FailsClosed()
    {
        var act = () => EventTimeOnTheWire(Event(wire: new string('9', 200)));

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>A refusal names the RULE, never the offending value: this text can reach a log.</summary>
    [Fact]
    public void ARefusal_NeverEchoesTheOffendingValue()
    {
        const string Sentinel = "SENTINEL-0000000-payloadish";

        var act = () => ConnectorDispatchInternals.ValidateWire(Sentinel, DateTimeOffset.UtcNow);

        act.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().NotContain(Sentinel);
    }

    // ── 10. ENVELOPE AND IDENTITY PARITY ─────────────────────────────────────

    [Fact]
    public async Task TheEnvelope_KeepsItsExactFieldsAndOrder()
    {
        var handler = new DispatchHandler().Status(HttpStatusCode.Accepted);

        await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        var body = JsonDocument.Parse(handler.Bodies.Single()).RootElement;
        body.EnumerateObject().Select(p => p.Name).Should().Equal(
            "organization_id", "connector_id", "event_time", "source_category",
            "source_system", "source_raw", "payload");

        body.GetProperty("organization_id").GetString()
            .Should().Be("0bcb0000-0000-4000-8000-0000000000a1");
        body.GetProperty("connector_id").GetString()
            .Should().Be("0bcb0000-0000-4000-8000-000000000001");
        body.GetProperty("source_system").GetString().Should().Be("odoo");
        body.GetProperty("source_category").GetString().Should().Be("erp");
        body.GetProperty("source_raw").GetString().Should().Be("sale.order/42");
    }

    [Fact]
    public async Task ADispatch_CarriesTheServiceTokenAsBearer()
    {
        // INVERTED by Item 12, S5a. O3a sent nothing because ingest enforced nothing; ingest now requires a
        // service token, and the ONE generic dispatcher sends it — no connector holds one.
        var handler = new DispatchHandler().Status(HttpStatusCode.Accepted);

        await Dispatcher(handler).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        handler.Uris.Single().ToString().Should().Be("http://ingest.internal:3001/v1/events");
        handler.AuthorizationHeaders.Single().Should().Be($"Bearer {TestIngestServiceTokens.Token}");
    }
}
