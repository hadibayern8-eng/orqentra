using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S2 — the company probe: the one Business Central read a connection test performs.
/// Driven through the production guard pipeline against a scripted handler.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralApiClientTests
{
    private static (BusinessCentralApiClient Client, RecordingHttpHandler Handler) Build()
    {
        var handler = new RecordingHttpHandler();
        var client = new BusinessCentralApiClient(
            new BusinessCentralClientFactory(handler),
            BusinessCentralHttpDeadlines.Default,
            NullLogger<BusinessCentralApiClient>.Instance);
        return (client, handler);
    }

    private static Task<BusinessCentralSourceResult> ProbeAsync(
        BusinessCentralApiClient client, Guid? companyId = null, CancellationToken ct = default)
        => client.ProbeCompanyAsync(
            EnvironmentName, companyId ?? CompanyId, new BusinessCentralAccessToken(AccessToken), ct);

    // ── The documented request ────────────────────────────────────────────────

    [Fact]
    public async Task TheProbe_IsAGetAgainstTheDocumentedCompaniesCollection_FilteredToOneCompany()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        await ProbeAsync(client);

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Get);
        request.Content.Should().BeNull("a probe sends no body");

        var uri = request.RequestUri!;
        uri.Scheme.Should().Be("https");
        uri.Host.Should().Be("api.businesscentral.dynamics.com");
        uri.AbsolutePath.Should().Be($"/v2.0/{EnvironmentName}/api/v2.0/companies",
            "the tenant segment is deliberately absent: Microsoft documents it as optional and two " +
            "Learn pages disagree about its position");

        var query = Uri.UnescapeDataString(uri.Query);
        query.Should().Contain($"$filter=id eq {CompanyId:D}").And.Contain("$top=1");

        request.Headers.Authorization!.Scheme.Should().Be("Bearer");
        request.Headers.Authorization.Parameter.Should().Be(AccessToken);
    }

    [Fact]
    public async Task TheProbe_NeverTouchesABusinessDocumentEndpoint()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        await ProbeAsync(client);

        var uri = handler.Requests.Single().RequestUri!.ToString();
        uri.Should().NotContain("salesOrders").And.NotContain("itemLedgerEntries");
    }

    // ── Success requires EXACTLY the configured company ───────────────────────

    [Fact]
    public async Task ExactlyTheConfiguredCompany_Succeeds()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        (await ProbeAsync(client)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task AnEmptyCollection_Fails()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, EmptyCompanyBody());

        var result = await ProbeAsync(client);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.CompanyNotResolved);
    }

    [Fact]
    public async Task ADifferentCompanyId_Fails_EvenThoughTheServiceAnswered200()
    {
        // The $filter is not trusted: a service that ignored it must not produce a passing test.
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, CompanyBody(OtherCompanyId));

        var result = await ProbeAsync(client);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.CompanyNotResolved);
    }

    [Fact]
    public async Task MoreThanOneCompany_Fails()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK,
            $$"""{"value":[{"id":"{{CompanyId:D}}"},{"id":"{{OtherCompanyId:D}}"}]}""");

        (await ProbeAsync(client)).Message.Should().Be(BusinessCentralSourceMessages.CompanyNotResolved);
    }

    [Fact]
    public async Task TheCompanyName_NeverReachesTheResultMessage()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, CompanyBody(OtherCompanyId));

        (await ProbeAsync(client)).Message.Should().NotContain("LEAK-CANARY-COMPANY-NAME");
    }

    // ── Status classification ─────────────────────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ARefusedCall_TellsTheOperatorAboutTheBusinessCentralAppRegistration(HttpStatusCode status)
    {
        var (client, handler) = Build();
        handler.Respond(status, """{"error":{"code":"Authentication_InvalidCredentials"}}""");

        var result = await ProbeAsync(client);

        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralRefused);
        result.Message.Should().Contain("enabled in Business Central",
            "a valid token is still refused until the app is registered and enabled there");
    }

    [Fact]
    public async Task ANotFound_IsReportedAsAnUnresolvedEnvironmentOrCompany()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.NotFound, "{}");

        (await ProbeAsync(client)).Message.Should().Be(BusinessCentralSourceMessages.CompanyNotResolved);
    }

    [Theory]
    [InlineData(408)]
    [InlineData(429)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public async Task EveryThrottleOrTransientStatus_IsOneAttempt_AndReportsUnavailable(int status)
    {
        var (client, handler) = Build();
        handler.Respond((HttpStatusCode)status, "{}");

        var result = await ProbeAsync(client);

        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralUnavailable);
        handler.CallCount.Should().Be(1,
            "S2 never retries: Microsoft documents 504 as split-the-request, and a Business Central " +
            "request can queue for eight minutes before answering 503");
    }

    [Fact]
    public async Task AClientTimeout_IsAFailedResult()
    {
        var (client, handler) = Build();
        handler.RespondTimeout();

        (await ProbeAsync(client)).Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralTimedOut);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"value":"not-an-array"}""")]
    [InlineData("""{"value":[{"name":"no id"}]}""")]
    [InlineData("""{"value":[{"id":"not-a-guid"}]}""")]
    public async Task AnUninterpretableResponse_IsRefused(string body)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, body);

        (await ProbeAsync(client)).Message.Should()
            .Be(BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
    }

    // ── Response cap ──────────────────────────────────────────────────────────

    private static string PaddedCompanyBody(int totalBytes)
    {
        var prefix = $$"""{"value":[{"id":"{{CompanyId:D}}","pad":" """.TrimEnd();
        const string suffix = "\"}]}";
        var padding = totalBytes - Encoding.UTF8.GetByteCount(prefix) - suffix.Length;
        return prefix + new string('p', padding) + suffix;
    }

    [Fact]
    public async Task AProbeResponse_OfExactlyTheCap_IsAccepted()
    {
        var body = PaddedCompanyBody(BusinessCentralEndpointPolicy.ApiResponseMaxBytes);
        Encoding.UTF8.GetByteCount(body).Should().Be(BusinessCentralEndpointPolicy.ApiResponseMaxBytes);

        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, body);

        (await ProbeAsync(client)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task AProbeResponse_OneByteOverTheCap_IsRefused()
    {
        var body = PaddedCompanyBody(BusinessCentralEndpointPolicy.ApiResponseMaxBytes + 1);

        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, body);

        (await ProbeAsync(client)).Message.Should()
            .Be(BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
    }

    // ── Redirects and cancellation ────────────────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task ARedirect_IsNeverFollowed(HttpStatusCode status)
    {
        var (client, handler) = Build();
        handler.RespondRedirect(status, "https://attacker.example.com/v2.0/x/api/v2.0/companies");

        var result = await ProbeAsync(client);

        result.Message.Should().Be(BusinessCentralSourceMessages.UnexpectedRedirect);
        handler.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task CallerCancellation_Propagates()
    {
        var (client, _) = Build();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => ProbeAsync(client, ct: cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
