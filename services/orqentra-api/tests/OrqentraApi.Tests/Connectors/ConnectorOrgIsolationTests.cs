using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Verifies that every connector endpoint enforces organization_id isolation:
/// - connectors belong to the org that registered them
/// - no org can read, modify, or act on another org's connectors
/// </summary>
public sealed class ConnectorOrgIsolationTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    // ── helpers ───────────────────────────────────────────────────────────────

    private HttpClient ClientFor(string orgId)
    {
        var c = factory.CreateClient();
        TestJwtBuilder.SetOrg(c, orgId);
        return c;
    }

    private static async Task<Guid> RegisterAsync(HttpClient client)
    {
        var resp = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();
    }

    // ── tests ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Register_SetsOrganizationIdFromToken_NotFromBody()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var client = ClientFor(orgId);

        var resp = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data")
            .GetProperty("organization_id").GetString()
            .Should().Be(orgId);
    }

    [Fact]
    public async Task List_ReturnsOnlyCallerOrgConnectors()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var clientA = ClientFor(orgA);
        var clientB = ClientFor(orgB);

        // Register one connector for each org
        await RegisterAsync(clientA);
        await RegisterAsync(clientB);

        var respA = await clientA.GetAsync("/v1/connectors");
        respA.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await respA.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("data").EnumerateArray().ToList();

        items.Should().NotBeEmpty();
        items.Should().AllSatisfy(item =>
            item.GetProperty("organization_id").GetString().Should().Be(orgA));
    }

    [Fact]
    public async Task GetById_Returns404_WhenCallerIsWrongOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var clientA = ClientFor(orgA);
        var clientB = ClientFor(orgB);

        var connectorId = await RegisterAsync(clientA);

        // orgB tries to read orgA's connector
        var resp = await clientB.GetAsync($"/v1/connectors/{connectorId}");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Enable_Returns404_WhenCallerIsWrongOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var connectorId = await RegisterAsync(ClientFor(orgA));

        var resp = await ClientFor(orgB).PostAsync($"/v1/connectors/{connectorId}/enable", null);
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Disable_Returns404_WhenCallerIsWrongOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var connectorId = await RegisterAsync(ClientFor(orgA));

        var resp = await ClientFor(orgB).PostAsync($"/v1/connectors/{connectorId}/disable", null);
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Update_Returns404_WhenCallerIsWrongOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var connectorId = await RegisterAsync(ClientFor(orgA));

        var resp = await ClientFor(orgB).PutAsJsonAsync(
            $"/v1/connectors/{connectorId}",
            new { version = "2.0.0" });
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetHealth_Returns404_WhenCallerIsWrongOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var connectorId = await RegisterAsync(ClientFor(orgA));

        var resp = await ClientFor(orgB).GetAsync($"/v1/connectors/{connectorId}/health");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetLogs_Returns404_WhenCallerIsWrongOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var connectorId = await RegisterAsync(ClientFor(orgA));

        var resp = await ClientFor(orgB).GetAsync($"/v1/connectors/{connectorId}/logs");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TestConnection_Returns404_WhenCallerIsWrongOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var connectorId = await RegisterAsync(ClientFor(orgA));

        var resp = await ClientFor(orgB).PostAsync($"/v1/connectors/{connectorId}/test", null);
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_WithNoOrgId_Returns400()
    {
        // GET /v1/connectors is AllowAnonymous; missing org returns 400, not 401.
        var client = factory.CreateClient();
        var resp = await client.GetAsync("/v1/connectors");
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Register_WithNoOrgClaim_Returns401()
    {
        // POST /v1/connectors still requires a valid JWT with an org claim.
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", TestJwtBuilder.CreateToken(""));

        var resp = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
