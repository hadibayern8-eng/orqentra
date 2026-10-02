using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O1b — THE PAGING PRIMITIVES ON THEIR OWN: the raw write_date cursor format, the closed terminal prefix,
/// the scanner's refusal of a source that ignores what it was asked, and each client's handling of an explicit order.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class OdooPagedExtractionTests
{
    // ══ The source cursor format ═══════════════════════════════════════════════

    [Theory]
    [InlineData("2026-03-01 12:00:00", true)]
    [InlineData("2026-03-01T12:00:00", false)]
    [InlineData("2026-03-01T12:00:00Z", false)]
    [InlineData("2026-03-01 12:00:00.5", false)]
    [InlineData("2026-3-01 12:00:00", false)]
    [InlineData("2026-13-01 12:00:00", false)]
    [InlineData("", false)]
    [InlineData("not a date at all!!", false)]
    public void AStoredWatermark_IsTrustedOnlyInTheExactApprovedShape(string value, bool trusted)
    {
        OdooSourceTime.TryParseWatermark(value, out var second).Should().Be(trusted);
        if (trusted) OdooSourceTime.ToSource(second).Should().Be(value);
    }

    [Fact]
    public void ANullWatermark_IsNotTrusted()
        => OdooSourceTime.TryParseWatermark(null, out _).Should().BeFalse();

    [Theory]
    [InlineData("2026-03-01 12:00:00", "2026-03-01 12:00:00")]
    [InlineData("2026-03-01 12:00:00.999999", "2026-03-01 12:00:00")]
    public void ARowWriteDate_IsFlooredToItsSecond(string raw, string expected)
    {
        OdooSourceTime.TryParseRowWriteDate(raw, out var second).Should().BeTrue();
        OdooSourceTime.ToSource(second).Should().Be(expected);
        second.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(20260301)]
    public void ARowWriteDate_ThatIsNotASourceString_IsRefused(object raw)
        => OdooSourceTime.TryParseRowWriteDate(raw, out _).Should().BeFalse();

    [Fact]
    public void OnlyThePagingOrders_AreSupported()
    {
        OdooSourceOrder.IsSupported("write_date asc, id asc").Should().BeTrue();
        OdooSourceOrder.IsSupported("write_date desc, id desc").Should().BeTrue();
        OdooSourceOrder.IsSupported("id asc").Should().BeTrue();
        OdooSourceOrder.IsSupported("id desc").Should().BeTrue();
        OdooSourceOrder.IsSupported("create_date asc").Should().BeFalse();
        OdooSourceOrder.IsSupported("id desc; drop").Should().BeFalse();
        OdooSourceOrder.IsSupported(null).Should().BeFalse();
    }

    [Fact]
    public void PagedExtraction_IsVerifiedForSearchReadProtocols_AndNotForJson2()
    {
        OdooPagedExtraction.IsVerifiedFor(OdooApiMode.XmlRpc).Should().BeTrue();
        OdooPagedExtraction.IsVerifiedFor(OdooApiMode.LegacyJsonRpc).Should().BeTrue();
        OdooPagedExtraction.IsVerifiedFor(OdooApiMode.Json2).Should().BeFalse();
        OdooPagedExtraction.IsVerifiedFor(OdooApiMode.Auto).Should().BeFalse();
    }

    // ══ The closed terminal prefix ════════════════════════════════════════════

    private static DateTime S(int second) => new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(second);

    [Fact]
    public void ASecond_BecomesTheCandidate_OnlyOnceItIsClosed()
    {
        var prefix = new OdooTerminalPrefix();
        prefix.Observe(S(1), true);
        prefix.ClosedTerminalThrough.Should().BeNull("second 1 may still have unread rows");

        prefix.Observe(S(2), true);
        prefix.ClosedTerminalThrough.Should().Be(S(1));

        prefix.CloseThrough(S(2));
        prefix.ClosedTerminalThrough.Should().Be(S(2));
    }

    [Fact]
    public void TheFirstNonTerminalRow_FreezesTheCandidate_ForTheRestOfTheScan()
    {
        var prefix = new OdooTerminalPrefix();
        prefix.Observe(S(1), true);
        prefix.Observe(S(2), true);
        prefix.Observe(S(2), false);
        prefix.Observe(S(3), true);
        prefix.CloseThrough(S(9));

        prefix.ClosedTerminalThrough.Should().Be(S(1), "the second holding the non-terminal row is never passed");
        prefix.Broken.Should().BeTrue();
    }

    [Fact]
    public void ACloseForAnEarlierSecond_DoesNotCloseALaterOpenSecond()
    {
        var prefix = new OdooTerminalPrefix();
        prefix.Observe(S(5), true);
        prefix.CloseThrough(S(4));
        prefix.ClosedTerminalThrough.Should().BeNull();
    }

    [Fact]
    public void RowsOutOfSourceOrder_AreABug_NotAQuietRegression()
    {
        var prefix = new OdooTerminalPrefix();
        prefix.Observe(S(5), true);
        var act = () => prefix.Observe(S(4), true);
        act.Should().Throw<InvalidOperationException>();
    }

    // ══ The scanner refuses a source that ignores the request ════════════════

    private static Dictionary<string, object?> Row(int id, string writeDate) =>
        new(StringComparer.Ordinal) { ["id"] = id, ["write_date"] = writeDate };

    private static OdooScanSource Source(IOdooApiClient client) =>
        new(client, "db", 7, "key", "sale.order", ["id", "write_date"]);

    private static OdooWindowScanner Scanner(IOdooApiClient client, int pageSize = 3) =>
        new(Source(client), null, S(100), OdooScanLimits.Default with { PageSize = pageSize },
            new ManualClock(), new ManualClock().GetUtcNow());

    private static async Task<(OdooWindowScanner Scanner, List<OdooScanBatch> Batches)> DrainAsync(OdooWindowScanner scanner)
    {
        var batches = new List<OdooScanBatch>();
        await foreach (var batch in scanner.ReadAsync(CancellationToken.None)) batches.Add(batch);
        return (scanner, batches);
    }

    [Fact]
    public async Task AProbeThatIgnoresItsLimit_IsAProtocolError()
    {
        var client = new ScriptedClient(_ => [Row(1, "2026-03-01 00:00:05"), Row(2, "2026-03-01 00:00:04")]);

        var probe = await OdooWindowScanner.ProbeAsync(Source(client), null, null, CancellationToken.None);

        probe.Success.Should().BeFalse();
        probe.Failure.Should().Be(OdooScanStop.ProtocolError);
    }

    [Fact]
    public async Task AMainPageOutOfOrder_StopsTheScan_WithNothingReleased()
    {
        var client = new ScriptedClient(_ => [Row(1, "2026-03-01 00:00:05"), Row(2, "2026-03-01 00:00:04")]);

        var (scanner, batches) = await DrainAsync(Scanner(client));

        scanner.Stop.Should().Be(OdooScanStop.ProtocolError);
        batches.Should().BeEmpty();
    }

    [Fact]
    public async Task AMainPageBeyondTheCutoff_IsAProtocolError()
    {
        var client = new ScriptedClient(_ => [Row(1, "2026-03-01 00:01:40")]);   // == cutoff S(100)

        var (scanner, _) = await DrainAsync(Scanner(client));

        scanner.Stop.Should().Be(OdooScanStop.ProtocolError);
    }

    [Fact]
    public async Task ACohortWithoutAStrictIdKeyset_IsAProtocolError()
    {
        var calls = 0;
        var client = new ScriptedClient(request =>
        {
            calls++;
            return request.Order == OdooSourceOrder.WriteDateAscIdAsc
                ? [Row(1, "2026-03-01 00:00:01"), Row(2, "2026-03-01 00:00:02"), Row(3, "2026-03-01 00:00:02")]
                : [Row(3, "2026-03-01 00:00:02"), Row(2, "2026-03-01 00:00:02")];
        });

        var (scanner, batches) = await DrainAsync(Scanner(client));

        scanner.Stop.Should().Be(OdooScanStop.ProtocolError);
        batches.Should().ContainSingle("only the complete earlier second was released").Which.ClosesThrough.Should().Be(S(1));
    }

    [Fact]
    public async Task ARowWithoutAUsableWriteDate_IsAProtocolError()
    {
        var client = new ScriptedClient(_ => [new Dictionary<string, object?> { ["id"] = 1, ["write_date"] = false }]);

        var (scanner, _) = await DrainAsync(Scanner(client));

        scanner.Stop.Should().Be(OdooScanStop.ProtocolError);
    }

    [Fact]
    public async Task ASourceFailure_StopsTheScan_WithTheClientsError()
    {
        var client = new ScriptedClient(_ => null);

        var (scanner, _) = await DrainAsync(Scanner(client));

        scanner.Stop.Should().Be(OdooScanStop.SourceError);
        scanner.Error.Should().Be(ScriptedClient.FailureText);
    }

    [Fact]
    public async Task EveryPage_CountsTowardTheCeiling_MainAndCohortAlike()
    {
        var client = new ScriptedClient(request => request.Order == OdooSourceOrder.WriteDateAscIdAsc
            ? [Row(1, "2026-03-01 00:00:01"), Row(2, "2026-03-01 00:00:02"), Row(3, "2026-03-01 00:00:02")]
            : [Row(2, "2026-03-01 00:00:02"), Row(3, "2026-03-01 00:00:02"), Row(4, "2026-03-01 00:00:02")]);
        var scanner = new OdooWindowScanner(Source(client), null, S(100),
            OdooScanLimits.Default with { PageSize = 3, MaxPagesPerModel = 2 }, new ManualClock(), new ManualClock().GetUtcNow());

        var (_, batches) = await DrainAsync(scanner);

        scanner.Stop.Should().Be(OdooScanStop.PageCeiling);
        scanner.PagesFetched.Should().Be(2);
        batches.Last().ClosesThrough.Should().BeNull("the cohort was not proven complete");
    }

    // ══ Clients: an explicit order ════════════════════════════════════════════

    [Fact]
    public async Task TheXmlRpcClient_SendsTheRequestedOrderDomainAndLimit()
    {
        var http = new CapturingHttp("""
            <?xml version="1.0"?><methodResponse><params><param><value><array><data></data></array></value></param></params></methodResponse>
            """);
        var client = new OdooXmlRpcClient("https://odoo.example.com", http,
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        var result = await client.FetchRecordsAsync("db", 7, "key", "sale.order",
            [["write_date", ">=", "2026-03-01 00:00:00"], ["id", ">", 200]], ["id", "write_date"],
            200, OdooSourceOrder.WriteDateAscIdAsc);

        result.Success.Should().BeTrue();
        var body = http.Bodies.Single();
        body.Should().Contain("<name>order</name><value><string>write_date asc, id asc</string></value>");
        body.Should().Contain("<name>limit</name><value><int>200</int></value>");
        body.Should().Contain("<string>write_date</string></value><value><string>&gt;=</string></value><value><string>2026-03-01 00:00:00</string>");
        body.Should().Contain("<string>id</string></value><value><string>&gt;</string></value><value><int>200</int>");
        body.Should().NotContain("id desc");
    }

    [Fact]
    public async Task TheLegacyJsonRpcClient_SendsTheRequestedOrder()
    {
        var http = new CapturingHttp("""{"jsonrpc":"2.0","id":1,"result":[]}""");
        var client = new OdooLegacyJsonRpcClient("https://odoo.example.com", http,
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        var result = await client.FetchRecordsAsync("db", 7, "key", "sale.order",
            [["id", ">", 5]], ["id", "write_date"], 200, OdooSourceOrder.IdAsc);

        result.Success.Should().BeTrue();
        using var doc = JsonDocument.Parse(http.Bodies.Single());
        var kwargs = doc.RootElement.GetProperty("params").GetProperty("kwargs");
        kwargs.GetProperty("order").GetString().Should().Be("id asc");
        kwargs.GetProperty("limit").GetInt32().Should().Be(200);
        doc.RootElement.GetProperty("params").GetProperty("args")[0][0][2].GetInt32().Should().Be(5);
    }

    [Theory]
    [InlineData(OdooApiMode.XmlRpc)]
    [InlineData(OdooApiMode.LegacyJsonRpc)]
    [InlineData(OdooApiMode.Json2)]
    public async Task AnUnsupportedOrder_IsRefusedBeforeAnyRequest(string mode)
    {
        var http = new CapturingHttp("{}");
        var client = new OdooApiClientFactory(http, OdooHttpDeadlines.Default, OdooResponseLimits.Default)
            .Create("https://odoo.example.com", mode);

        var result = await client.FetchRecordsAsync("db", 7, "key", "sale.order", null, ["id"], 10, "name asc");

        result.Success.Should().BeFalse();
        http.Bodies.Should().BeEmpty();
    }

    [Fact]
    public async Task TheJson2Client_RefusesThePagingOrders_BeforeAnyRequest()
    {
        var http = new CapturingHttp("[]");
        var client = new OdooJson2Client("https://odoo.example.com", http,
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        var result = await client.FetchRecordsAsync("db", 7, "key", "sale.order", null, ["id"], 200, OdooSourceOrder.WriteDateAscIdAsc);

        result.Success.Should().BeFalse();
        result.Error.Should().Be(OdooPagedExtraction.UnverifiedModeReason);
        http.Bodies.Should().BeEmpty();
        http.Requests.Should().Be(0);
    }

    // ── Doubles ───────────────────────────────────────────────────────────────

    private sealed record ScriptedRequest(IReadOnlyList<object[]>? Domain, int Limit, string Order);

    private sealed class ScriptedClient(Func<ScriptedRequest, IReadOnlyList<IReadOnlyDictionary<string, object?>>?> answer) : IOdooApiClient
    {
        public const string FailureText = "scripted source failure";
        public string ApiMode => OdooApiMode.XmlRpc;

        public Task<OdooFetchRecordsResult> FetchRecordsAsync(string db, int uid, string apiKey, string model,
            IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields, int limit, string order, CancellationToken ct = default)
        {
            var rows = answer(new ScriptedRequest(domain, limit, order));
            return Task.FromResult(rows is null
                ? new OdooFetchRecordsResult(false, [], FailureText)
                : new OdooFetchRecordsResult(true, rows, null));
        }

        public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OdooFetchResult> FetchSaleOrdersAsync(string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ModelDiscoveryInfo> DiscoverModelAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class CapturingHttp(string responseBody) : IHttpClientFactory
    {
        private readonly Handler _handler = new(responseBody);
        public List<string> Bodies => _handler.Bodies;
        public int Requests => _handler.Requests;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        private sealed class Handler(string responseBody) : HttpMessageHandler
        {
            public List<string> Bodies { get; } = [];
            public int Requests { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests++;
                if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(responseBody, Encoding.UTF8) };
            }
        }
    }
}
