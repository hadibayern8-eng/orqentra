using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S2 — the Microsoft Entra client-credentials token request, driven through the
/// PRODUCTION guard pipeline against a scripted handler. No test here can reach Microsoft.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralTokenClientTests
{
    private static (BusinessCentralTokenClient Client, RecordingHttpHandler Handler) Build()
    {
        var handler = new RecordingHttpHandler();
        var client = new BusinessCentralTokenClient(
            new BusinessCentralClientFactory(handler),
            BusinessCentralHttpDeadlines.Default,
            NullLogger<BusinessCentralTokenClient>.Instance);
        return (client, handler);
    }

    private static Task<BusinessCentralTokenResult> AcquireAsync(
        BusinessCentralTokenClient client, CancellationToken ct = default)
        => client.AcquireAsync(TenantId, ClientId, ClientSecret, ct);

    // ── The request Microsoft documents ───────────────────────────────────────

    [Fact]
    public async Task TheRequest_IsTheDocumentedFormPost_WithExactlyTheFourFields()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, TokenSuccessBody());

        await AcquireAsync(client);

        var request = handler.Requests.Single();
        request.Method.Should().Be(HttpMethod.Post);
        request.RequestUri!.ToString().Should().Be(
            $"https://login.microsoftonline.com/{TenantId:D}/oauth2/v2.0/token");
        request.Content!.Headers.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");

        var body = handler.Bodies.Single();
        var fields = body.Split('&').Select(p => p.Split('=')[0]).ToList();
        fields.Should().BeEquivalentTo("grant_type", "client_id", "client_secret", "scope");
        body.Should().Contain("grant_type=client_credentials");
        // The scope arrives URL-ENCODED, which is what FormUrlEncodedContent exists to guarantee.
        body.Should().Contain(Uri.EscapeDataString(BusinessCentralEndpointPolicy.Scope));
    }

    [Fact]
    public async Task ASecretWithReservedCharacters_IsUrlEncoded_NotCorrupted()
    {
        var handler = new RecordingHttpHandler().Respond(HttpStatusCode.OK, TokenSuccessBody());
        var client = new BusinessCentralTokenClient(
            new BusinessCentralClientFactory(handler), BusinessCentralHttpDeadlines.Default,
            NullLogger<BusinessCentralTokenClient>.Instance);

        await client.AcquireAsync(TenantId, ClientId, "a+b/c=d e", default);

        // Proof the body was not hand-concatenated: the raw value never appears, the encoded one does.
        handler.Bodies.Single().Should().NotContain("a+b/c=d e").And.Contain("a%2Bb%2Fc%3Dd+e");
    }

    // ── Success ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Bearer")]
    [InlineData("bearer")]
    [InlineData("BEARER")]
    public async Task AValidResponse_YieldsTheToken_WhateverTheCaseOfTokenType(string tokenType)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, TokenSuccessBody(tokenType: tokenType));

        var result = await AcquireAsync(client);

        result.Succeeded.Should().BeTrue("RFC 6749 defines token_type as case-insensitive");
        result.Token.Value.Should().Be(AccessToken);
    }

    [Fact]
    public void TheAccessToken_NeverRendersItsValue()
    {
        var token = new BusinessCentralAccessToken(AccessToken);

        token.ToString().Should().NotContain(AccessToken);
        $"{token}".Should().NotContain(AccessToken, "interpolation is how a token reaches a log line");
    }

    // ── Malformed responses ───────────────────────────────────────────────────

    [Theory]
    [InlineData("""{"token_type":"Bearer","expires_in":3599}""")]                      // no access_token
    [InlineData("""{"token_type":"Bearer","access_token":""}""")]                      // empty
    [InlineData("""{"token_type":"Basic","access_token":"x"}""")]                      // wrong type
    [InlineData("""{"access_token":"x"}""")]                                           // no token_type
    [InlineData("""{"access_token":123,"token_type":"Bearer"}""")]                     // wrong kind
    [InlineData("not json at all")]
    [InlineData("[]")]
    public async Task AnUnusableTokenResponse_IsRefused(string body)
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, body);

        var result = await AcquireAsync(client);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.TokenResponseInvalid);
    }

    // ── Response size cap: exactly the limit passes, one byte more does not ───

    private static string PaddedTokenBody(int totalBytes)
    {
        var prefix = $$"""{"token_type":"Bearer","access_token":"{{AccessToken}}","pad":" """.TrimEnd();
        const string suffix = "\"}";
        var padding = totalBytes - Encoding.UTF8.GetByteCount(prefix) - suffix.Length;
        return prefix + new string('p', padding) + suffix;
    }

    [Fact]
    public async Task ATokenResponse_OfExactlyTheCap_IsAccepted()
    {
        var body = PaddedTokenBody(BusinessCentralEndpointPolicy.TokenResponseMaxBytes);
        Encoding.UTF8.GetByteCount(body).Should().Be(BusinessCentralEndpointPolicy.TokenResponseMaxBytes);

        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, body);

        (await AcquireAsync(client)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task ATokenResponse_OneByteOverTheCap_IsRefused()
    {
        var body = PaddedTokenBody(BusinessCentralEndpointPolicy.TokenResponseMaxBytes + 1);
        Encoding.UTF8.GetByteCount(body).Should().Be(BusinessCentralEndpointPolicy.TokenResponseMaxBytes + 1);

        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.OK, body);

        var result = await AcquireAsync(client);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.TokenResponseInvalid);
    }

    // ── OAuth error classification, from `error` and status only ──────────────

    [Theory]
    [InlineData("invalid_client", nameof(BusinessCentralSourceMessages.CredentialsRejected))]
    [InlineData("unauthorized_client", nameof(BusinessCentralSourceMessages.ApplicationNotAuthorized))]
    [InlineData("invalid_scope", nameof(BusinessCentralSourceMessages.TokenRequestRefused))]
    [InlineData("invalid_request", nameof(BusinessCentralSourceMessages.TokenRequestRefused))]
    [InlineData("invalid_grant", nameof(BusinessCentralSourceMessages.TokenRequestRefused))]
    [InlineData("temporarily_unavailable", nameof(BusinessCentralSourceMessages.IdentityUnavailable))]
    public async Task EachOAuthError_MapsToItsFixedMessage(string error, string expectedMessageName)
    {
        var expected = (string)typeof(BusinessCentralSourceMessages)
            .GetField(expectedMessageName)!.GetValue(null)!;

        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.BadRequest, TokenErrorBody(error));

        var result = await AcquireAsync(client);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(expected);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task AThrottleOrServerError_IsReportedAsUnavailable(HttpStatusCode status)
    {
        var (client, handler) = Build();
        handler.Respond(status, TokenErrorBody("temporarily_unavailable"));

        var result = await AcquireAsync(client);

        result.Message.Should().Be(BusinessCentralSourceMessages.IdentityUnavailable);
        handler.CallCount.Should().Be(1, "S2 performs exactly one attempt and never retries");
    }

    [Fact]
    public async Task MicrosoftsErrorDescription_TraceAndCorrelationIds_NeverReachTheMessage()
    {
        var (client, handler) = Build();
        handler.Respond(HttpStatusCode.BadRequest, TokenErrorBody("invalid_client"));

        var result = await AcquireAsync(client);

        result.Message.Should().NotContain("LEAK-CANARY-ERROR-DESCRIPTION")
            .And.NotContain("LEAK-CANARY-TRACE")
            .And.NotContain("LEAK-CANARY-CORRELATION")
            .And.NotContain("AADSTS");
    }

    // ── Transport conditions ──────────────────────────────────────────────────

    [Fact]
    public async Task AClientTimeout_IsAFailedResult_NotACancellation()
    {
        var (client, handler) = Build();
        handler.RespondTimeout();

        var result = await AcquireAsync(client);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.IdentityTimedOut);
    }

    [Fact]
    public async Task ATransportFailure_IsReportedAsUnavailable()
    {
        var (client, handler) = Build();
        handler.RespondTransportFailure();

        (await AcquireAsync(client)).Message.Should().Be(BusinessCentralSourceMessages.IdentityUnavailable);
    }

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task ARedirect_IsNeverFollowed(HttpStatusCode status)
    {
        var (client, handler) = Build();
        handler.RespondRedirect(status, "https://attacker.example.com/token");

        var result = await AcquireAsync(client);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.UnexpectedRedirect);
        handler.CallCount.Should().Be(1, "the Location header must never be dereferenced");
    }

    [Fact]
    public async Task CallerCancellation_Propagates_AndIsNeverRewrittenAsAFailure()
    {
        var (client, _) = Build();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => AcquireAsync(client, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
