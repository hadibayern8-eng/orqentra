using System.Net;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;

namespace OrqentraApi.Tests.Auth;

/// <summary>
/// IAM -> API token contract.
///
/// <para>
/// This is the test that would have caught the issuer mismatch: orqentra-iam emitted no
/// <c>iss</c> while orqentra-api ran with <c>ValidateIssuer = true</c>, so the two could never
/// have interoperated — and nothing failed, because the API was running on the development
/// signature bypass and no test ever exercised the protected configuration.
/// </para>
///
/// <para>
/// It mints tokens using the SAME signing contract orqentra-iam uses (RS256, issuer from
/// configuration, the sub/org/role/platform_role/jti claim set from
/// <c>jwt-payload.interface.ts</c>) and validates them through the API's REAL protected
/// configuration — public key set, bypass off, issuer validation on. If either side changes
/// algorithm, issuer handling, or a claim name, these tests fail.
/// </para>
///
/// <para>
/// Honest boundary: IAM is TypeScript and the API is .NET, so a single in-process test cannot
/// literally call IAM's signer. This pins the API half of the contract and encodes IAM's
/// half as an explicit, reviewable constant. The cross-language half is proven live by
/// authenticating against the running IAM service and calling the API with the token it
/// returns; see the batch report. Keep both — neither alone is sufficient.
/// </para>
/// </summary>
public sealed class IamTokenContractTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string Issuer = ApiWebApplicationFactory.TestIssuer;
    private const string OrgA = "00000000-0000-0000-0000-0000000000a1";
    private const string UserId = "00000000-0000-0000-0000-0000000000u1";

    /// <summary>
    /// Sentinel meaning "sign with the key the host trusts". Passing <c>null</c> through to the
    /// factory selects it; a real <see cref="RSA"/> proves the negative.
    /// </summary>
    private static readonly RSA? SigningKey = null;

    private static readonly RSA WrongKey = RSA.Create(2048);

    /// <summary>
    /// The API under test. Since Batch C2 there is only one configuration — the protected one —
    /// so this is just the shared factory, which already trusts the test signing key and
    /// validates against <see cref="Issuer"/>.
    /// </summary>
    private WebApplicationFactory<Program> ProtectedApi() => factory;

    /// <summary>
    /// Mirrors orqentra-iam's issuance: RS256, issuer from config, and the documented claim set
    /// (sub/org/role/jti, optional platform_role). Deliberately not a mock — it produces a real
    /// signed token, through the same minting path every other endpoint test uses so the contract
    /// cannot drift between them.
    /// </summary>
    private static string MintIamStyleToken(
        RSA? key,
        string issuer = Issuer,
        string org = OrgA,
        string role = "admin",
        string? platformRole = null,
        DateTime? expires = null,
        bool includeOrg = true)
        => ApiWebApplicationFactory.MintToken(
            org: org,
            role: role,
            platformRole: platformRole,
            issuer: issuer,
            key: key,
            expires: expires,
            includeOrg: includeOrg,
            userId: UserId);

    private static HttpClient WithToken(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    // ── Positive: the real contract works end to end ─────────────────────────

    [Fact]
    public async Task ValidIamToken_IsAcceptedUnderProtectedConfiguration()
    {
        var client = WithToken(ProtectedApi().CreateClient(), MintIamStyleToken(SigningKey));

        var response = await client.GetAsync("/v1/connectors");

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            "an RS256 token signed by IAM's key with the agreed issuer must be accepted");
    }

    [Fact]
    public async Task ValidIamToken_OrgClaimDrivesTenantContext()
    {
        var client = WithToken(ProtectedApi().CreateClient(), MintIamStyleToken(SigningKey, org: OrgA));

        var response = await client.GetAsync("/v1/connectors");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().NotContain("00000000-0000-0000-0000-0000000000b2",
            "only the token's own organization may appear in the response");
    }

    // ── Negative: every rejection the protected path must make ───────────────

    [Fact]
    public async Task UnsignedAlgNoneToken_IsRejected()
    {
        // The exact shape the development bypass accepts. Under protected configuration it
        // must not be accepted, or the bypass would be indistinguishable from production.
        static string B64Url(string s) =>
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s))
                .Replace('+', '-').Replace('/', '_').TrimEnd('=');

        var header = B64Url("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var payload = B64Url(
            $"{{\"sub\":\"{UserId}\",\"org\":\"{OrgA}\",\"role\":\"admin\"," +
            $"\"iss\":\"{Issuer}\",\"exp\":9999999999}}");

        var client = WithToken(ProtectedApi().CreateClient(), $"{header}.{payload}.");

        (await client.GetAsync("/v1/connectors")).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "alg:none must never be accepted");
    }

    [Fact]
    public async Task TokenSignedByWrongKey_IsRejected()
    {
        var client = WithToken(ProtectedApi().CreateClient(), MintIamStyleToken(WrongKey));

        (await client.GetAsync("/v1/connectors")).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "a valid RS256 signature from the wrong key must fail");
    }

    [Fact]
    public async Task TokenWithWrongIssuer_IsRejected()
    {
        var client = WithToken(ProtectedApi().CreateClient(),
            MintIamStyleToken(SigningKey, issuer: "some-other-issuer"));

        (await client.GetAsync("/v1/connectors")).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "issuer validation must be enforced, not decorative");
    }

    [Fact]
    public async Task ExpiredToken_IsRejected()
    {
        var client = WithToken(ProtectedApi().CreateClient(),
            MintIamStyleToken(SigningKey, expires: DateTime.UtcNow.AddMinutes(-5)));

        (await client.GetAsync("/v1/connectors")).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized, "ClockSkew is zero, so an expired token must fail immediately");
    }

    [Fact]
    public async Task MalformedToken_IsRejected()
    {
        var client = WithToken(ProtectedApi().CreateClient(), "not.a.jwt");

        (await client.GetAsync("/v1/connectors")).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// A validly signed token with no <c>org</c> claim must NOT silently fall back to the
    /// <c>?organization_id=</c> query parameter. Otherwise any token holder could select an
    /// arbitrary tenant — strictly worse than rejecting the token.
    /// </summary>
    [Fact]
    public async Task ValidTokenMissingOrgClaim_DoesNotFallBackToQueryParameter()
    {
        var client = WithToken(ProtectedApi().CreateClient(),
            MintIamStyleToken(SigningKey, includeOrg: false));

        var response = await client.GetAsync(
            "/v1/connectors?organization_id=00000000-0000-0000-0000-0000000000b2");
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().NotBe(HttpStatusCode.OK,
            "an authenticated caller without an org claim must fail closed");
        body.Should().NotContain("00000000-0000-0000-0000-0000000000b2",
            "the query parameter must never supply tenant authority for an authenticated caller");
    }

    // ── platform_role semantics survive the round trip ───────────────────────

    [Fact]
    public async Task PlatformRoleClaim_GatesPlatformEndpoints()
    {
        var withPlatform = WithToken(ProtectedApi().CreateClient(),
            MintIamStyleToken(SigningKey, platformRole: "super_admin"));
        var withoutPlatform = WithToken(ProtectedApi().CreateClient(),
            MintIamStyleToken(SigningKey));

        (await withPlatform.GetAsync("/v1/platform/health")).StatusCode
            .Should().NotBe(HttpStatusCode.Forbidden, "platform_role=super_admin must satisfy the platform policy");

        (await withoutPlatform.GetAsync("/v1/platform/health")).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "an organization admin without platform_role must be denied");
    }

    /// <summary>
    /// The separation IAM also tests from its side: an organization role of 'super_admin' is
    /// not a platform role. Both halves of the contract assert it so neither can drift alone.
    /// </summary>
    [Fact]
    public async Task OrganizationSuperAdminRole_DoesNotGrantPlatformAccess()
    {
        var client = WithToken(ProtectedApi().CreateClient(),
            MintIamStyleToken(SigningKey, role: "super_admin", platformRole: null));

        (await client.GetAsync("/v1/platform/health")).StatusCode
            .Should().Be(HttpStatusCode.Forbidden,
                "an organization-level super_admin must never reach platform surfaces");
    }

    // ── The resource boundary: which service a token is for, and which kind of caller ─────────
    //
    // IAM began minting `aud` and `token_use` in S1a; this API began enforcing them in S1b. These
    // pin BOTH halves of that contract from the API side, through the real authentication
    // pipeline, so neither can drift alone. Every case below targets /v1/connectors — the same
    // endpoint ValidIamToken_IsAcceptedUnderProtectedConfiguration proves returns 200 for a valid
    // token — so a 401 can only mean the token was rejected, never that the route was unreachable.

    [Fact]
    public async Task ValidIamToken_CarriesBothHumanAudiencesAndIsAccepted()
    {
        // The shape IAM actually mints: addressed to the API and to IAM, class 'user'. The API's
        // single-audience check is satisfied by MEMBERSHIP of the array, not by an exact array match.
        var client = WithToken(ProtectedApi().CreateClient(), ApiWebApplicationFactory.MintToken(
            issuer: Issuer,
            audiences: [ApiWebApplicationFactory.ApiAudience, ApiWebApplicationFactory.IamAudience]));

        (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.OK,
            "a token naming this API among its audiences, with token_use=user, is the valid human shape");
    }

    [Fact]
    public async Task TokenWithNoAudienceClaim_IsRejected()
    {
        // Absent, not empty. Every token minted before S1a had this shape, and there is no
        // compatibility path for them.
        var client = WithToken(ProtectedApi().CreateClient(),
            ApiWebApplicationFactory.MintToken(issuer: Issuer, includeAudience: false));

        (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "a token that names no audience cannot be addressed to this API");
    }

    [Fact]
    public async Task TokenAddressedOnlyToIam_IsRejected()
    {
        // A real human token minus this API. It is otherwise perfectly valid — signature, issuer,
        // lifetime, org, role and token_use are all correct — so only the audience can reject it.
        var client = WithToken(ProtectedApi().CreateClient(), ApiWebApplicationFactory.MintToken(
            issuer: Issuer, audiences: [ApiWebApplicationFactory.IamAudience]));

        (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "a token minted for orqentra-iam must not be replayable against orqentra-api");
    }

    [Fact]
    public async Task TokenWithValidAudienceButNoTokenUse_IsRejected()
    {
        // The audience is CORRECT here, which is what makes this an independent control: the only
        // thing wrong with the token is the missing principal class.
        var client = WithToken(ProtectedApi().CreateClient(),
            ApiWebApplicationFactory.MintToken(issuer: Issuer, includeTokenUse: false));

        (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "audience alone must not admit a token; the principal class is a separate requirement");
    }

    [Fact]
    public async Task TokenWithValidAudienceButServiceTokenUse_IsRejected()
    {
        var client = WithToken(ProtectedApi().CreateClient(), ApiWebApplicationFactory.MintToken(
            issuer: Issuer, tokenUse: ApiWebApplicationFactory.ServiceTokenUse));

        (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "a machine principal must never authenticate at a human resource server");
    }

    [Fact]
    public async Task LegacyTokenLackingBothNewClaims_IsRejected()
    {
        // Exactly what a pre-S1a IAM emitted: correct signature, issuer, lifetime, sub/org/role —
        // and neither of the two claims this boundary now depends on. There is no soak, no grace
        // window and no compatibility flag; the client refreshes and gets a compliant token.
        var client = WithToken(ProtectedApi().CreateClient(), ApiWebApplicationFactory.MintToken(
            issuer: Issuer, includeAudience: false, includeTokenUse: false));

        (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "legacy tokens are rejected rather than grandfathered");
    }
}
