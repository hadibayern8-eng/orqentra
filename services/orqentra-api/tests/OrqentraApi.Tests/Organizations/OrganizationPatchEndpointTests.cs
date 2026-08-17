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

    /// <summary>The default caller: authenticated as the organization under test.</summary>
    private HttpClient Client() => factory.CreateClientForOrg(DevOrgId.ToString());

    private HttpClient AuthedClient(string orgId) => factory.CreateClientForOrg(orgId);

    // ── Update name ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Patch_UpdatesName_WhenOnlyNameProvided()
    {
        var resp = await Client().PatchAsJsonAsync(
            "/v1/organizations/me",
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
        var resp = await Client().PatchAsJsonAsync(
            "/v1/organizations/me",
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
        var resp = await Client().PatchAsJsonAsync(
            "/v1/organizations/me",
            new { name = "New Name", timezone = "Europe/Berlin" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("name").GetString().Should().Be("New Name");
        data.GetProperty("timezone").GetString().Should().Be("Europe/Berlin");
    }

    // ── A write cannot be redirected to another tenant ────────────────────────

    /// <summary>
    /// The sharpest version of the tenant-authority rule: a WRITE aimed at another organization
    /// via the query string must land on the caller's own organization and leave the other one
    /// untouched. Before Batch C2 this parameter could select the target outright.
    /// </summary>
    [Fact]
    public async Task Patch_QueryParameterCannotRedirectTheWriteToAnotherOrg()
    {
        var otherId = Guid.NewGuid();
        factory.OrganizationRepository.Seed(new OrqentraApi.Organizations.OrganizationRecord(
            Id:       otherId,
            Name:     "Other Org",
            Slug:     "other-org",
            Timezone: "UTC",
            Region:   "us-east"));

        var resp = await Client().PatchAsJsonAsync(
            $"/v1/organizations/me?organization_id={otherId}",
            new { name = "Should Apply To DevOrg" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("id").GetString().Should().Be(DevOrgId.ToString(),
            "the token's organization is the only writable target");
        data.GetProperty("name").GetString().Should().Be("Should Apply To DevOrg");

        // The other org must be untouched.
        var other = await factory.OrganizationRepository.GetByIdAsync(otherId);
        other!.Name.Should().Be("Other Org");
    }

    // ── Validation: empty patch ───────────────────────────────────────────────

    [Fact]
    public async Task Patch_Returns400_WhenNoFieldsProvided()
    {
        var resp = await Client().PatchAsJsonAsync("/v1/organizations/me", new { });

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
        var resp = await Client().PatchAsJsonAsync("/v1/organizations/me", new { name = "   " });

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
        var resp = await AuthedClient(Guid.NewGuid().ToString())
            .PatchAsJsonAsync("/v1/organizations/me", new { name = "Ghost Org" });

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors[0].GetProperty("code").GetString().Should().Be("NOT_FOUND");
    }

    // ── Unauthenticated ───────────────────────────────────────────────────────

    [Fact]
    public async Task Patch_Returns401_WhenUnauthenticated()
    {
        var resp = await factory.CreateClient()
            .PatchAsJsonAsync("/v1/organizations/me", new { name = "Orphaned" });

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "an anonymous caller must be rejected before any tenant write is attempted");

        // And nothing may have changed.
        var org = await factory.OrganizationRepository.GetByIdAsync(DevOrgId);
        org!.Name.Should().Be("Integration Test Org");
    }
}
