using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace OrqentraApi.Tests.Organizations;

public sealed class OrganizationEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly Guid DevOrgId = InMemoryOrganizationRepository.DevOrgId;

    private HttpClient AuthedClient(string orgId) => factory.CreateClientForOrg(orgId);

    // ── Success path ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Me_ReturnsTheOrganizationInTheTokensOrgClaim()
    {
        var resp = await AuthedClient(DevOrgId.ToString()).GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("id").GetString().Should().Be(DevOrgId.ToString());
        data.GetProperty("name").GetString().Should().Be("Integration Test Org");
        data.GetProperty("slug").GetString().Should().Be("org-integration-test-001");
        data.GetProperty("timezone").GetString().Should().Be("UTC");
        data.GetProperty("region").GetString().Should().Be("eu-west");
    }

    /// <summary>
    /// "me" means whoever the token says. A query parameter naming another organization has no
    /// authority — the action does not even bind one — so it must change nothing.
    /// </summary>
    [Fact]
    public async Task Me_QueryParameterCannotSelectAnotherOrganization()
    {
        var otherId = Guid.NewGuid();
        // Seed a second org so we can verify which one is returned.
        factory.OrganizationRepository.Seed(new OrqentraApi.Organizations.OrganizationRecord(
            Id:       otherId,
            Name:     "Other Org",
            Slug:     "other-org",
            Timezone: "UTC",
            Region:   "us-east"));

        var client = AuthedClient(DevOrgId.ToString());
        var resp = await client.GetAsync($"/v1/organizations/me?organization_id={otherId}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var name = doc.RootElement.GetProperty("data").GetProperty("name").GetString();
        name.Should().Be("Integration Test Org", "only the token's organization may be served");
        body.Should().NotContain("Other Org");
    }

    // ── Not found ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Me_Returns404_WhenOrganizationDoesNotExist()
    {
        // A token for an organization that has been deleted (or never existed) authenticates
        // fine — it simply has nothing to return.
        var resp = await AuthedClient(Guid.NewGuid().ToString()).GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("NOT_FOUND");
    }

    // ── Unauthenticated ───────────────────────────────────────────────────────

    [Fact]
    public async Task Me_Returns401_WhenUnauthenticated()
    {
        var resp = await factory.CreateClient().GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "there is no anonymous access to tenant data in any environment");
    }

    /// <summary>
    /// The organization can only arrive in the token, so a non-UUID value means IAM issued
    /// something this service cannot use — a credential fault, not a bad request.
    /// </summary>
    [Fact]
    public async Task Me_Returns401_WhenOrgClaimIsNotAUuid()
    {
        var client = factory.CreateClientWithToken(
            ApiWebApplicationFactory.MintToken(org: "not-a-uuid"));

        (await client.GetAsync("/v1/organizations/me")).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Response envelope shape ────────────────────────────────────────────────

    [Fact]
    public async Task Me_ResponseIncludesMetaWithOrganizationId()
    {
        var resp = await AuthedClient(DevOrgId.ToString()).GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var meta = doc.RootElement.GetProperty("meta");

        meta.GetProperty("organization_id").GetString().Should().Be(DevOrgId.ToString());
        meta.GetProperty("api_version").GetString().Should().Be("1");
    }
}
