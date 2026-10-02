using System.Net;
using System.Text;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Tests for OdooXmlRpcClient using fake HTTP handlers that return canned XML-RPC responses.
/// No real Odoo instance required.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class OdooXmlRpcClientTests
{
    private const string BaseUrl = "https://odoo.example.com";

    /// <summary>
    /// The production sentence for a catalog constant. O2c's failure catalog is INTERNAL to `OrqentraApi`, so
    /// this reads the real constant by reflection rather than asking production to be public or pasting a copy
    /// here that could drift.
    /// </summary>
    private static string Msg(string constantName) => OdooInternals.Message(constantName);


    // Standard fields used in tests that call FetchSaleOrdersAsync
    private static readonly IReadOnlyList<string> AllSaleOrderFields =
    [
        "id", "name", "state", "date_order", "write_date",
        "partner_id", "amount_total", "currency_id", "warehouse_id",
        "team_id", "user_id", "order_line",
    ];

    private static readonly IReadOnlyList<string> CoreSaleOrderFields =
    [
        "id", "name", "state", "date_order", "write_date", "partner_id", "amount_total",
    ];

    // ── XML-RPC response fixtures ─────────────────────────────────────────────

    // authenticate → uid=1
    private const string AuthSuccessResponse = """
        <?xml version="1.0"?>
        <methodResponse>
          <params><param><value><int>1</int></value></param></params>
        </methodResponse>
        """;

    // authenticate → False (bad credentials)
    private const string AuthFailureResponse = """
        <?xml version="1.0"?>
        <methodResponse>
          <params><param><value><boolean>0</boolean></value></param></params>
        </methodResponse>
        """;

    // version → struct with server_version
    private const string VersionResponse = """
        <?xml version="1.0"?>
        <methodResponse>
          <params><param><value>
            <struct>
              <member><name>server_version</name><value><string>17.0</string></value></member>
              <member><name>server_version_info</name><value><array><data>
                <value><int>17</int></value><value><int>0</int></value>
              </data></array></value></member>
            </struct>
          </value></param></params>
        </methodResponse>
        """;

    // XML-RPC fault
    private const string FaultResponse = """
        <?xml version="1.0"?>
        <methodResponse>
          <fault><value><struct>
            <member><name>faultCode</name><value><int>2</int></value></member>
            <member><name>faultString</name><value><string>Access Denied</string></value></member>
          </struct></value></fault>
        </methodResponse>
        """;

    // fields_get → all 12 standard sale.order fields including warehouse_id
    private const string FieldsGetAllResponse = """
        <?xml version="1.0"?>
        <methodResponse>
          <params><param><value>
            <struct>
              <member><name>id</name><value><struct><member><name>string</name><value><string>ID</string></value></member></struct></value></member>
              <member><name>name</name><value><struct><member><name>string</name><value><string>Order Reference</string></value></member></struct></value></member>
              <member><name>state</name><value><struct></struct></value></member>
              <member><name>date_order</name><value><struct></struct></value></member>
              <member><name>write_date</name><value><struct></struct></value></member>
              <member><name>partner_id</name><value><struct></struct></value></member>
              <member><name>amount_total</name><value><struct></struct></value></member>
              <member><name>currency_id</name><value><struct></struct></value></member>
              <member><name>warehouse_id</name><value><struct></struct></value></member>
              <member><name>team_id</name><value><struct></struct></value></member>
              <member><name>user_id</name><value><struct></struct></value></member>
              <member><name>order_line</name><value><struct></struct></value></member>
            </struct>
          </value></param></params>
        </methodResponse>
        """;

    // fields_get → no warehouse_id (simulates Odoo SaaS without that field)
    private const string FieldsGetNoWarehouseResponse = """
        <?xml version="1.0"?>
        <methodResponse>
          <params><param><value>
            <struct>
              <member><name>id</name><value><struct></struct></value></member>
              <member><name>name</name><value><struct></struct></value></member>
              <member><name>state</name><value><struct></struct></value></member>
              <member><name>date_order</name><value><struct></struct></value></member>
              <member><name>write_date</name><value><struct></struct></value></member>
              <member><name>partner_id</name><value><struct></struct></value></member>
              <member><name>amount_total</name><value><struct></struct></value></member>
              <member><name>currency_id</name><value><struct></struct></value></member>
              <member><name>team_id</name><value><struct></struct></value></member>
              <member><name>user_id</name><value><struct></struct></value></member>
              <member><name>order_line</name><value><struct></struct></value></member>
            </struct>
          </value></param></params>
        </methodResponse>
        """;

    // search_read → 2 sale orders
    private const string SearchReadResponse = """
        <?xml version="1.0"?>
        <methodResponse>
          <params><param><value>
            <array><data>
              <value><struct>
                <member><name>id</name><value><int>1042</int></value></member>
                <member><name>name</name><value><string>SO/2026/01042</string></value></member>
                <member><name>state</name><value><string>sale</string></value></member>
                <member><name>date_order</name><value><string>2026-06-01 09:15:00</string></value></member>
                <member><name>write_date</name><value><string>2026-06-01 09:15:00</string></value></member>
                <member><name>partner_id</name><value><array><data>
                  <value><int>87</int></value>
                  <value><string>Acme Industries Ltd</string></value>
                </data></array></value></member>
                <member><name>amount_total</name><value><double>45600.0</double></value></member>
                <member><name>currency_id</name><value><array><data>
                  <value><int>1</int></value><value><string>USD</string></value>
                </data></array></value></member>
                <member><name>warehouse_id</name><value><array><data>
                  <value><int>1</int></value><value><string>Main Warehouse</string></value>
                </data></array></value></member>
                <member><name>team_id</name><value><array><data>
                  <value><int>2</int></value><value><string>Enterprise Sales</string></value>
                </data></array></value></member>
                <member><name>user_id</name><value><boolean>0</boolean></value></member>
                <member><name>order_line</name><value><array><data>
                  <value><int>101</int></value><value><int>102</int></value>
                </data></array></value></member>
              </struct></value>
              <value><struct>
                <member><name>id</name><value><int>1043</int></value></member>
                <member><name>name</name><value><string>SO/2026/01043</string></value></member>
                <member><name>state</name><value><string>sale</string></value></member>
                <member><name>date_order</name><value><string>2026-06-02 10:00:00</string></value></member>
                <member><name>write_date</name><value><string>2026-06-02 10:00:00</string></value></member>
                <member><name>partner_id</name><value><array><data>
                  <value><int>88</int></value>
                  <value><string>Pacific Rim Technologies</string></value>
                </data></array></value></member>
                <member><name>amount_total</name><value><double>12800.0</double></value></member>
                <member><name>currency_id</name><value><array><data>
                  <value><int>1</int></value><value><string>USD</string></value>
                </data></array></value></member>
                <member><name>warehouse_id</name><value><boolean>0</boolean></value></member>
                <member><name>team_id</name><value><boolean>0</boolean></value></member>
                <member><name>user_id</name><value><boolean>0</boolean></value></member>
                <member><name>order_line</name><value><array><data>
                  <value><int>103</int></value>
                </data></array></value></member>
              </struct></value>
            </data></array>
          </value></param></params>
        </methodResponse>
        """;

    // ── Helpers ───────────────────────────────────────────────────────────────

    // For authenticate tests: version call + auth call — both go to /xmlrpc/2/common.
    private static OdooXmlRpcClient BuildAuthClient(
        string versionResponse = VersionResponse,
        string authResponse    = AuthSuccessResponse,
        HttpStatusCode status  = HttpStatusCode.OK)
        => BuildClientWithResponses(
            (versionResponse, status),
            (authResponse, status));

    // For FetchSaleOrders tests: only one call goes to /xmlrpc/2/object.
    private static OdooXmlRpcClient BuildFetchClient(
        string objectResponse = SearchReadResponse,
        HttpStatusCode status = HttpStatusCode.OK)
        => BuildClientWithResponses((objectResponse, status));

    // For GetAvailableFields tests: only one call goes to /xmlrpc/2/object.
    private static OdooXmlRpcClient BuildFieldsGetClient(
        string fieldsGetResponse = FieldsGetAllResponse,
        HttpStatusCode status    = HttpStatusCode.OK)
        => BuildClientWithResponses((fieldsGetResponse, status));

    private static OdooXmlRpcClient BuildClientWithResponses(
        params (string Body, HttpStatusCode Status)[] responses)
    {
        var handlers = responses
            .Select(r => new FakeXmlRpcHandler(r.Body, r.Status))
            .ToArray();
        return new OdooXmlRpcClient(BaseUrl, new SequencedFakeHttpClientFactory(handlers),
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);
    }

    // ── Authenticate tests ────────────────────────────────────────────────────

    [Fact]
    public async Task Authenticate_Success_ReturnsUidAndVersion()
    {
        var client = BuildAuthClient();

        var result = await client.AuthenticateAsync("mydb", "admin", "key");

        result.Success.Should().BeTrue();
        result.Uid.Should().Be(1);
        result.OdooVersion.Should().Be("17.0");
        result.Error.Should().BeNull();
    }

    [Fact]
    public async Task Authenticate_WrongCredentials_ReturnsFailure()
    {
        var client = BuildAuthClient(authResponse: AuthFailureResponse);

        var result = await client.AuthenticateAsync("mydb", "admin", "bad-key");

        result.Success.Should().BeFalse();
        result.Uid.Should().Be(0);
        result.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Authenticate_XmlRpcFault_ReturnsFailure()
    {
        var client = BuildAuthClient(authResponse: FaultResponse);

        var result = await client.AuthenticateAsync("mydb", "admin", "key");

        // ITEM 11, O2c. A fault raised while authenticating is an authentication verdict, and the vendor's own
        // faultString — "Access Denied" in this fixture, a Python traceback in production — never appears.
        result.Success.Should().BeFalse();
        result.Error.Should().Be(Msg("AuthenticationRejected"));
        result.Error.Should().NotContain("Access Denied");
    }

    [Fact]
    public async Task Authenticate_HttpError_ReturnsFailure()
    {
        var client = BuildAuthClient(
            versionResponse: VersionResponse,
            authResponse: AuthSuccessResponse,
            status: HttpStatusCode.NotFound);

        var result = await client.AuthenticateAsync("mydb", "admin", "key");

        result.Success.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Authenticate_VersionOptional_StillSucceedsWhenVersionFails()
    {
        // Version endpoint returns 404 — auth should still succeed.
        // The version call throws HttpRequestException which is caught silently.
        var client = BuildClientWithResponses(
            ("", HttpStatusCode.NotFound),         // version fails
            (AuthSuccessResponse, HttpStatusCode.OK)); // auth succeeds

        var result = await client.AuthenticateAsync("mydb", "admin", "key");

        result.Success.Should().BeTrue("version is optional");
        result.OdooVersion.Should().BeNull();
    }

    // ── GetAvailableFields tests ──────────────────────────────────────────────

    [Fact]
    public async Task GetAvailableFields_ReturnsAllFieldNames()
    {
        var client = BuildFieldsGetClient(FieldsGetAllResponse);
        var result = await client.GetAvailableFieldsAsync("db", 1, "key", "sale.order");

        result.Should().Contain("id");
        result.Should().Contain("name");
        result.Should().Contain("warehouse_id");
        result.Should().Contain("partner_id");
        result.Should().HaveCount(12);
    }

    [Fact]
    public async Task GetAvailableFields_DoesNotIncludeWarehouseId_WhenMissingFromOdoo()
    {
        var client = BuildFieldsGetClient(FieldsGetNoWarehouseResponse);
        var result = await client.GetAvailableFieldsAsync("db", 1, "key", "sale.order");

        result.Should().NotContain("warehouse_id",
            "fields_get response did not include warehouse_id");
        result.Should().Contain("id");
        result.Should().Contain("currency_id");
        result.Should().HaveCount(11);
    }

    [Fact]
    public async Task GetAvailableFields_ReturnsEmptySet_OnHttpError()
    {
        var client = BuildFieldsGetClient("", HttpStatusCode.InternalServerError);
        var result = await client.GetAvailableFieldsAsync("db", 1, "key", "sale.order");

        result.Should().BeEmpty("client must not throw on HTTP error — returns empty set instead");
    }

    [Fact]
    public async Task GetAvailableFields_ReturnsEmptySet_OnXmlRpcFault()
    {
        var client = BuildFieldsGetClient(FaultResponse);
        var result = await client.GetAvailableFieldsAsync("db", 1, "key", "sale.order");

        result.Should().BeEmpty("client must not throw on XML-RPC fault — returns empty set");
    }

    // ── FetchSaleOrders tests ─────────────────────────────────────────────────

    [Fact]
    public async Task FetchSaleOrders_ReturnsCorrectCount()
    {
        var client = BuildFetchClient();
        var result = await client.FetchSaleOrdersAsync("db", uid: 1, apiKey: "key", AllSaleOrderFields);

        result.Success.Should().BeTrue();
        result.Orders.Should().HaveCount(2);
    }

    [Fact]
    public async Task FetchSaleOrders_MapsIdAndName()
    {
        var client = BuildFetchClient();
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", AllSaleOrderFields);

        var first = result.Orders![0];
        first.Id.Should().Be(1042);
        first.Name.Should().Be("SO/2026/01042");
    }

    [Fact]
    public async Task FetchSaleOrders_MapsMany2one_PartnerArray()
    {
        var client = BuildFetchClient();
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", AllSaleOrderFields);

        var first = result.Orders![0];
        first.PartnerId.Should().Be(87);
        first.PartnerName.Should().Be("Acme Industries Ltd");
    }

    [Fact]
    public async Task FetchSaleOrders_FalseMany2one_ReturnsZeroAndEmpty()
    {
        var client = BuildFetchClient();
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", AllSaleOrderFields);

        // second order has team_id = false
        var second = result.Orders![1];
        second.TeamName.Should().BeEmpty();
    }

    [Fact]
    public async Task FetchSaleOrders_MapsAmountTotal()
    {
        var client = BuildFetchClient();
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", AllSaleOrderFields);

        result.Orders![0].AmountTotal.Should().Be(45600.0);
    }

    [Fact]
    public async Task FetchSaleOrders_CountsOrderLines()
    {
        var client = BuildFetchClient();
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", AllSaleOrderFields);

        result.Orders![0].LineCount.Should().Be(2);
        result.Orders![1].LineCount.Should().Be(1);
    }

    [Fact]
    public async Task FetchSaleOrders_WithCoreFieldsOnly_StillParsesRequiredData()
    {
        // Verify the client works when only required fields are requested
        var client = BuildFetchClient();
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", CoreSaleOrderFields);

        result.Success.Should().BeTrue();
        result.Orders![0].Id.Should().Be(1042);
        result.Orders![0].AmountTotal.Should().Be(45600.0);
    }

    [Fact]
    public async Task FetchSaleOrders_XmlRpcFault_ReturnsError()
    {
        var client = BuildFetchClient(FaultResponse);
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", AllSaleOrderFields);

        // ITEM 11, O2c. The fault CLASS survives — this one classifies as an access refusal — and the fault
        // STRING does not.
        result.Success.Should().BeFalse();
        result.Error.Should().Be(Msg("AccessDenied"));
        result.Error.Should().NotContain("Access Denied");
    }

    [Fact]
    public async Task FetchSaleOrders_HttpError_ReturnsError()
    {
        var client = BuildFetchClient(status: HttpStatusCode.InternalServerError);
        var result = await client.FetchSaleOrdersAsync("db", 1, "key", AllSaleOrderFields);

        result.Success.Should().BeFalse();
        result.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ApiMode_IsXmlRpc()
    {
        var client = BuildFetchClient();
        client.ApiMode.Should().Be("xmlrpc");
    }
}

// ── Fake HTTP infrastructure ──────────────────────────────────────────────────

file sealed class FakeXmlRpcHandler(
    string body,
    HttpStatusCode status = HttpStatusCode.OK) : System.Net.Http.HttpMessageHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage _, CancellationToken __)
        => Task.FromResult(new System.Net.Http.HttpResponseMessage(status)
        {
            Content = new System.Net.Http.StringContent(body, Encoding.UTF8, "text/xml"),
        });
}

/// <summary>Returns responses in sequence: first call → handlers[0], second → handlers[1], etc.</summary>
file sealed class SequencedFakeHttpClientFactory(FakeXmlRpcHandler[] handlers)
    : System.Net.Http.IHttpClientFactory
{
    private int _index;

    public System.Net.Http.HttpClient CreateClient(string name)
    {
        var idx = Interlocked.Increment(ref _index) - 1;
        var handler = idx < handlers.Length ? handlers[idx] : handlers[^1];
        return new System.Net.Http.HttpClient(handler);
    }
}
