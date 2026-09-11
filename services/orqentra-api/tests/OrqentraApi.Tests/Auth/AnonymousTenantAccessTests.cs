using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using OrqentraApi.Organizations;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Auth;

/// <summary>
/// Regression suite for the unauthenticated tenant-data exposure found in the IAM audit.
///
/// <para>
/// Tenant endpoints were once reachable with NO Authorization header at all: <c>[AllowAnonymous]</c>
/// combined with a <c>?organization_id=</c> fallback let an unauthenticated caller name any tenant.
/// RLS did not mitigate it — the API set <c>app.current_organization_id</c> to the client-supplied
/// value, so PostgreSQL scoped faithfully to whatever tenant was asked for.
/// </para>
///
/// <para>
/// Security Batch 0 contained it behind an explicit development flag. Batch C2 removed the
/// capability outright, so these tests now assert the FINAL rule with no environment carve-out:
/// anonymous request to a tenant endpoint → 401, everywhere; and the query parameter has no
/// tenant authority for anyone, authenticated or not.
/// </para>
/// </summary>
public sealed class AnonymousTenantAccessTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = "00000000-0000-0000-0000-0000000000aa";
    private const string OrgB = "00000000-0000-0000-0000-0000000000bb";

    /// <summary>Every tenant-scoped READ that was once anonymous.</summary>
    public static TheoryData<string> TenantReadEndpoints()
    {
        var data = new TheoryData<string>();
        foreach (var url in new[]
                 {
                     "/v1/connectors",
                     "/v1/users",
                     "/v1/memberships",
                     "/v1/invitations",
                     "/v1/organizations/me",
                     "/v1/events",
                     "/v1/events/recent",
                     // Three source-wide TOMBSTONES (config D5-B; sync-history, discovery C+1): still
                     // authorized first, so an anonymous caller gets 401, never the 410.
                     "/v1/connectors/odoo/config",
                     "/v1/connectors/odoo/sync-history",
                     "/v1/connectors/odoo/discovery",
                     // Two source-wide reads DELETED in C+1 — kept here DELIBERATELY. No endpoint
                     // matches them any more, and they still answer 401 only because the fallback
                     // authorization policy covers unmatched requests. This pins that a deletion
                     // never becomes an anonymous route-existence oracle.
                     "/v1/connectors/odoo",
                     "/v1/connectors/odoo/sync-plan",
                 })
        {
            data.Add(url);
        }
        return data;
    }

    /// <summary>Tenant-scoped WRITES that were once anonymous.</summary>
    public static TheoryData<string, string> TenantWriteEndpoints() =>
        new()
        {
            { "PATCH", "/v1/organizations/me" },
            { "POST",  "/v1/connectors/odoo/configure" },
            { "POST",  "/v1/connectors/odoo/test-connection" },
            { "POST",  "/v1/connectors/odoo/sync-now" },
            { "POST",  "/v1/connectors/odoo/discovery/run" },
            { "POST",  "/v1/connectors/odoo/backfill" },
        };

    // ── Anonymous tenant access is impossible, in every environment ──────────
    // The default test host runs Development — the one environment that used to allow this. There
    // is no longer a configuration that changes the outcome, so no "bypass off" variant is needed.

    [Theory]
    [MemberData(nameof(TenantReadEndpoints))]
    public async Task AnonymousRead_Returns401_AndLeaksNoTenantBody(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            $"{url} must not serve tenant data to an unauthenticated caller");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("\"data\"", "no tenant payload may be returned on a 401");
    }

    /// <summary>
    /// The parameter is gone from every action signature, but a caller can still put it on the
    /// URL. It must change nothing — an anonymous caller naming a tenant is still anonymous.
    /// </summary>
    [Theory]
    [MemberData(nameof(TenantReadEndpoints))]
    public async Task AnonymousRead_WithOrganizationIdQueryParameter_StillReturns401(string url)
    {
        var response = await factory.CreateClient().GetAsync($"{url}?organization_id={OrgA}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "the query parameter carries no tenant authority and cannot substitute for a token");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(OrgA, "a rejected request must not echo tenant identifiers");
    }

    [Theory]
    [MemberData(nameof(TenantWriteEndpoints))]
    public async Task AnonymousWrite_Returns401_BeforeMutating(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url)
        {
            Content = JsonContent.Create(new { }),
        };

        var response = await factory.CreateClient().SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            $"{method} {url} must be rejected before any tenant write is attempted");
    }

    /// <summary>
    /// The fallback policy catches endpoints that carry no authorization attribute at all.
    /// EventsController once had no class-level <c>[Authorize]</c>, so its unannotated actions
    /// were anonymous purely by omission — the exact failure mode the fallback closes.
    /// </summary>
    [Fact]
    public async Task UnannotatedEndpoint_IsCoveredByFallbackPolicy()
    {
        var response = await factory.CreateClient()
            .GetAsync($"/v1/events/{Guid.NewGuid()}/causal-chain");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "an endpoint with no explicit authorization attribute must still require authentication");
    }

    /// <summary>Health endpoints are intentionally anonymous and must stay that way.</summary>
    [Theory]
    [InlineData("/health")]
    [InlineData("/health/ready")]
    public async Task HealthEndpoints_RemainAnonymous(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);

        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized,
            "liveness and readiness are deliberately anonymous infrastructure endpoints");
    }

    // ── The token is the only tenant authority ───────────────────────────────

    [Fact]
    public async Task Authenticated_QueryParameterCannotSwitchTenant_Organizations()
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
    public async Task Authenticated_QueryParameterCannotSwitchTenant_Connectors()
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
    public async Task Authenticated_QueryParameterCannotSwitchTenant_Memberships()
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
    /// A validly signed token whose <c>org</c> claim is missing must fail closed rather than fall
    /// back to anything. Any fallback would let a valid token reach an arbitrary tenant, which is
    /// strictly worse than rejecting the token.
    /// </summary>
    [Fact]
    public async Task ValidTokenMissingOrgClaim_FailsClosed()
    {
        var client = factory.CreateClientWithToken(
            ApiWebApplicationFactory.MintToken(includeOrg: false));

        var response = await client.GetAsync($"/v1/connectors?organization_id={OrgB}");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "an authenticated caller without an org claim has no tenant to operate on");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(OrgB,
            "the query parameter must never supply tenant authority for an authenticated caller");
    }
}
