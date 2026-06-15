using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// HTTP integration tests for GET /v1/connectors.
/// Verifies the AllowAnonymous + organization_id query-param path introduced to support
/// dev/local environments without a full JWT stack, while preserving org isolation.
/// </summary>
public sealed class ConnectorEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    // ── helpers ───────────────────────────────────────────────────────────────

    private HttpClient AuthedClient(string orgId)
    {
        var c = factory.CreateClient();
        TestJwtBuilder.SetOrg(c, orgId);
        return c;
    }

    private HttpClient AnonClient() => factory.CreateClient();

    private static async Task<Guid> RegisterAsync(HttpClient client)
    {
        var resp = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();
    }

    // ── GET /v1/connectors — anonymous path ───────────────────────────────────

    [Fact]
    public async Task List_WithQueryParamOrgId_ReturnsConnectors()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var authed = AuthedClient(orgId);
        await RegisterAsync(authed);

        var anon = AnonClient();
        var resp = await anon.GetAsync($"/v1/connectors?organization_id={orgId}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Should().NotBeEmpty();
    }

    [Fact]
    public async Task List_WithoutOrgId_Returns400()
    {
        var anon = AnonClient();
        var resp = await anon.GetAsync("/v1/connectors");
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task List_IsOrgScoped_DoesNotReturnOtherOrgConnectors()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        await RegisterAsync(AuthedClient(orgA));

        var anon = AnonClient();
        var resp = await anon.GetAsync($"/v1/connectors?organization_id={orgB}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Should().BeEmpty();
    }

    // ── Credential safety ─────────────────────────────────────────────────────

    [Fact]
    public async Task List_DoesNotReturnCredentialRef()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        await RegisterAsync(AuthedClient(orgId));

        var resp = await AnonClient().GetAsync($"/v1/connectors?organization_id={orgId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain("credential_ref");
        body.Should().NotContain("vault:secret");
    }

    [Fact]
    public async Task List_ReturnsCredentialsConfigured_AsBool()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        await RegisterAsync(AuthedClient(orgId));

        var resp = await AnonClient().GetAsync($"/v1/connectors?organization_id={orgId}");
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);

        var first = doc.RootElement.GetProperty("data").EnumerateArray().First();
        first.TryGetProperty("credentials_configured", out var credProp).Should().BeTrue();
        credProp.ValueKind.Should().Be(JsonValueKind.True);
    }

    // ── GET /v1/connectors/{id} — anonymous path ──────────────────────────────

    [Fact]
    public async Task GetById_WithQueryParamOrgId_ReturnsConnector()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var id = await RegisterAsync(AuthedClient(orgId));

        var resp = await AnonClient().GetAsync($"/v1/connectors/{id}?organization_id={orgId}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid()
            .Should().Be(id);
    }

    [Fact]
    public async Task GetById_DifferentOrg_Returns404()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var id = await RegisterAsync(AuthedClient(orgA));

        var resp = await AnonClient().GetAsync($"/v1/connectors/{id}?organization_id={orgB}");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Response shape ────────────────────────────────────────────────────────

    [Fact]
    public async Task List_ResponseContainsExpectedFields()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        await RegisterAsync(AuthedClient(orgId));

        var resp = await AnonClient().GetAsync($"/v1/connectors?organization_id={orgId}");
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var first = doc.RootElement.GetProperty("data").EnumerateArray().First();

        first.TryGetProperty("connector_id",         out _).Should().BeTrue();
        first.TryGetProperty("source_system",        out _).Should().BeTrue();
        first.TryGetProperty("connector_type",       out _).Should().BeTrue();
        first.TryGetProperty("health",               out _).Should().BeTrue();
        first.TryGetProperty("credentials_configured", out _).Should().BeTrue();
        first.TryGetProperty("enabled",              out _).Should().BeTrue();
    }
}
