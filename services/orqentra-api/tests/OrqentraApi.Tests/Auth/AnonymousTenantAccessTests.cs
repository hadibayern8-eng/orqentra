using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using OrqentraApi.Organizations;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Auth;

/// <summary>
/// Security Batch 0 regression suite.
///
/// <para>
/// The audit proved that tenant endpoints were reachable with NO Authorization header at all,
/// because <c>[AllowAnonymous]</c> combined with a <c>?organization_id=</c> fallback let an
/// unauthenticated caller name any tenant. RLS did not mitigate it: the API set
/// <c>app.current_organization_id</c> to the client-supplied value, so PostgreSQL scoped
/// faithfully to whatever tenant was asked for.
/// </para>
///
/// <para>
/// These tests pin both halves of the fix: anonymous tenant access is impossible unless the
/// explicit transitional development mode is active, and an authenticated caller's org claim
/// can never be overridden by a query parameter.
/// </para>
/// </summary>
public sealed class AnonymousTenantAccessTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = "00000000-0000-0000-0000-0000000000aa";
    private const string OrgB = "00000000-0000-0000-0000-0000000000bb";

    /// <summary>Every tenant-scoped READ that was previously anonymous.</summary>
    public static TheoryData<string> AnonymousReadEndpoints()
    {
        var data = new TheoryData<string>();
        foreach (var url in new[]
                 {
                     $"/v1/connectors?organization_id={OrgA}",
                     $"/v1/users?organization_id={OrgA}",
                     $"/v1/memberships?organization_id={OrgA}",
                     $"/v1/invitations?organization_id={OrgA}",
                     $"/v1/organizations/me?organization_id={OrgA}",
                     $"/v1/events?organization_id={OrgA}",
                     $"/v1/events/recent?organization_id={OrgA}",
                     $"/v1/connectors/odoo/config?organization_id={OrgA}",
                     $"/v1/connectors/odoo?organization_id={OrgA}",
                     $"/v1/connectors/odoo/sync-history?organization_id={OrgA}",
                     $"/v1/connectors/odoo/discovery?organization_id={OrgA}",
                     $"/v1/connectors/odoo/sync-plan?organization_id={OrgA}",
                 })
        {
            data.Add(url);
        }
        return data;
    }

    /// <summary>Tenant-scoped WRITES that were previously anonymous.</summary>
    public static TheoryData<string, string> AnonymousWriteEndpoints() =>
        new()
        {
            { "PATCH", $"/v1/organizations/me?organization_id={OrgA}" },
            { "POST",  $"/v1/connectors/odoo/configure?organization_id={OrgA}" },
            { "POST",  $"/v1/connectors/odoo/test-connection?organization_id={OrgA}" },
            { "POST",  $"/v1/connectors/odoo/sync-now?organization_id={OrgA}" },
            { "POST",  $"/v1/connectors/odoo/discovery/run?organization_id={OrgA}" },
            { "POST",  $"/v1/connectors/odoo/backfill?organization_id={OrgA}" },
        };

    /// <summary>
    /// A factory with the transitional bypass explicitly OFF — i.e. how every non-development
    /// deployment is configured.
    /// </summary>
    private WebApplicationFactory<Program> BypassOff() =>
        factory.WithWebHostBuilder(b => b.UseSetting("Auth:BypassSignatureValidation", "false"));

    // ── Bypass OFF: anonymous tenant access must be impossible ───────────────

    [Theory]
    [MemberData(nameof(AnonymousReadEndpoints))]
    public async Task BypassOff_AnonymousRead_Returns401_AndLeaksNoTenantBody(string url)
    {
        var client = BypassOff().CreateClient();

        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            $"{url} must not serve tenant data to an unauthenticated caller");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(OrgA, "a rejected request must not echo tenant identifiers");
        body.Should().NotContain("\"data\"", "no tenant payload may be returned on a 401");
    }

    [Theory]
    [MemberData(nameof(AnonymousWriteEndpoints))]
    public async Task BypassOff_AnonymousWrite_Returns401_BeforeMutating(string method, string url)
    {
        var client = BypassOff().CreateClient();

        var request = new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = JsonContent.Create(new { }),
        };
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            $"{method} {url} must be rejected before any tenant write is attempted");
    }

    /// <summary>
    /// The fallback policy catches endpoints that carry no authorization attribute at all.
    /// Before this batch, EventsController had no class-level [Authorize], so its unannotated
    /// actions were anonymous purely by omission — the exact failure mode the fallback closes.
    /// </summary>
    [Fact]
    public async Task BypassOff_UnannotatedEndpoint_IsCoveredByFallbackPolicy()
    {
        var client = BypassOff().CreateClient();

        var response = await client.GetAsync(
            $"/v1/events/{Guid.NewGuid()}/causal-chain?organization_id={OrgA}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "an endpoint with no explicit authorization attribute must still require authentication");
    }

    /// <summary>Health endpoints are intentionally anonymous and must stay that way.</summary>
    [Theory]
    [InlineData("/health")]
    [InlineData("/health/ready")]
    public async Task BypassOff_HealthEndpoints_RemainAnonymous(string url)
    {
        var client = BypassOff().CreateClient();

        var response = await client.GetAsync(url);

        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized,
            "liveness and readiness are deliberately anonymous infrastructure endpoints");
    }

    // ── Bypass ON: transitional development behaviour is preserved ───────────

    [Theory]
    [MemberData(nameof(AnonymousReadEndpoints))]
    public async Task BypassOn_Development_AnonymousRead_StillWorks(string url)
    {
        // The default test host runs Development with the bypass enabled, matching local dev.
        var client = factory.CreateClient();

        var response = await client.GetAsync(url);

        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized,
            "the dashboard has no login yet and must keep working in explicit development mode");
    }

    // ── Authenticated org authority beats the query parameter ────────────────

    [Fact]
    public async Task Authenticated_OrgClaimWins_OverQueryParameter_Organizations()
    {
        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, OrgA);
        factory.OrganizationRepository.Seed(
            new OrganizationRecord(Guid.Parse(OrgA), "Org A", "org-a", "UTC", "us-east"));
        factory.OrganizationRepository.Seed(
            new OrganizationRecord(Guid.Parse(OrgB), "Org B", "org-b", "UTC", "us-east"));

        // Ask for Org B in the query string while authenticated as Org A.
        var response = await client.GetAsync($"/v1/organizations/me?organization_id={OrgB}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain(OrgA, "the authenticated org claim is authoritative");
        body.Should().NotContain(OrgB, "a query parameter must never switch the caller's tenant");
    }

    [Fact]
    public async Task Authenticated_OrgClaimWins_OverQueryParameter_Connectors()
    {
        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, OrgA);

        var response = await client.GetAsync($"/v1/connectors?organization_id={OrgB}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(OrgB,
            "an authenticated caller must not reach another tenant's connectors via the query string");
    }

    [Fact]
    public async Task Authenticated_OrgClaimWins_OverQueryParameter_Memberships()
    {
        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, OrgA);

        var response = await client.GetAsync($"/v1/memberships?organization_id={OrgB}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(OrgB,
            "an authenticated caller must not reach another tenant's memberships via the query string");
    }

    /// <summary>
    /// With the bypass OFF and no <c>Jwt:PublicKey</c> configured, Program.cs installs an
    /// unusable signing key so NOTHING authenticates — an unsigned development token included.
    ///
    /// <para>
    /// This pins genuinely fail-closed behaviour: turning the bypass off does not fall back to
    /// accepting tokens on trust. It also records an honest limitation of this batch — the real
    /// IAM-signed path cannot be exercised until a public key is wired up and IAM starts
    /// emitting the issuer the API expects. That is deliberately out of scope here.
    /// </para>
    /// </summary>
    [Fact]
    public async Task BypassOff_UnsignedDevelopmentToken_IsRejected()
    {
        var client = BypassOff().CreateClient();
        TestJwtBuilder.SetOrg(client, OrgA);

        var response = await client.GetAsync("/v1/connectors");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "with signature validation on and no key configured, no token may be accepted");
    }
}
