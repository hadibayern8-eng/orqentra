using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The generic raw-event dispatcher — the connector → orqentra-ingest boundary.
///
/// THE CENTRAL RULE: acceptance is HTTP 202 and nothing else. The ingest service awaits its Kafka
/// publish before answering 202, so 202 is the only status that evidences durable queueing; any other
/// 2xx is a protocol surprise, and treating it as success would mark a record dispatched that may never
/// have been published. Everything else classifies by BLAME: the event's content, the deployment, or a
/// temporary condition.
/// </summary>
public sealed class ConnectorRawEventDispatcherTests
{
    private static ConnectorRawEvent Event() => new()
    {
        OrganizationId = "0bcb0000-0000-4000-8000-0000000000a1",
        ConnectorId = Guid.Parse("0bcb0000-0000-4000-8000-000000000001"),
        EventTime = new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero),
        SourceCategory = "erp",
        SourceSystem = "dynamics365_business_central",
        SourceRaw = "salesOrders/0bc50000-0000-4000-8000-0000000005a1",
        Payload = new JsonObject { ["_source_event_type"] = "sales_order_upserted" },
    };

    private static (ConnectorRawEventDispatcher Dispatcher, RecordingHttpHandler Http) Build(
        string? baseUrl = "http://ingest.internal:3001")
    {
        var http = new RecordingHttpHandler();

        return (new ConnectorRawEventDispatcher(
            new PlainClientFactory(http),
            Options.Create(new ConnectorIngestOptions { IngestBaseUrl = baseUrl }),
            new TestIngestServiceTokens(),
            NullLogger<ConnectorRawEventDispatcher>.Instance), http);
    }

    [Fact]
    public async Task A202_IsAccepted_AndIsPostedToTheConfiguredEventsEndpoint()
    {
        var (dispatcher, http) = Build();
        http.Respond(HttpStatusCode.Accepted, """{"event_id":"x","source_idempotency_key":"y"}""");

        var result = await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted);
        var request = http.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.RequestUri!.ToString().Should().Be("http://ingest.internal:3001/v1/events");
        // INVERTED by Item 12, S5a: ingest now authenticates, and the dispatcher sends the provider's token.
        request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        request.Headers.Authorization.Parameter.Should().Be(TestIngestServiceTokens.Token);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.PartialContent)]
    public async Task AnyOtherSuccessStatus_IsAProtocolFailure_NeverAcceptance(HttpStatusCode status)
    {
        var (dispatcher, http) = Build();
        http.Respond(status, "{}");

        (await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Outcome
            .Should().Be(ConnectorDispatchOutcome.ProtocolFailed,
                "only 202 evidences the durable accept-and-publish contract");
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    public async Task AContentRejection_IsPermanent(HttpStatusCode status)
    {
        var (dispatcher, http) = Build();
        http.Respond(status, """{"statusCode":400,"message":["bad"]}""");

        (await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Outcome
            .Should().Be(ConnectorDispatchOutcome.PermanentRejected);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task ADeploymentRefusal_IsAProtocolFailure_NeverPermanentAgainstTheRecord(HttpStatusCode status)
    {
        var (dispatcher, http) = Build();
        http.Respond(status, "{}");

        (await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Outcome
            .Should().Be(ConnectorDispatchOutcome.ProtocolFailed,
                "the claim ledger has no delete, so an endpoint fault must never poison records permanently");
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData((HttpStatusCode)429)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ATemporaryCondition_IsTransient(HttpStatusCode status)
    {
        var (dispatcher, http) = Build();
        http.Respond(status, "{}");

        (await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Outcome
            .Should().Be(ConnectorDispatchOutcome.TransientFailed);
    }

    [Fact]
    public async Task ATransportFailure_IsTransient()
    {
        var (dispatcher, http) = Build();
        http.RespondTransportFailure();

        (await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System)).Outcome
            .Should().Be(ConnectorDispatchOutcome.TransientFailed);
    }

    [Fact]
    public async Task CallerCancellation_Propagates_AndIsNeverClassified()
    {
        var (dispatcher, http) = Build();
        http.RespondWithStalledBody();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = () => dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TheSerializedEvent_IsExactlyTheIngestContract_InAFixedOrder()
    {
        var (dispatcher, http) = Build();
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        var body = JsonDocument.Parse(http.Bodies.Single()).RootElement;
        body.EnumerateObject().Select(p => p.Name).Should().Equal(
            "organization_id", "connector_id", "event_time", "source_category",
            "source_system", "source_raw", "payload");

        body.GetProperty("event_time").GetString().Should().Be("2026-03-01T10:00:00.500Z");
        body.GetProperty("connector_id").GetString().Should().Be("0bcb0000-0000-4000-8000-000000000001");
    }

    [Fact]
    public async Task TheSameEvent_AlwaysSerializesToTheSameBytes()
    {
        var (dispatcher, http) = Build();
        http.Respond(HttpStatusCode.Accepted, "{}");
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);
        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        http.Bodies[0].Should().Be(http.Bodies[1],
            "a retry of the same version must let the boundary's own idempotency key absorb it");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnUnconfiguredDestination_FailsLoudly_WithoutSendingAnything(string? baseUrl)
    {
        // Startup validation normally makes this unreachable; a hand-constructed dispatcher must still
        // refuse rather than post to nowhere.
        var (dispatcher, http) = Build(baseUrl);

        var act = () => dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        await act.Should().ThrowAsync<InvalidOperationException>();
        http.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData("http://ingest.internal:3001", "http://ingest.internal:3001/v1/events")]
    [InlineData("http://ingest.internal:3001/", "http://ingest.internal:3001/v1/events")]
    [InlineData("https://orqentra-ingest.orqentra-prod.svc.cluster.local",
        "https://orqentra-ingest.orqentra-prod.svc.cluster.local/v1/events")]
    public async Task TheEventsRoute_IsAppendedExactlyOnce_ToTheConfiguredBase(string baseUrl, string expected)
    {
        var (dispatcher, http) = Build(baseUrl);
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        http.Requests.Single().RequestUri!.ToString().Should().Be(expected);
    }
}
