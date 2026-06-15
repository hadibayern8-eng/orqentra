using System.Net;
using System.Text.Json;
using FluentAssertions;

namespace OrqentraApi.Tests.Organizations;

public sealed class OrganizationEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly Guid DevOrgId = InMemoryOrganizationRepository.DevOrgId;

    private HttpClient AuthedClient(string orgId)
    {
        var c = factory.CreateClient();
        Connectors.TestJwtBuilder.SetOrg(c, orgId);
        return c;
    }

    // ── Success path ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Me_ReturnsOrganization_WhenOrgExistsAndQueryParamProvided()
    {
        var client = factory.CreateClient();
        var resp   = await client.GetAsync($"/v1/organizations/me?organization_id={DevOrgId}");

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

    [Fact]
    public async Task Me_ReturnsOrganization_WhenOrgExistsAndJwtClaimProvided()
    {
        var client = AuthedClient(DevOrgId.ToString());
        var resp   = await client.GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("id").GetString().Should().Be(DevOrgId.ToString());
        data.GetProperty("name").GetString().Should().Be("Integration Test Org");
    }

    [Fact]
    public async Task Me_JwtClaimTakesPrecedenceOverQueryParam()
    {
        var otherId   = Guid.NewGuid();
        // Seed a second org so we can verify which one is returned.
        factory.OrganizationRepository.Seed(new OrqentraApi.Organizations.OrganizationRecord(
            Id:       otherId,
            Name:     "Other Org",
            Slug:     "other-org",
            Timezone: "UTC",
            Region:   "us-east"));

        var client = AuthedClient(DevOrgId.ToString());
        // Query param says "other org" but JWT claim says dev org — JWT must win.
        var resp = await client.GetAsync($"/v1/organizations/me?organization_id={otherId}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var name = doc.RootElement.GetProperty("data").GetProperty("name").GetString();
        name.Should().Be("Integration Test Org", "JWT claim must override query param");
    }

    // ── Not found ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Me_Returns404_WhenOrganizationDoesNotExist()
    {
        var unknownId = Guid.NewGuid();
        var client    = factory.CreateClient();
        var resp      = await client.GetAsync($"/v1/organizations/me?organization_id={unknownId}");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("NOT_FOUND");
    }

    // ── Missing org param ─────────────────────────────────────────────────────

    [Fact]
    public async Task Me_Returns400_WhenNoOrgIdProvided()
    {
        var client = factory.CreateClient();
        var resp   = await client.GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("MISSING_ORG");
    }

    // ── Response envelope shape ────────────────────────────────────────────────

    [Fact]
    public async Task Me_ResponseIncludesMetaWithOrganizationId()
    {
        var client = factory.CreateClient();
        var resp   = await client.GetAsync($"/v1/organizations/me?organization_id={DevOrgId}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var meta = doc.RootElement.GetProperty("meta");

        meta.GetProperty("organization_id").GetString().Should().Be(DevOrgId.ToString());
        meta.GetProperty("api_version").GetString().Should().Be("1");
    }
}
