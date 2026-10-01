using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE OPERATION'S REQUEST ID CROSSES THE INGEST BOUNDARY AS <c>X-Request-Id</c> — AND NOTHING ELSE DOES.
///
/// The dispatcher reads only <see cref="ConnectorRequestProvenance.RequestId"/>, forwards it verbatim when it is
/// canonical, omits it otherwise (orqentra-ingest then mints its own), never mints one itself and never sends the
/// provenance address. One dispatch is still exactly one POST.
/// </summary>
public sealed class ConnectorRequestIdPropagationTests
{
    private const string Address = "203.0.113.7";

    private static ConnectorRawEvent Event(string sourceRaw = "salesOrders/0bc50000-0000-4000-8000-0000000005a1") => new()
    {
        OrganizationId = "0bcb0000-0000-4000-8000-0000000000a1",
        ConnectorId = Guid.Parse("0bcb0000-0000-4000-8000-000000000001"),
        EventTime = new DateTimeOffset(2026, 3, 1, 10, 0, 0, 500, TimeSpan.Zero),
        SourceCategory = "erp",
        SourceSystem = "dynamics365_business_central",
        SourceRaw = sourceRaw,
        Payload = new JsonObject { ["_source_event_type"] = "sales_order_upserted" },
    };

    private static (ConnectorRawEventDispatcher Dispatcher, RecordingHttpHandler Http, CapturingLogger<ConnectorRawEventDispatcher> Logs)
        Build()
    {
        var http = new RecordingHttpHandler();
        var logs = new CapturingLogger<ConnectorRawEventDispatcher>();

        return (new ConnectorRawEventDispatcher(
            new PlainClientFactory(http),
            Options.Create(new ConnectorIngestOptions { IngestBaseUrl = "http://ingest.internal:3001" }),
            new TestIngestServiceTokens(),
            logs), http, logs);
    }

    private static string[] RequestIdHeaders(HttpRequestMessage request)
        => request.Headers.TryGetValues("X-Request-Id", out var values) ? values.ToArray() : [];

    [Theory]
    [InlineData("req-op-R")]
    [InlineData("3f1d2c4e-1111-4222-8333-944455556666")]
    [InlineData("MiXeD.Case:Id_42")]
    public async Task ACanonicalRequestId_IsSentAsExactlyOneXRequestIdHeader_Verbatim(string id)
    {
        var (dispatcher, http, _) = Build();
        http.Respond(HttpStatusCode.Accepted, "{}");

        var result = await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance(id, Address));

        result.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted);
        http.Requests.Should().ContainSingle("one dispatch is exactly one POST");
        RequestIdHeaders(http.Requests[0]).Should().Equal(id);
    }

    [Fact]
    public async Task SystemProvenance_SendsNoRequestIdHeader_AndTheDispatcherNeverMintsOne()
    {
        var (dispatcher, http, _) = Build();
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        RequestIdHeaders(http.Requests.Single()).Should().BeEmpty("orqentra-ingest mints for a non-HTTP caller");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A, B")]
    [InlineData("a\tb")]
    [InlineData("café")]
    public async Task ANonCanonicalRequestId_IsOmitted_NeverForwardedOrRewritten(string invalid)
    {
        var (dispatcher, http, _) = Build();
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance(invalid, Address));

        RequestIdHeaders(http.Requests.Single()).Should().BeEmpty();
    }

    [Fact]
    public async Task AnOverlongRequestId_IsOmitted()
    {
        var (dispatcher, http, _) = Build();
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance(new string('a', 129), Address));

        RequestIdHeaders(http.Requests.Single()).Should().BeEmpty();
    }

    [Fact]
    public async Task TheProvenanceAddress_IsNeverTransmitted_InAnyHeaderOrTheBody()
    {
        var (dispatcher, http, _) = Build();
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance("req-op-R", Address));

        var request = http.Requests.Single();
        request.Headers.ToString().Should().NotContain(Address);
        http.Bodies.Single().Should().NotContain(Address);
        // Header names are case-insensitive (.NET spells this known header "X-Request-ID" on the wire).
        request.Headers.Select(h => h.Key.ToUpperInvariant()).Should().BeEquivalentTo(
            ["AUTHORIZATION", "X-REQUEST-ID", "X-ORQENTRA-EVENT-TYPE-FENCE"],
            "the dispatcher adds exactly its credential, the operation's request id and (H1c-F3) the run's fence");
    }

    [Fact]
    public async Task TheRequestId_NeverEntersTheBody_SoEventIdentityAndIdempotencyAreUnchanged()
    {
        var (withId, withIdHttp, _) = Build();
        var (withoutId, withoutIdHttp, _) = Build();
        withIdHttp.Respond(HttpStatusCode.Accepted, "{}");
        withoutIdHttp.Respond(HttpStatusCode.Accepted, "{}");

        await withId.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance("req-op-R", Address));
        await withoutId.DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        withIdHttp.Bodies.Single().Should().Be(withoutIdHttp.Bodies.Single(),
            "the request id is transport metadata; the event bytes ingest hashes are identical");
        withIdHttp.Bodies.Single().Should().NotContain("req-op-R");
    }

    [Fact]
    public async Task OneOperation_ManyEvents_EveryDispatchCarriesTheSameRequestId_WhileEventsStayDistinct()
    {
        var (dispatcher, http, _) = Build();
        for (var i = 0; i < 3; i++) http.Respond(HttpStatusCode.Accepted, "{}");
        var operation = new ConnectorRequestProvenance("req-op-R", Address);

        foreach (var n in new[] { 1, 2, 3 })
            await dispatcher.DispatchAsync(Event($"salesOrders/0bc50000-0000-4000-8000-00000000000{n}"), TestEventTypeFences.One, operation);

        http.Requests.Should().HaveCount(3);
        http.Requests.Select(RequestIdHeaders).Should().AllSatisfy(ids => ids.Should().Equal("req-op-R"));
        http.Bodies.Distinct().Should().HaveCount(3, "each event keeps its own identity");
    }

    [Fact]
    public async Task ALaterOperation_CarriesItsOwnRequestId_NeverTheEarlierOne()
    {
        var (dispatcher, http, _) = Build();
        http.Respond(HttpStatusCode.ServiceUnavailable, "{}");
        http.Respond(HttpStatusCode.Accepted, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance("req-run-1", Address));
        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance("req-run-2", Address));

        http.Requests.Select(RequestIdHeaders).Should().BeEquivalentTo(
            new[] { new[] { "req-run-1" }, new[] { "req-run-2" } }, o => o.WithStrictOrdering());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.OK)]
    public async Task AFailedDispatch_LogsTheOperationRequestId_AndNeverTheAddress(HttpStatusCode status)
    {
        var (dispatcher, http, logs) = Build();
        http.Respond(status, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance("req-op-R", Address));

        var warning = logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject;
        warning.Template.Should().Contain("request_id={RequestId}");
        warning.PropertyValues.Should().Contain("req-op-R");
        logs.Entries.Should().AllSatisfy(e =>
        {
            e.Rendered.Should().NotContain(Address);
            e.Exception.Should().BeNull();
        });
    }

    [Fact]
    public async Task ATransportFailure_LogsTheOperationRequestId()
    {
        var (dispatcher, http, logs) = Build();
        http.RespondTransportFailure();

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance("req-op-R", Address));

        logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning)
            .Which.PropertyValues.Should().Contain("req-op-R");
    }

    [Fact]
    public async Task ANonCanonicalRequestId_IsNeverLogged()
    {
        var (dispatcher, http, logs) = Build();
        http.Respond(HttpStatusCode.ServiceUnavailable, "{}");

        await dispatcher.DispatchAsync(Event(), TestEventTypeFences.One, new ConnectorRequestProvenance("CANARY id, with spaces", Address));

        logs.Entries.Should().AllSatisfy(e => e.Rendered.Should().NotContain("CANARY"));
    }
}
