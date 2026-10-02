using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S2 — THE FULL-RESPONSE DEADLINE, THE SIZE AUTHORITY, AND THE EXACT COMPANY QUERY.
///
/// WHY THE DEADLINE TESTS EXIST. Both clients stream with <c>HttpCompletionOption.ResponseHeadersRead</c>.
/// Under that option <c>HttpClient.Timeout</c> stops once the HEADERS arrive, and
/// <c>MaxResponseContentBufferSize</c> never sees a byte — so a server that answers promptly and then
/// stalls the body was bounded by nothing. Every deadline case here returns headers IMMEDIATELY and
/// stalls afterwards, which is the only shape that can tell a real body deadline from a header timeout.
///
/// THE TEST NEVER CANCELS THE REQUEST ITSELF. Each case runs under a safety window several times longer
/// than the injected connector deadline; if the production deadline were removed, the window would
/// expire and the test FAILS instead of hanging the run. Millisecond deadlines are injected through the
/// production <see cref="BusinessCentralHttpDeadlines"/> seam, so the real code path is exercised and no
/// test waits ten or fifteen real seconds.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralResponseDeadlineTests
{
    /// <summary>Short enough to keep the suite fast, long enough not to be flaky.</summary>
    private static readonly BusinessCentralHttpDeadlines Short =
        new(TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(200));

    /// <summary>Long enough that a CALLER cancellation is unambiguously what ended the operation.</summary>
    private static readonly BusinessCentralHttpDeadlines Long =
        new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

    private static readonly TimeSpan SafetyWindow = TimeSpan.FromSeconds(5);

    private const string Org = "0bc70000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bc70000-0000-4000-8000-000000000001");

    /// <summary>
    /// Fails the test if something other than the operation itself had to end it. Without this an
    /// absent deadline would hang the whole run rather than reporting a failure.
    /// </summary>
    private static async Task<T> WithinSafetyWindowAsync<T>(Task<T> work)
    {
        var finished = await Task.WhenAny(work, Task.Delay(SafetyWindow));

        finished.Should().BeSameAs(work,
            "the connector's own deadline must end a stalled body; the {0}s safety window exists only " +
            "so a missing deadline fails loudly instead of hanging", SafetyWindow.TotalSeconds);

        return await work;
    }

    private static BusinessCentralTokenClient TokenClient(
        RecordingHttpHandler handler, BusinessCentralHttpDeadlines deadlines)
        => new(new BusinessCentralClientFactory(handler), deadlines,
            NullLogger<BusinessCentralTokenClient>.Instance);

    private static BusinessCentralApiClient ApiClient(
        RecordingHttpHandler handler, BusinessCentralHttpDeadlines deadlines)
        => new(new BusinessCentralClientFactory(handler), deadlines,
            NullLogger<BusinessCentralApiClient>.Instance);

    private static Task<BusinessCentralSourceResult> ProbeAsync(
        BusinessCentralApiClient client, CancellationToken ct = default)
        => client.ProbeCompanyAsync(EnvironmentName, CompanyId, new BusinessCentralAccessToken(AccessToken), ct);

    // ── A stalled BODY is ended by the connector's own deadline ───────────────

    [Fact]
    public async Task AStalledTokenBody_IsEndedByTheTokenDeadline()
    {
        var handler = new RecordingHttpHandler().RespondWithStalledBody();

        var result = await WithinSafetyWindowAsync(
            TokenClient(handler, Short).AcquireAsync(TenantId, ClientId, ClientSecret, CancellationToken.None));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.IdentityTimedOut);
        handler.CallCount.Should().Be(1, "a deadline is not a retry");
    }

    [Fact]
    public async Task AStalledCompanyBody_IsEndedByTheApiDeadline()
    {
        var handler = new RecordingHttpHandler().RespondWithStalledBody();

        var result = await WithinSafetyWindowAsync(ProbeAsync(ApiClient(handler, Short)));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralTimedOut);
        handler.CallCount.Should().Be(1);
    }

    // ── Caller cancellation during a stalled body wins, and is never rewritten ─

    [Fact]
    public async Task CallerCancellationDuringAStalledTokenBody_Propagates()
    {
        var handler = new RecordingHttpHandler().RespondWithStalledBody();
        // A deadline far longer than the cancellation, so only the CALLER can have ended this.
        var client = TokenClient(handler, Long);
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var act = () => WithinSafetyWindowAsync(
            client.AcquireAsync(TenantId, ClientId, ClientSecret, caller.Token));

        await act.Should().ThrowAsync<OperationCanceledException>(
            "a caller who went away must never be reported as a source timeout");
    }

    [Fact]
    public async Task CallerCancellationDuringAStalledCompanyBody_Propagates()
    {
        var handler = new RecordingHttpHandler().RespondWithStalledBody();
        var client = ApiClient(handler, Long);
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var act = () => WithinSafetyWindowAsync(ProbeAsync(client, caller.Token));

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── The size authority is the streaming read, not a buffer setting ────────
    //
    // A chunked response declares no Content-Length, so the declared-length precheck cannot help and
    // only the limit+1 streaming read can refuse it. Each over-cap body below is OTHERWISE VALID and
    // would have succeeded at a legal size — which is what the matching at-the-cap case proves.

    private static string Padded(string valid, int totalBytes)
    {
        const string suffix = "\"}";
        var head = valid[..^1] + ",\"pad\":\"";
        return head + new string('p', totalBytes - Encoding.UTF8.GetByteCount(head) - suffix.Length) + suffix;
    }

    [Fact]
    public async Task ATokenBodyWithNoContentLength_OneByteOverTheCap_IsRefused()
    {
        var body = Padded(TokenSuccessBody(), BusinessCentralEndpointPolicy.TokenResponseMaxBytes + 1);
        Encoding.UTF8.GetByteCount(body).Should().Be(BusinessCentralEndpointPolicy.TokenResponseMaxBytes + 1);

        var handler = new RecordingHttpHandler().RespondWithoutContentLength(HttpStatusCode.OK, body);

        var result = await TokenClient(handler, Long)
            .AcquireAsync(TenantId, ClientId, ClientSecret, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.TokenResponseInvalid);
    }

    [Fact]
    public async Task ATokenBodyWithNoContentLength_AtExactlyTheCap_IsAccepted()
    {
        var body = Padded(TokenSuccessBody(), BusinessCentralEndpointPolicy.TokenResponseMaxBytes);
        Encoding.UTF8.GetByteCount(body).Should().Be(BusinessCentralEndpointPolicy.TokenResponseMaxBytes);

        var handler = new RecordingHttpHandler().RespondWithoutContentLength(HttpStatusCode.OK, body);

        var result = await TokenClient(handler, Long)
            .AcquireAsync(TenantId, ClientId, ClientSecret, CancellationToken.None);

        result.Succeeded.Should().BeTrue("the cap is a boundary, not a ban on lengthless responses");
    }

    [Fact]
    public async Task ACompanyBodyWithNoContentLength_OneByteOverTheCap_IsRefused()
    {
        var body = Padded(CompanyBody(CompanyId), BusinessCentralEndpointPolicy.ApiResponseMaxBytes + 1);
        Encoding.UTF8.GetByteCount(body).Should().Be(BusinessCentralEndpointPolicy.ApiResponseMaxBytes + 1);

        var handler = new RecordingHttpHandler().RespondWithoutContentLength(HttpStatusCode.OK, body);

        var result = await ProbeAsync(ApiClient(handler, Long));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
    }

    [Fact]
    public async Task ACompanyBodyWithNoContentLength_AtExactlyTheCap_IsAccepted()
    {
        var body = Padded(CompanyBody(CompanyId), BusinessCentralEndpointPolicy.ApiResponseMaxBytes);
        Encoding.UTF8.GetByteCount(body).Should().Be(BusinessCentralEndpointPolicy.ApiResponseMaxBytes);

        var handler = new RecordingHttpHandler().RespondWithoutContentLength(HttpStatusCode.OK, body);

        (await ProbeAsync(ApiClient(handler, Long))).Succeeded.Should().BeTrue();
    }

    // ── What the TESTER records when a body stalls ────────────────────────────

    private sealed class RecordingHealth : IConnectorHealthWriter
    {
        public List<string> Calls { get; } = [];
        public List<string> Messages { get; } = [];

        public Task<bool> RecordSourceReachableAsync(string o, Guid c, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordSourceReachableAsync));
            return Task.FromResult(true);
        }

        public Task<bool> RecordSourceUnreachableAsync(string o, Guid c, string m, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordSourceUnreachableAsync));
            Messages.Add(m);
            return Task.FromResult(true);
        }

        public Task<bool> RecordConfigurationFaultAsync(string o, Guid c, string m, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordConfigurationFaultAsync));
            Messages.Add(m);
            return Task.FromResult(true);
        }

        public Task<bool> RecordSuccessfulSyncAsync(string o, Guid c, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordSuccessfulSyncAsync));
            return Task.FromResult(true);
        }
    }

    private static (BusinessCentralConnectionTester Tester, RecordingHealth Health,
        BusinessCentralRuntimeConfiguration Configuration) Tester(
            RecordingHttpHandler handler, BusinessCentralHttpDeadlines deadlines)
    {
        var reference = CredentialReference.Create("development", Guid.Parse(Org), Connector);
        var store = new InMemorySecretStore();
        store.StoreSecretAsync(reference, BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret)
            .GetAwaiter().GetResult();

        var health = new RecordingHealth();
        var factory = new BusinessCentralClientFactory(handler);

        var tester = new BusinessCentralConnectionTester(
            store,
            new BusinessCentralTokenClient(factory, deadlines, NullLogger<BusinessCentralTokenClient>.Instance),
            new BusinessCentralApiClient(factory, deadlines, NullLogger<BusinessCentralApiClient>.Instance),
            health,
            NullLogger<BusinessCentralConnectionTester>.Instance);

        var configuration = new BusinessCentralRuntimeConfiguration
        {
            OrganizationId = Org,
            ConnectorId = Connector,
            EntraTenantId = TenantId,
            ClientId = ClientId,
            EnvironmentName = BusinessCentralS2Fixtures.EnvironmentName,
            CompanyId = CompanyId,
            SyncSalesOrders = true,
            SyncInventoryLedgerEntries = true,
            InitialLookbackDays = 30,
            CredentialReference = reference,
            ConfigurationRevision = 1,
        };

        return (tester, health, configuration);
    }

    [Fact]
    public async Task AStalledProbeBody_RecordsSourceUnreachableExactlyOnce()
    {
        var handler = new RecordingHttpHandler()
            .Respond(HttpStatusCode.OK, TokenSuccessBody())
            .RespondWithStalledBody();

        var (tester, health, configuration) = Tester(handler, Short);

        var result = await WithinSafetyWindowAsync(tester.TestAsync(
            ConnectorExecutionContext.ForOrganization(Org, Connector), configuration));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralTimedOut);

        health.Calls.Should().Equal(nameof(IConnectorHealthWriter.RecordSourceUnreachableAsync));
        health.Messages.Should().ContainSingle()
            .Which.Should().Be(BusinessCentralSourceMessages.BusinessCentralTimedOut);
    }

    [Fact]
    public async Task CallerCancellationDuringAStalledProbeBody_WritesNoHealthAtAll()
    {
        var handler = new RecordingHttpHandler()
            .Respond(HttpStatusCode.OK, TokenSuccessBody())
            .RespondWithStalledBody();

        var (tester, health, configuration) = Tester(handler, Long);
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var act = () => WithinSafetyWindowAsync(tester.TestAsync(
            ConnectorExecutionContext.ForOrganization(Org, Connector), configuration, caller.Token));

        await act.Should().ThrowAsync<OperationCanceledException>();
        health.Calls.Should().BeEmpty("a caller who went away is not a source failure");
    }

    // ── The exact company request, decoded ────────────────────────────────────

    private static async Task<Uri> CapturedProbeUriAsync()
    {
        var handler = new RecordingHttpHandler().Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        (await ProbeAsync(ApiClient(handler, Long))).Succeeded.Should().BeTrue();

        return handler.Requests.Single().RequestUri!;
    }

    [Fact]
    public async Task TheCompanyRequest_CarriesExactlyOneFilterAndOneTop_AndNothingElse()
    {
        var uri = await CapturedProbeUriAsync();

        uri.AbsolutePath.Should().Be($"/v2.0/{EnvironmentName}/api/v2.0/companies");

        var query = QueryHelpers.ParseQuery(uri.Query);
        query.Keys.Should().BeEquivalentTo(["$filter", "$top"], "no query parameter beyond these two");

        query["$filter"].Should().ContainSingle("a repeated $filter would be ambiguous to OData")
            .Which.Should().Be($"id eq {CompanyId:D}");
        query["$top"].Should().ContainSingle("a repeated $top would be ambiguous to OData")
            .Which.Should().Be("1");
    }

    [Fact]
    public async Task TheCompanyFilter_ComparesTheIdProperty_ToAnUnquotedEdmGuid()
    {
        var uri = await CapturedProbeUriAsync();
        var filter = QueryHelpers.ParseQuery(uri.Query)["$filter"].Single()!;

        // OData v4 writes an Edm.Guid literal UNQUOTED. Neither the OData v2 guid'...' form nor a
        // quoted string may appear, and the property compared is `id` — not name, displayName or
        // systemId, none of which identify the configured company.
        filter.Should().StartWith("id eq ");
        filter.Should().NotContain("guid'").And.NotContain("'").And.NotContain("\"");
        filter.Should().NotContain("name").And.NotContain("systemId");

        Guid.Parse(filter["id eq ".Length..]).Should().Be(CompanyId,
            "the literal is the canonical 36-character form of the configured company id");
    }

    [Fact]
    public async Task TheCompanyRequest_IsEncodedByTheFramework_NotHandConcatenated()
    {
        var uri = await CapturedProbeUriAsync();

        // The escaped form is the wire form. AbsoluteUri is used deliberately: Uri.ToString() renders a
        // display string that may unescape, which would hide the very thing under test.
        uri.AbsoluteUri.Should().Be(
            $"{BusinessCentralEndpointPolicy.ApiOrigin}/v2.0/{EnvironmentName}/api/v2.0/companies" +
            $"?$filter=id%20eq%20{CompanyId:D}&$top=1");

        var rawQuery = uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped);
        rawQuery.Should().NotContain(" ", "a raw space in a query is the signature of concatenation")
            .And.NotContain("+", "form encoding does not belong in a URI query");
    }
}
