using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>
/// ITEM 12, S5a — THE AUTHENTICATED DISPATCH SEQUENCE.
///
/// The dispatcher obtains ONE service token before building the ingest request, inside the single dispatch
/// deadline; every failure to obtain one is provably before the send; after the send, classification is
/// exactly what it was; and nothing — not an ingest 401, not a 403 — triggers a second token or a second POST.
/// </summary>
public sealed class ConnectorDispatchAuthenticationTests
{
    private const string TokenCanary = "CANARYdispatchtoken71e2";

    private static ConnectorRawEvent Event(string organizationId = S4.OrgA) => new()
    {
        OrganizationId = organizationId,
        ConnectorId = Guid.Parse(S4.OrgC),
        EventTime = DateTimeOffset.UnixEpoch,
        SourceCategory = "erp",
        SourceSystem = "odoo",
        SourceRaw = "sale.order",
        Payload = new JsonObject { ["x"] = 1 },
    };

    /// <summary>A scripted provider: records every call, answers as told, can block until released.</summary>
    private sealed class ScriptedProvider(Func<string, IngestServiceTokenResult> answer) : IIngestServiceTokenProvider
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public TaskCompletionSource? Gate { get; init; }

        public async Task<IngestServiceTokenResult> GetAsync(string organizationId, CancellationToken ct = default)
        {
            Calls.Enqueue(organizationId);
            if (Gate is { } gate)
                await gate.Task.WaitAsync(ct);
            return answer(organizationId);
        }

        public static ScriptedProvider Granting() => new(org => IngestServiceTokenResult.Acquired(
            new IngestServiceToken(S4.Jws(TokenCanary), org, DateTimeOffset.MaxValue)));
    }

    private sealed class CountingIngest(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        public ConcurrentQueue<(string? Scheme, string? Parameter)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Enqueue((request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter));
            return respond(request, ct);
        }

        public static CountingIngest Answering(HttpStatusCode status)
            => new((_, _) => Task.FromResult(new HttpResponseMessage(status)));
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static ConnectorRawEventDispatcher Dispatcher(
        HttpMessageHandler ingest, IIngestServiceTokenProvider tokens,
        S4LogSink<ConnectorRawEventDispatcher>? log = null, TimeSpan? deadline = null)
        => new(new Factory(ingest),
            Options.Create(new ConnectorIngestOptions { IngestBaseUrl = "http://127.0.0.1:3001" }),
            tokens, log ?? new S4LogSink<ConnectorRawEventDispatcher>(), deadline);

    // ── The header ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnAcquiredToken_IsSentAsBearer_ExactlyOnce_AndOnly202IsAcknowledged()
    {
        var tokens = ScriptedProvider.Granting();
        var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);

        var result = await Dispatcher(ingest, tokens).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted);
        result.Certainty.Should().Be(ConnectorDeliveryCertainty.Acknowledged);
        tokens.Calls.Should().Equal(S4.OrgA);
        ingest.Requests.Should().ContainSingle().Which.Should().Be(("Bearer", S4.Jws(TokenCanary)));
    }

    // ── Failures before the send: nothing reaches ingest ──────────────────────────────────────────

    [Theory]
    [InlineData(IngestServiceTokenFailure.Transport)]
    [InlineData(IngestServiceTokenFailure.Timeout)]
    [InlineData(IngestServiceTokenFailure.RateLimited)]
    [InlineData(IngestServiceTokenFailure.Unavailable)]
    public async Task ATransientAcquisitionFailure_IsTransientFailedDefinitelyNotSent_WithZeroIngestRequests(
        IngestServiceTokenFailure kind)
    {
        var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);

        var result = await Dispatcher(ingest, new ScriptedProvider(_ => IngestServiceTokenResult.Failed(kind)))
            .DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent));
        ingest.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IngestServiceTokenFailure.BadRequest)]
    [InlineData(IngestServiceTokenFailure.CredentialsRejected)]
    [InlineData(IngestServiceTokenFailure.Forbidden)]
    [InlineData(IngestServiceTokenFailure.NotFound)]
    [InlineData(IngestServiceTokenFailure.Redirected)]
    [InlineData(IngestServiceTokenFailure.UnexpectedStatus)]
    [InlineData(IngestServiceTokenFailure.MalformedResponse)]
    [InlineData(IngestServiceTokenFailure.InvalidExpiry)]
    [InlineData(IngestServiceTokenFailure.ResponseTooLarge)]
    [InlineData(IngestServiceTokenFailure.NonCanonicalOrganization)]
    [InlineData(IngestServiceTokenFailure.ConfigurationInvalid)]
    [InlineData(IngestServiceTokenFailure.CredentialBackoff)]
    public async Task ADeploymentAcquisitionFailure_IsProtocolFailedBeforeSend_WithZeroIngestRequests(
        IngestServiceTokenFailure kind)
    {
        var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);

        var result = await Dispatcher(ingest, new ScriptedProvider(_ => IngestServiceTokenResult.Failed(kind)))
            .DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.ProtocolFailedBeforeSend());
        result.Outcome.Should().Be(ConnectorDispatchOutcome.ProtocolFailed);
        result.Certainty.Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent);
        ingest.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task EveryFailureKind_IsCovered_AndNoneIsAccepted()
    {
        foreach (var kind in Enum.GetValues<IngestServiceTokenFailure>())
        {
            var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);
            var result = await Dispatcher(ingest, new ScriptedProvider(_ => IngestServiceTokenResult.Failed(kind)))
                .DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

            result.Outcome.Should().NotBe(ConnectorDispatchOutcome.Accepted, kind.ToString());
            result.Certainty.Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent, kind.ToString());
            ingest.Requests.Should().BeEmpty(kind.ToString());
        }
    }

    [Fact]
    public async Task CallerCancellationDuringAcquisition_IsTypedCancellation_DefinitelyNotSent()
    {
        var tokens = new ScriptedProvider(_ => throw new InvalidOperationException("never reached"))
        { Gate = new TaskCompletionSource() };
        var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Dispatcher(ingest, tokens).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System, caller.Token));

        thrown.IsDispatchCancellation().Should().BeTrue("the dispatcher's own certainty-carrying cancellation");
        thrown.CertaintyOf().Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent);
        ingest.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheDispatchDeadline_FiringDuringAcquisition_IsDefinitelyNotSent()
    {
        var tokens = new ScriptedProvider(_ => throw new InvalidOperationException("never reached"))
        { Gate = new TaskCompletionSource() };
        var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);

        var result = await Dispatcher(ingest, tokens, deadline: TimeSpan.FromMilliseconds(100)).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent));
        ingest.Requests.Should().BeEmpty();
    }

    // ── After the send: the existing conservative rules, one POST, no replay ─────────────────────

    [Theory]
    [InlineData(401, ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(403, ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(404, ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(200, ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(201, ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(204, ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(400, ConnectorDispatchOutcome.PermanentRejected, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(413, ConnectorDispatchOutcome.PermanentRejected, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(429, ConnectorDispatchOutcome.TransientFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(500, ConnectorDispatchOutcome.TransientFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(503, ConnectorDispatchOutcome.TransientFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    [InlineData(307, ConnectorDispatchOutcome.TransientFailed, ConnectorDeliveryCertainty.PossiblyDelivered)]
    public async Task AfterTheSend_TheExistingClassificationHolds_WithOneTokenAndOnePost(
        int status, ConnectorDispatchOutcome outcome, ConnectorDeliveryCertainty certainty)
    {
        var tokens = ScriptedProvider.Granting();
        var ingest = CountingIngest.Answering((HttpStatusCode)status);

        var result = await Dispatcher(ingest, tokens).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().Be(outcome);
        result.Certainty.Should().Be(certainty, "an HTTP answer never proves non-delivery");
        tokens.Calls.Should().ContainSingle("an ingest 401/403 never triggers a second token");
        ingest.Requests.Should().ContainSingle("one dispatch is exactly one POST — no refresh-and-replay");
    }

    [Fact]
    public async Task TheDeadlineAfterTheSend_StaysPossiblyDelivered()
    {
        var ingest = new CountingIngest(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        });

        var result = await Dispatcher(ingest, ScriptedProvider.Granting(), deadline: TimeSpan.FromMilliseconds(150))
            .DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.PossiblyDelivered));
        ingest.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task ATransportFailureAfterTheSend_KeepsTheTransportClassification()
    {
        var ingest = new CountingIngest((_, _) => throw new HttpRequestException("reset"));

        var result = await Dispatcher(ingest, ScriptedProvider.Granting()).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().Be(ConnectorDispatchOutcome.TransientFailed);
        result.Certainty.Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered);
    }

    // ── The real provider and client, in process ──────────────────────────────────────────────────

    [Fact]
    public async Task TheRealProviderAndClient_AttachIamsToken_AndReuseItAcrossDispatches()
    {
        var iam = S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws(TokenCanary)));
        var provider = new CachingIngestServiceTokenProvider(S4Factory.Client(iam));
        var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);
        var dispatcher = Dispatcher(ingest, provider);

        (await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Should().Be(ConnectorDispatchResult.Accepted());
        (await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Should().Be(ConnectorDispatchResult.Accepted());

        iam.Seen.Should().ContainSingle("the second dispatch reuses the cached organization token");
        ingest.Requests.Should().HaveCount(2).And.OnlyContain(r => r.Parameter == S4.Jws(TokenCanary));
    }

    [Fact]
    public async Task ANonCanonicalOrganization_NeverReachesIamOrIngest()
    {
        var iam = S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws()));
        var ingest = CountingIngest.Answering(HttpStatusCode.Accepted);

        var result = await Dispatcher(ingest, new CachingIngestServiceTokenProvider(S4Factory.Client(iam)))
            .DispatchAsync(Event(S4.OrgA.ToUpperInvariant()), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.ProtocolFailedBeforeSend());
        iam.Seen.Should().BeEmpty();
        ingest.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheTokenAndTheSecret_NeverReachTheDispatcherLog()
    {
        var log = new S4LogSink<ConnectorRawEventDispatcher>();
        var iam = S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws(TokenCanary)));
        var provider = new CachingIngestServiceTokenProvider(S4Factory.Client(iam));

        foreach (var status in new[] { 202, 401, 403, 503, 400 })
            await Dispatcher(CountingIngest.Answering((HttpStatusCode)status), provider, log).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);
        await Dispatcher(CountingIngest.Answering(HttpStatusCode.Accepted),
            new ScriptedProvider(_ => IngestServiceTokenResult.Failed(IngestServiceTokenFailure.CredentialsRejected)), log)
            .DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        log.Entries.Should().NotBeEmpty("anti-vacuity: the dispatcher did log");
        log.All.Should().NotContain(TokenCanary).And.NotContain(S4.SecretCanary).And.NotContain("Bearer");
    }
}
