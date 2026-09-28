using System.Collections.Concurrent;
using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace OrqentraApi.Tests.Auth;

/// <summary>
/// RESOURCE AND PRINCIPAL-CLASS ISOLATION at orqentra-api.
///
/// <para>
/// A correctly signed, correctly issued, unexpired token is not thereby a token THIS service should
/// accept. Two independent claims decide that: <c>aud</c> names which services the token may be
/// presented to, and <c>token_use</c> names which KIND of caller minted it. Neither is allowed to be
/// the only thing separating a human session from a machine credential, which is why the negatives
/// below vary exactly one of them at a time.
/// </para>
///
/// <para>
/// WHY THIS MATTERS MORE THAN AN ORDINARY AUTHORIZATION CHECK. Before this enforcement existed, the
/// API authenticated any token IAM had signed, whatever it was addressed to — and its FallbackPolicy
/// admits any authenticated principal, so such a token reached every endpoint carrying no explicit
/// authorization attribute, with the tenant resolved from the token's own <c>org</c> claim. "It would
/// have failed a role check later" was never true for those routes.
/// </para>
///
/// <para>
/// EVERY ASSERTION IS 401, NEVER 403. A 403 would mean the token authenticated and was then refused
/// by a policy — the rejection would be happening at the wrong layer, one careless authorization
/// attribute away from being accepted. These rejections happen during AUTHENTICATION, so the
/// principal is never constructed.
/// </para>
///
/// <para>
/// NON-VACUITY. Every case targets <c>/v1/connectors</c>, the same endpoint
/// <see cref="ValidHumanToken_IsAccepted"/> proves returns 200, so a 401 can only mean the token was
/// rejected and never that the route was unreachable. Nothing here mocks the validator: the real
/// <c>Program</c> boots, the real JwtBearer middleware runs, and the tokens are genuinely RS256-signed
/// with a private key the API never sees.
/// </para>
/// </summary>
public sealed class CrossResourceTokenIsolationTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string ProtectedEndpoint = "/v1/connectors";

    /// <summary>
    /// Routes that carry NO authorization attribute of their own and answer only because the
    /// fallback policy covers unmatched requests. They are the first place a wrongly accepted token
    /// would reach, so the isolation is proved against them as well as against a live endpoint.
    /// </summary>
    public static TheoryData<string> FallbackOnlyRoutes() =>
        new() { "/v1/connectors/odoo", "/v1/connectors/odoo/sync-plan" };

    private HttpClient ClientWith(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // ── A. The positive control ───────────────────────────────────────────────

    [Fact]
    public async Task ValidHumanToken_IsAccepted()
    {
        // The exact shape orqentra-iam mints: aud ["orqentra-api","orqentra-iam"], token_use "user".
        // The API validates a SINGLE audience, satisfied here by membership of the array.
        var response = await ClientWith(ApiWebApplicationFactory.MintToken()).GetAsync(ProtectedEndpoint);

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            "the valid human shape must authenticate, or every negative below would be vacuous");
    }

    // ── B, C. Audience ────────────────────────────────────────────────────────

    [Fact]
    public async Task TokenAddressedOnlyToIam_IsRejected()
    {
        var token = ApiWebApplicationFactory.MintToken(
            audiences: [ApiWebApplicationFactory.IamAudience]);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "a token addressed to another resource must not be replayable here");
    }

    [Fact]
    public async Task TokenAddressedOnlyToIngest_ButCarryingHumanClass_IsRejected()
    {
        // The audience control standing ALONE. Every other ingest-shaped case below also carries
        // token_use "service", so the class check would reject them even if the audience check were
        // widened. This one is human-classed on purpose: only the audience can fail it, which is what
        // proves orqentra-api's accepted audience is a single value and was never broadened to include
        // the ingest resource.
        var token = ApiWebApplicationFactory.MintToken(
            audiences: [ApiWebApplicationFactory.IngestAudience]);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "orqentra-api accepts its own audience only, whatever class the token claims");
    }

    [Fact]
    public async Task TokenWithNoAudience_IsRejected()
    {
        var token = ApiWebApplicationFactory.MintToken(includeAudience: false);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "an unaddressed token names no recipient");
    }

    [Fact]
    public async Task TokenWithEmptyAudienceSet_IsRejected()
    {
        // Distinct from omitting the claim: the caller asked for an audience list and supplied none.
        var token = ApiWebApplicationFactory.MintToken(audiences: []);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "an empty audience set matches nothing");
    }

    [Theory]
    [InlineData("Orqentra-Api")]
    [InlineData("ORQENTRA-API")]
    [InlineData("orqentra-api ")]
    [InlineData("orqentra-apix")]
    [InlineData("api")]
    public async Task NearMissAudience_IsRejected(string audience)
    {
        // The library documents an EXACT match. A case variant, a trailing space, a longer string
        // that merely starts with the right value, and a bare substring must all fail.
        var token = ApiWebApplicationFactory.MintToken(audiences: [audience]);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "audience matching is exact, not fuzzy");
    }

    // ── D, E, F. Principal class — every case carries a VALID API audience ─────
    //
    // That is what makes these independent controls: the audience cannot be the reason they fail.

    [Fact]
    public async Task ValidAudienceButNoTokenUse_IsRejected()
    {
        var token = ApiWebApplicationFactory.MintToken(includeTokenUse: false);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "the correct audience alone must not admit a token of unknown class");
    }

    [Fact]
    public async Task ValidAudienceButServiceTokenUse_IsRejected()
    {
        var token = ApiWebApplicationFactory.MintToken(
            tokenUse: ApiWebApplicationFactory.ServiceTokenUse);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "a machine principal must never authenticate at a human resource server");
    }

    [Theory]
    [InlineData("User")]
    [InlineData("USER")]
    [InlineData("user ")]
    [InlineData(" user")]
    [InlineData("")]
    [InlineData("users")]
    public async Task NearMissTokenUse_IsRejected(string tokenUse)
    {
        // Ordinal, case-sensitive. A culture-aware or case-insensitive comparison would admit the
        // first two, and a Trim() would admit the next two — this is the test that forbids both.
        var token = ApiWebApplicationFactory.MintToken(tokenUse: tokenUse);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "token_use is compared exactly");
    }

    // ── Duplicate token_use — the claim-array edge ────────────────────────────
    //
    // A JSON array claim materialises as one Claim per element, exactly as `aud` does. A validator
    // reading FindFirst would take the first value and silently ignore the rest, so a token carrying
    // ["user","service"] would authenticate as a human. The invariant is EXACTLY ONE claim.

    [Fact]
    public async Task DuplicateTokenUse_UserAndUser_IsRejected()
    {
        var token = ApiWebApplicationFactory.MintToken(tokenUseValues:
            [ApiWebApplicationFactory.HumanTokenUse, ApiWebApplicationFactory.HumanTokenUse]);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "even agreeing duplicates are malformed; the claim must appear exactly once");
    }

    [Fact]
    public async Task DuplicateTokenUse_UserAndService_IsRejected()
    {
        // The dangerous ordering: a FindFirst implementation sees "user" and stops.
        var token = ApiWebApplicationFactory.MintToken(tokenUseValues:
            [ApiWebApplicationFactory.HumanTokenUse, ApiWebApplicationFactory.ServiceTokenUse]);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "a conflicting pair must never resolve in the caller's favour");
    }

    [Fact]
    public async Task DuplicateTokenUse_ServiceAndUser_IsRejected()
    {
        // The reverse ordering, so the result cannot depend on which value happens to come first.
        var token = ApiWebApplicationFactory.MintToken(tokenUseValues:
            [ApiWebApplicationFactory.ServiceTokenUse, ApiWebApplicationFactory.HumanTokenUse]);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "order must not change the outcome");
    }

    // ── G. The real thing ─────────────────────────────────────────────────────

    [Fact]
    public async Task RealIngestServiceTokenShape_IsRejected()
    {
        // Not an approximation: this is what orqentra-iam's service-token endpoint mints — one
        // audience, service class, the publish scope, a real organization, no role. Signed by the
        // same key and issuer the API trusts, and unexpired.
        var token = ApiWebApplicationFactory.MintToken(
            audiences: [ApiWebApplicationFactory.IngestAudience],
            tokenUse: ApiWebApplicationFactory.ServiceTokenUse,
            includeRole: false,
            userId: "orqentra-api-connector-dispatch");

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "an ingest service token carries a real org and would otherwise resolve a tenant here");
    }

    // ── J. The routes that have no authorization attribute at all ─────────────

    [Theory]
    [MemberData(nameof(FallbackOnlyRoutes))]
    public async Task ServiceTokenShape_CannotReachFallbackPolicyOnlyRoute(string route)
    {
        var token = ApiWebApplicationFactory.MintToken(
            audiences: [ApiWebApplicationFactory.IngestAudience],
            tokenUse: ApiWebApplicationFactory.ServiceTokenUse);

        var response = await ClientWith(token).GetAsync(route);

        // 401, not 403 and not 404: the rejection happens during authentication, so the request
        // never becomes an authenticated principal that the fallback policy would admit.
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "a wrong-resource token must not reach a route whose only guard is the fallback policy");
    }

    [Theory]
    [MemberData(nameof(FallbackOnlyRoutes))]
    public async Task MissingTokenUse_CannotReachFallbackPolicyOnlyRoute(string route)
    {
        var token = ApiWebApplicationFactory.MintToken(includeTokenUse: false);

        (await ClientWith(token).GetAsync(route)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "the legacy shape must not reach a fallback-policy-only route either");
    }

    // ── Status discipline: none of these may be a 403 ─────────────────────────

    [Fact]
    public async Task ResourceAndClassRejections_AreNeverForbidden()
    {
        // A 403 anywhere here would mean the token authenticated and a policy refused it — the right
        // outcome for the wrong reason, and one attribute change away from acceptance.
        var tokens = new[]
        {
            ApiWebApplicationFactory.MintToken(audiences: [ApiWebApplicationFactory.IamAudience]),
            ApiWebApplicationFactory.MintToken(includeAudience: false),
            ApiWebApplicationFactory.MintToken(includeTokenUse: false),
            ApiWebApplicationFactory.MintToken(tokenUse: ApiWebApplicationFactory.ServiceTokenUse),
            ApiWebApplicationFactory.MintToken(tokenUseValues:
                [ApiWebApplicationFactory.HumanTokenUse, ApiWebApplicationFactory.ServiceTokenUse]),
        };

        foreach (var token in tokens)
        {
            var response = await ClientWith(token).GetAsync(ProtectedEndpoint);

            response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden,
                "resource and token-class rejection belongs to authentication, not authorization");
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
    }

    // ── H. Pre-existing controls, re-proved alongside the new ones ────────────

    [Fact]
    public async Task ExpiredOtherwiseValidHumanToken_IsStillRejected()
    {
        // Carries both new claims correctly, so it fails for its own reason and the S1b claims have
        // not quietly become the reason an expiry test passes.
        var token = ApiWebApplicationFactory.MintToken(expires: DateTime.UtcNow.AddMinutes(-1));

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "lifetime enforcement is unchanged");
    }

    [Fact]
    public async Task AnonymousCallerIsStillRejected_AndHealthStaysAnonymous()
    {
        // Two controls in one: the protected endpoint is genuinely protected, and S1b did not turn
        // a deliberately anonymous endpoint into one that demands a token.
        var anonymous = factory.CreateClient();

        (await anonymous.GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "the endpoint is protected");

        // /health is the liveness route: [AllowAnonymous], no I/O, always 200 while the process runs.
        (await anonymous.GetAsync("/health")).StatusCode
            .Should().Be(HttpStatusCode.OK,
                "health is [AllowAnonymous] and must not start requiring a bearer token");
    }

    // ── K. EXACTNESS. A near miss the LIBRARY DEFAULT would have accepted ─────

    [Fact]
    public async Task TrailingSlashAudience_IsRejected()
    {
        // This case is different in kind from the other near misses. IdentityModel's default
        // audience matching sets IgnoreTrailingSlashWhenValidatingAudience to true, so under the
        // default validator "orqentra-api/" MATCHES "orqentra-api" and this token would have
        // authenticated. Our resource identity is a protocol constant, not a URL, and has exactly
        // one spelling — so the match is ordinal and this must fail like any other wrong audience.
        var token = ApiWebApplicationFactory.MintToken(
            audiences: [ApiWebApplicationFactory.ApiAudience + "/"]);

        (await ClientWith(token).GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized,
                "a trailing slash is a different string, and the library's relaxation does not apply here");
    }

    // ── L. NON-DISCLOSURE. The caller's own audience must not come back ───────
    //
    // The audience is the one part of a rejected token that is entirely attacker-chosen. If the
    // rejection path embeds it, an unauthenticated caller can write text of their choosing into
    // this service's authentication log and have it returned in the challenge. The canary below is
    // a value that appears nowhere else in the repository, so a match cannot be a coincidence and
    // the proof does not rest on the real audience constants being uninteresting.

    /// <summary>A synthetic audience that exists only to be searched for. Never a real resource.</summary>
    private const string AudienceCanary = "s1b-log-canary-do-not-log";

    [Fact]
    public async Task RejectedAudience_IsNotEchoedToTheClient()
    {
        var token = ApiWebApplicationFactory.MintToken(audiences: [AudienceCanary]);

        var response = await ClientWith(token).GetAsync(ProtectedEndpoint);
        var body = await response.Content.ReadAsStringAsync();
        var challenge = string.Join(" ", response.Headers.WwwAuthenticate.Select(h => h.ToString()));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "the token names a resource this service is not");

        body.Should().NotContain(AudienceCanary, "the body must not reflect caller-supplied claim values");

        challenge.Should().NotContain(AudienceCanary,
            "WWW-Authenticate must not hand the caller's own audience back to them");

        challenge.Should().NotContain("error_description",
            "IncludeErrorDetails is off: a challenge states that the token was refused, never why");
    }

    [Theory]
    [InlineData("audience")]
    [InlineData("issuer")]
    [InlineData("expiry")]
    public async Task NoAuthenticationFailure_DescribesItselfInTheChallenge(string failure)
    {
        // IncludeErrorDetails is a scheme-wide option, so this is deliberately NOT only the audience
        // path: three unrelated failures, each of which the framework has a distinct description for,
        // and none of which may reach the caller. The issuer and lifetime messages still carry their
        // values in the SERVER LOG - pre-existing framework behaviour this pass does not change - but
        // the client must learn only that the token was refused.
        // Each case carries its OWN marker so a failure names the control that leaked. The issuer
        // marker deliberately avoids the word "canary": the issuer path still writes its value to
        // the SERVER LOG (IDX10205, pre-existing framework behaviour that this pass does not
        // change), and a shared marker would make a log search for the audience canary ambiguous.
        var (token, marker) = failure switch
        {
            "audience" => (ApiWebApplicationFactory.MintToken(audiences: [AudienceCanary]), AudienceCanary),
            "issuer"   => (ApiWebApplicationFactory.MintToken(issuer: "s1b-not-our-issuer"), "s1b-not-our-issuer"),
            _          => (ApiWebApplicationFactory.MintToken(expires: DateTime.UtcNow.AddMinutes(-1)), "ValidTo"),
        };

        var response = await ClientWith(token).GetAsync(ProtectedEndpoint);
        var challenge = string.Join(" ", response.Headers.WwwAuthenticate.Select(h => h.ToString()));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        challenge.Should().NotContain("error_description",
            "a challenge states that the token was refused, never why");

        challenge.Should().NotContain(marker,
            "no token-derived value may be reflected back, whichever control rejected the token");

        challenge.Should().NotContain("IDX",
            "an IdentityModel diagnostic code is exception-derived detail and belongs in the log, not the challenge");
    }

    [Fact]
    public async Task RejectedAudience_IsNotWrittenToAuthenticationLogs()
    {
        // The real JwtBearerHandler, logging through the real host pipeline. Under the library's
        // default audience validator this assertion fails: IDX10214 embeds the supplied audience and
        // the handler logs it at Information. It passes only because the custom validator raises its
        // own fixed-message exception instead.
        var captured = new ConcurrentQueue<CapturedLog>();

        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddProvider(new CaptureProvider(captured));
        }));

        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", ApiWebApplicationFactory.MintToken(audiences: [AudienceCanary]));

        (await client.GetAsync(ProtectedEndpoint)).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);

        var records = captured.ToArray();

        records.Should().NotBeEmpty("the capture provider must actually be receiving records");

        records.Should().Contain(r => r.Category.Contains("JwtBearer", StringComparison.Ordinal),
            "the authentication handler must be among the categories inspected, or this proves nothing");

        // Message AND exception: the handler logs the failure twice, once as a formatted message and
        // once with the exception object attached, and the raw value used to reach both.
        records.Should().NotContain(r => r.Message.Contains(AudienceCanary, StringComparison.Ordinal),
            "a caller-supplied audience must never be written to an authentication log message");

        records.Should().NotContain(r => r.Exception.Contains(AudienceCanary, StringComparison.Ordinal),
            "nor may it arrive through the logged exception");
    }

    [Fact]
    public async Task RejectedTokenClass_IsAlsoNonDisclosing()
    {
        // The other rejection path, for completeness: a valid audience with a machine class, so the
        // failure comes from OnTokenValidated rather than from audience validation. It must be just
        // as quiet, and it must not name the class it refused.
        var captured = new ConcurrentQueue<CapturedLog>();

        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureLogging(logging =>
        {
            logging.SetMinimumLevel(LogLevel.Trace);
            logging.AddProvider(new CaptureProvider(captured));
        }));

        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", ApiWebApplicationFactory.MintToken(
                audiences: [ApiWebApplicationFactory.ApiAudience],
                tokenUse: ApiWebApplicationFactory.ServiceTokenUse));

        var response = await client.GetAsync(ProtectedEndpoint);
        var challenge = string.Join(" ", response.Headers.WwwAuthenticate.Select(h => h.ToString()));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        challenge.Should().NotContain("error_description",
            "the class rejection must not describe itself to the caller either");

        captured.ToArray().Should().NotContain(
            r => r.Message.Contains(ApiWebApplicationFactory.ServiceTokenUse, StringComparison.Ordinal)
              || r.Exception.Contains(ApiWebApplicationFactory.ServiceTokenUse, StringComparison.Ordinal),
            "the refused token_use value is a claim value and does not belong in a log");
    }

    /// <summary>One emitted log record, reduced to the fields a disclosure proof needs.</summary>
    private sealed record CapturedLog(string Category, string Message, string Exception);

    /// <summary>
    /// Captures the host's own log records in memory. Deliberately records the formatted message and
    /// the exception separately, because the value being searched for reached them by different
    /// routes and a proof that only looked at one of them would have missed the other.
    /// </summary>
    private sealed class CaptureProvider(ConcurrentQueue<CapturedLog> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(categoryName, sink);

        public void Dispose() { }

        private sealed class CaptureLogger(string category, ConcurrentQueue<CapturedLog> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
                => sink.Enqueue(new CapturedLog(
                    category, formatter(state, exception), exception?.ToString() ?? string.Empty));
        }
    }
}
