using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// HTTP integration tests for GET /v1/connectors.
///
/// <para>
/// These once verified an <c>[AllowAnonymous]</c> + <c>?organization_id=</c> path that existed so
/// local development could work without a JWT stack. Batch C2 removed it: the organization comes
/// from the caller's token, so every case below is expressed as "authenticated as org X".
/// </para>
/// </summary>
public sealed class ConnectorEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    // ── helpers ───────────────────────────────────────────────────────────────

    private HttpClient AuthedClient(string orgId) => factory.CreateClientForOrg(orgId);

    private HttpClient AnonClient() => factory.CreateClient();

    private static async Task<Guid> RegisterAsync(HttpClient client)
    {
        var resp = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();
    }

    // ── GET /v1/connectors ────────────────────────────────────────────────────

    [Fact]
    public async Task List_ReturnsConnectorsForTheTokensOrg()
    {
        var orgId = Guid.NewGuid().ToString();
        var client = AuthedClient(orgId);
        await RegisterAsync(client);

        var resp = await client.GetAsync("/v1/connectors");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Should().NotBeEmpty();
    }

    [Fact]
    public async Task List_Returns401_WhenUnauthenticated()
    {
        var resp = await AnonClient().GetAsync("/v1/connectors");

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "there is no anonymous access to tenant data in any environment");
    }

    [Fact]
    public async Task List_IsOrgScoped_DoesNotReturnOtherOrgConnectors()
    {
        var orgA = Guid.NewGuid().ToString();
        var orgB = Guid.NewGuid().ToString();
        await RegisterAsync(AuthedClient(orgA));

        var resp = await AuthedClient(orgB).GetAsync("/v1/connectors");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Should().BeEmpty();
    }

    /// <summary>
    /// Naming another organization on the URL must not reach it. The parameter is no longer bound
    /// by the action at all, so this asserts the property from the caller's side.
    /// </summary>
    [Fact]
    public async Task List_QueryParameterCannotSelectAnotherOrg()
    {
        var orgA = Guid.NewGuid().ToString();
        var orgB = Guid.NewGuid().ToString();
        await RegisterAsync(AuthedClient(orgA));

        var resp = await AuthedClient(orgB).GetAsync($"/v1/connectors?organization_id={orgA}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray()
            .Should().BeEmpty("org B must see only its own connectors regardless of the URL");
    }

    // ── Credential safety ─────────────────────────────────────────────────────

    [Fact]
    public async Task List_DoesNotReturnCredentialRef()
    {
        var orgId = Guid.NewGuid().ToString();
        var client = AuthedClient(orgId);
        await RegisterAsync(client);

        var resp = await client.GetAsync("/v1/connectors");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain("credential_ref");
        body.Should().NotContain("vault:secret");
    }

    [Fact]
    public async Task List_DoesNotClaimToKnowWhetherASecretIsStored()
    {
        // SUPERSEDES List_ReturnsCredentialsConfigured_AsBool.
        //
        // credentials_configured was defined as "a credential_ref string exists". Since D5-B
        // derives that reference at registration, it would be permanently true for every connector
        // and would say nothing at all.
        //
        // It was REMOVED rather than redefined, because the honest definition — "a required secret
        // is actually present" — cannot be answered from the connectors table. Answering it here
        // would mean one Vault read PER CONNECTOR behind a listing, and an N+1 credential lookup is
        // a worse outcome than not showing a badge.
        var orgId = Guid.NewGuid().ToString();
        var client = AuthedClient(orgId);
        await RegisterAsync(client);

        var resp = await client.GetAsync("/v1/connectors");
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);

        var first = doc.RootElement.GetProperty("data").EnumerateArray().First();
        first.TryGetProperty("credentials_configured", out _).Should().BeFalse(
            "the list route must not carry a field that only pretends to know about secrets; "
            + "GET /v1/connectors/{id}/configuration is authoritative");
        first.TryGetProperty("credential_ref", out _).Should().BeFalse(
            "and it must never carry the reference itself");
    }

    // ── GET /v1/connectors/{id} ───────────────────────────────────────────────

    [Fact]
    public async Task GetById_ReturnsConnector_ForTheTokensOrg()
    {
        var orgId = Guid.NewGuid().ToString();
        var client = AuthedClient(orgId);
        var id = await RegisterAsync(client);

        var resp = await client.GetAsync($"/v1/connectors/{id}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid()
            .Should().Be(id);
    }

    [Fact]
    public async Task GetById_DifferentOrg_Returns404()
    {
        var orgA = Guid.NewGuid().ToString();
        var orgB = Guid.NewGuid().ToString();
        var id = await RegisterAsync(AuthedClient(orgA));

        // Reported as missing rather than forbidden, so the response cannot confirm it exists.
        var resp = await AuthedClient(orgB).GetAsync($"/v1/connectors/{id}");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetById_Returns401_WhenUnauthenticated()
    {
        var orgId = Guid.NewGuid().ToString();
        var id = await RegisterAsync(AuthedClient(orgId));

        var resp = await AnonClient().GetAsync($"/v1/connectors/{id}");
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Response shape ────────────────────────────────────────────────────────

    [Fact]
    public async Task List_ResponseContainsExpectedFields()
    {
        var orgId = Guid.NewGuid().ToString();
        var client = AuthedClient(orgId);
        await RegisterAsync(client);

        var resp = await client.GetAsync("/v1/connectors");
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var first = doc.RootElement.GetProperty("data").EnumerateArray().First();

        first.TryGetProperty("connector_id",         out _).Should().BeTrue();
        first.TryGetProperty("source_system",        out _).Should().BeTrue();
        first.TryGetProperty("connector_type",       out _).Should().BeTrue();
        first.TryGetProperty("health",               out _).Should().BeTrue();
        first.TryGetProperty("credentials_configured", out _).Should().BeFalse(
            "removed in D5-B — see List_DoesNotClaimToKnowWhetherASecretIsStored");
        first.TryGetProperty("enabled",              out _).Should().BeTrue();
    }
}
