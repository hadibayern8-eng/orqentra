using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S2 — the destination fence.
///
/// EVERY NEGATIVE CASE ASSERTS THE REQUEST NEVER REACHED THE RECORDER. Asserting only that an
/// exception was thrown would pass even if the request had already been sent; the call counter is the
/// evidence that matters. The guard is exercised through a real handler pipeline, not by inspecting a
/// URL-building helper.
/// </summary>
public sealed class BusinessCentralOutboundGuardTests
{
    private static readonly string TokenPath = BusinessCentralEndpointPolicy.TokenPath(TenantId);
    private static readonly string ApiPrefix = BusinessCentralEndpointPolicy.ApiPrefix(EnvironmentName);

    private static (HttpMessageInvoker Invoker, RecordingHttpHandler Recorder) TokenPipeline()
    {
        var recorder = new RecordingHttpHandler();
        var guard = new BusinessCentralTokenGuardHandler(
            NullLogger<BusinessCentralTokenGuardHandler>.Instance) { InnerHandler = recorder };
        return (new HttpMessageInvoker(guard), recorder);
    }

    private static (HttpMessageInvoker Invoker, RecordingHttpHandler Recorder) ApiPipeline()
    {
        var recorder = new RecordingHttpHandler();
        var guard = new BusinessCentralApiGuardHandler(
            NullLogger<BusinessCentralApiGuardHandler>.Instance) { InnerHandler = recorder };
        return (new HttpMessageInvoker(guard), recorder);
    }

    private static HttpRequestMessage TokenRequest(string uri, HttpMethod? method = null, bool declare = true)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Post, uri);
        if (declare) request.Options.Set(BusinessCentralOutboundOptions.ExpectedTokenPath, TokenPath);
        return request;
    }

    private static HttpRequestMessage ApiRequest(string uri, HttpMethod? method = null, bool declare = true)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, uri);
        if (declare) request.Options.Set(BusinessCentralOutboundOptions.ExpectedApiPrefix, ApiPrefix);
        return request;
    }

    // ── Anti-vacuity: the approved request must actually pass ─────────────────

    [Fact]
    public async Task TheApprovedTokenRequest_PassesThrough()
    {
        var (invoker, recorder) = TokenPipeline();
        recorder.Respond(HttpStatusCode.OK, TokenSuccessBody());

        await invoker.SendAsync(
            TokenRequest($"https://login.microsoftonline.com{TokenPath}"), CancellationToken.None);

        recorder.CallCount.Should().Be(1, "otherwise every negative case below proves nothing");
    }

    [Fact]
    public async Task TheApprovedApiRequest_PassesThrough()
    {
        var (invoker, recorder) = ApiPipeline();
        recorder.Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        await invoker.SendAsync(
            ApiRequest($"https://api.businesscentral.dynamics.com{ApiPrefix}companies"),
            CancellationToken.None);

        recorder.CallCount.Should().Be(1);
    }

    // ── Token policy ──────────────────────────────────────────────────────────

    public static TheoryData<string, string, bool> ForbiddenTokenRequests => new()
    {
        { "plain http", $"http://login.microsoftonline.com{TokenPath}", true },
        { "foreign host", $"https://attacker.example.com{TokenPath}", true },
        { "IP-literal host", $"https://127.0.0.1{TokenPath}", true },
        { "IPv6-literal host", $"https://[::1]{TokenPath}", true },
        { "userinfo", $"https://user:pass@login.microsoftonline.com{TokenPath}", true },
        { "non-default port", $"https://login.microsoftonline.com:8443{TokenPath}", true },
        { "another tenant's token path", "https://login.microsoftonline.com/00000000-0000-4000-8000-000000000999/oauth2/v2.0/token", true },
        { "a different path entirely", "https://login.microsoftonline.com/common/oauth2/v2.0/authorize", true },
        { "no declared expectation", $"https://login.microsoftonline.com{TokenPath}", false },
    };

    [Theory]
    [MemberData(nameof(ForbiddenTokenRequests))]
    public async Task AForbiddenTokenDestination_NeverReachesTheNetwork(string why, string uri, bool declare)
    {
        var (invoker, recorder) = TokenPipeline();

        var act = () => invoker.SendAsync(TokenRequest(uri, declare: declare), CancellationToken.None);

        (await act.Should().ThrowAsync<BusinessCentralOutboundPolicyException>(why))
            .Which.Message.Should().NotContain(uri, "a rejected URI must never be echoed");
        recorder.CallCount.Should().Be(0, "{0} must be refused BEFORE the request is sent", why);
    }

    [Fact]
    public async Task TheTokenPolicy_RefusesAnyMethodButPost()
    {
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch })
        {
            var (invoker, recorder) = TokenPipeline();

            var act = () => invoker.SendAsync(
                TokenRequest($"https://login.microsoftonline.com{TokenPath}", method),
                CancellationToken.None);

            await act.Should().ThrowAsync<BusinessCentralOutboundPolicyException>();
            recorder.CallCount.Should().Be(0);
        }
    }

    // ── API policy ────────────────────────────────────────────────────────────

    public static TheoryData<string, string, bool> ForbiddenApiRequests => new()
    {
        { "plain http", $"http://api.businesscentral.dynamics.com{ApiPrefix}companies", true },
        { "foreign host", $"https://attacker.example.com{ApiPrefix}companies", true },
        { "IP-literal host", $"https://127.0.0.1{ApiPrefix}companies", true },
        { "IPv6-literal host", $"https://[::1]{ApiPrefix}companies", true },
        { "userinfo", $"https://user:pass@api.businesscentral.dynamics.com{ApiPrefix}companies", true },
        { "non-default port", $"https://api.businesscentral.dynamics.com:8443{ApiPrefix}companies", true },
        { "another environment", "https://api.businesscentral.dynamics.com/v2.0/other/api/v2.0/companies", true },
        { "the service root", "https://api.businesscentral.dynamics.com/v2.0", true },
        { "a sibling environment by prefix", "https://api.businesscentral.dynamics.com/v2.0/production2/api/v2.0/companies", true },
        { "the automation route", $"https://api.businesscentral.dynamics.com/v2.0/{EnvironmentName}/api/microsoft/automation/v2.0/companies", true },
        { "no declared expectation", $"https://api.businesscentral.dynamics.com{ApiPrefix}companies", false },
    };

    [Theory]
    [MemberData(nameof(ForbiddenApiRequests))]
    public async Task AForbiddenApiDestination_NeverReachesTheNetwork(string why, string uri, bool declare)
    {
        var (invoker, recorder) = ApiPipeline();

        var act = () => invoker.SendAsync(ApiRequest(uri, declare: declare), CancellationToken.None);

        (await act.Should().ThrowAsync<BusinessCentralOutboundPolicyException>(why))
            .Which.Message.Should().NotContain(uri);
        recorder.CallCount.Should().Be(0, "{0} must be refused BEFORE the request is sent", why);
    }

    [Fact]
    public async Task TheApiPolicy_RefusesAnyMethodButGet()
    {
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch })
        {
            var (invoker, recorder) = ApiPipeline();

            var act = () => invoker.SendAsync(
                ApiRequest($"https://api.businesscentral.dynamics.com{ApiPrefix}companies", method),
                CancellationToken.None);

            await act.Should().ThrowAsync<BusinessCentralOutboundPolicyException>();
            recorder.CallCount.Should().Be(0);
        }
    }

    // ── The query string is not part of the path decision ─────────────────────

    [Fact]
    public async Task TheApprovedProbe_WithItsQuery_PassesThrough()
    {
        var (invoker, recorder) = ApiPipeline();
        recorder.Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        var path = BusinessCentralEndpointPolicy.CompanyProbePath(EnvironmentName, CompanyId);
        await invoker.SendAsync(
            ApiRequest($"https://api.businesscentral.dynamics.com{path}"), CancellationToken.None);

        recorder.CallCount.Should().Be(1,
            "$filter and $top are query, and the destination policy is about the destination");
    }

    [Fact]
    public async Task AForbiddenPath_IsNotRescuedByAnApprovedPrefixInItsQuery()
    {
        var (invoker, recorder) = ApiPipeline();

        // The guard reads AbsolutePath, so smuggling the approved prefix into the query changes
        // nothing: this request still leaves the connector's environment.
        var act = () => invoker.SendAsync(
            ApiRequest($"https://api.businesscentral.dynamics.com/v2.0/other/api/v2.0/companies" +
                       $"?$filter=id eq {CompanyId:D}&smuggled={ApiPrefix}"),
            CancellationToken.None);

        await act.Should().ThrowAsync<BusinessCentralOutboundPolicyException>();
        recorder.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task AnApprovedPath_IsNotRefusedBecauseItsQueryLooksLikeATraversal()
    {
        var (invoker, recorder) = ApiPipeline();
        recorder.Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

        // The traversal rule is a PATH rule. A query value containing ".." is data, and refusing it
        // here would be a rule nobody could reason about.
        await invoker.SendAsync(
            ApiRequest($"https://api.businesscentral.dynamics.com{ApiPrefix}companies?%24filter=x%20eq%20'..'"),
            CancellationToken.None);

        recorder.CallCount.Should().Be(1);
    }

    // ── The policy's own inputs ───────────────────────────────────────────────

    [Theory]
    [InlineData("prod eu")]
    [InlineData("../other")]
    [InlineData("1production")]
    [InlineData("")]
    public void AnInvalidEnvironmentName_CannotProduceAPrefix(string environment)
    {
        var act = () => BusinessCentralEndpointPolicy.ApiPrefix(environment);

        act.Should().Throw<BusinessCentralOutboundPolicyException>();
    }

    [Fact]
    public void TheApiPrefix_EndsWithASlash_SoASiblingEnvironmentCannotMatchIt()
    {
        BusinessCentralEndpointPolicy.ApiPrefix("production").Should().Be("/v2.0/production/api/v2.0/");
    }

    [Fact]
    public void TheProbePath_EscapesItsQueryValues()
    {
        var path = BusinessCentralEndpointPolicy.CompanyProbePath(EnvironmentName, CompanyId);

        path.Should().StartWith("/v2.0/production/api/v2.0/companies?");
        path.Should().NotContain(" ", "an unescaped space is what a hand-built query leaves behind");
        Uri.UnescapeDataString(path).Should().Contain($"$filter=id eq {CompanyId:D}");
    }
}
