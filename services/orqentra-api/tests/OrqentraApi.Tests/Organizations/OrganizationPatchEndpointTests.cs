using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace OrqentraApi.Tests.Organizations;

public sealed class OrganizationPatchEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>, IDisposable
{
    private static readonly Guid DevOrgId = InMemoryOrganizationRepository.DevOrgId;

    public void Dispose() => factory.OrganizationRepository.Reset();

    private HttpClient Client() => factory.CreateClient();

    private HttpClient AuthedClient(string orgId)
    {
        var c = factory.CreateClient();
        Connectors.TestJwtBuilder.SetOrg(c, orgId);
        return c;
    }

    // ── Update name ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Patch_UpdatesName_WhenOnlyNameProvided()
    {
        var client = Client();
        var resp = await client.PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={DevOrgId}",
            new { name = "Renamed Org" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("name").GetString().Should().Be("Renamed Org");
        data.GetProperty("slug").GetString().Should().Be("org-integration-test-001");
        data.GetProperty("timezone").GetString().Should().Be("UTC");
        data.GetProperty("region").GetString().Should().Be("eu-west");
    }

    // ── Update timezone ───────────────────────────────────────────────────────

    [Fact]
    public async Task Patch_UpdatesTimezone_WhenOnlyTimezoneProvided()
    {
        var client = Client();
        var resp = await client.PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={DevOrgId}",
            new { timezone = "America/New_York" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("timezone").GetString().Should().Be("America/New_York");
        data.GetProperty("name").GetString().Should().Be("Integration Test Org", "name unchanged");
    }

    // ── Update both fields ────────────────────────────────────────────────────

    [Fact]
    public async Task Patch_UpdatesBothFields_WhenBothProvided()
    {
        var client = Client();
        var resp = await client.PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={DevOrgId}",
            new { name = "New Name", timezone = "Europe/Berlin" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("name").GetString().Should().Be("New Name");
        data.GetProperty("timezone").GetString().Should().Be("Europe/Berlin");
    }

    // ── JWT overrides query param ─────────────────────────────────────────────

    [Fact]
    public async Task Patch_JwtClaimTakesPrecedenceOverQueryParam()
    {
        var otherId = Guid.NewGuid();
        factory.OrganizationRepository.Seed(new OrqentraApi.Organizations.OrganizationRecord(
            Id:       otherId,
            Name:     "Other Org",
            Slug:     "other-org",
            Timezone: "UTC",
            Region:   "us-east"));

        // JWT says DevOrgId; query param says otherId — JWT must win.
        var client = AuthedClient(DevOrgId.ToString());
        var resp = await client.PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={otherId}",
            new { name = "Should Apply To DevOrg" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("id").GetString().Should().Be(DevOrgId.ToString(),
            "JWT org must override query param org");
        data.GetProperty("name").GetString().Should().Be("Should Apply To DevOrg");

        // Other org must be unchanged.
        var other = await factory.OrganizationRepository.GetByIdAsync(otherId);
        other!.Name.Should().Be("Other Org");
    }

    // ── Validation: empty patch ───────────────────────────────────────────────

    [Fact]
    public async Task Patch_Returns400_WhenNoFieldsProvided()
    {
        var client = Client();
        var resp = await client.PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={DevOrgId}",
            new { });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("EMPTY_PATCH");
    }

    // ── Validation: empty name ────────────────────────────────────────────────

    [Fact]
    public async Task Patch_Returns400_WhenNameIsBlank()
    {
        var client = Client();
        var resp = await client.PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={DevOrgId}",
            new { name = "   " });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors[0].GetProperty("code").GetString().Should().Be("INVALID_NAME");
    }

    // ── Not found ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Patch_Returns404_WhenOrganizationDoesNotExist()
    {
        var unknownId = Guid.NewGuid();
        var client = Client();
        var resp = await client.PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={unknownId}",
            new { name = "Ghost Org" });

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors[0].GetProperty("code").GetString().Should().Be("NOT_FOUND");
    }

    // ── Missing org ID ────────────────────────────────────────────────────────

    [Fact]
    public async Task Patch_Returns400_WhenNoOrgIdProvided()
    {
        var client = Client();
        var resp = await client.PatchAsJsonAsync(
            "/v1/organizations/me",
            new { name = "Orphaned" });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors[0].GetProperty("code").GetString().Should().Be("MISSING_ORG");
    }
}
