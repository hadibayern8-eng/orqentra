using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// HTTP integration tests for the Odoo-specific connector endpoints.
/// Uses InMemoryOdooConnectorService (swapped in ApiWebApplicationFactory).
/// </summary>
public sealed class OdooEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgId = "00000000-0000-0000-0000-000000000001";

    /// <summary>
    /// The caller. The organization rides in the token — there is no query parameter to pass —
    /// so every request below implicitly targets <see cref="OrgId"/>.
    /// </summary>
    private HttpClient Client() => factory.CreateClientForOrg(OrgId);

    private HttpClient AnonClient() => factory.CreateClient();

    // ── GET /v1/connectors/odoo ───────────────────────────────────────────────

    [Fact]
    public async Task Get_Returns404_WhenNoOdooConnector()
    {
        // InMemoryOdooConnectorService returns null by default.
        var resp = await Client().GetAsync(
            "/v1/connectors/odoo");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_Returns401_WhenUnauthenticated()
    {
        var resp = await AnonClient().GetAsync("/v1/connectors/odoo");
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── POST /v1/connectors/odoo/configure ────────────────────────────────────

    [Fact]
    public async Task Configure_IsRetired_AndWritesNothing()
    {
        // SUPERSEDES Configure_Returns200_WithConnectorResponse.
        //
        // This route was the last unaudited writer of credential material in the system: it wrote
        // the legacy snapshot, reassigned credential_ref bypassing the immutability guard, and
        // stored an api_key into Vault — with no epoch, no marker, no compare-and-set and no audit
        // record. It is now a TOMBSTONE.
        //
        // Kept rather than deleted because a cached browser bundle or an open tab will call it
        // after deployment, and a deleted route answers with a generic 404 — indistinguishable from
        // "wrong tenant", "no Odoo connector" and "typo". A named 410 says the endpoint existed and
        // is intentionally gone, which is what an operator reading logs during a cutover needs.
        var body = new
        {
            url = "https://odoo.example.com",
            database = "mydb",
            username = "admin",
            api_key = "test-key",
        };

        var resp = await Client().PostAsJsonAsync("/v1/connectors/odoo/configure", body);

        resp.StatusCode.Should().Be(HttpStatusCode.Gone);
        (await resp.Content.ReadAsStringAsync())
            .Should().Contain("ODOO_LEGACY_CONFIGURATION_RETIRED");
    }

    /// <summary>
    /// The legacy configuration READ is retired for the same reason, plus one of its own: from the
    /// adoption candidate onwards it would have returned the FROZEN legacy document while
    /// GET /v1/connectors/{id}/configuration returned the authoritative one — two representations
    /// of the same thing, disagreeing.
    /// </summary>
    [Fact]
    public async Task GetConfig_IsRetired()
    {
        var resp = await Client().GetAsync("/v1/connectors/odoo/config");

        resp.StatusCode.Should().Be(HttpStatusCode.Gone);
        (await resp.Content.ReadAsStringAsync())
            .Should().Contain("ODOO_LEGACY_CONFIGURATION_RETIRED");
    }

    [Fact]
    public async Task Configure_DoesNotReturnApiKey_InResponse()
    {
        var body = new
        {
            url = "https://odoo.example.com",
            database = "mydb",
            username = "admin",
            api_key = "super-secret-key-xyz",
        };
        var resp = await Client().PostAsJsonAsync(
            "/v1/connectors/odoo/configure",
            body);
        var content = await resp.Content.ReadAsStringAsync();
        content.Should().NotContain("super-secret-key-xyz",
            "API key must never appear in API responses");
    }

    [Fact]
    public async Task Configure_Returns401_WhenUnauthenticated()
    {
        // Credential configuration is the highest-value write on this controller: it must be
        // refused before the body is even considered.
        var body = new { url = "https://odoo.example.com", database = "db",
                         username = "admin", api_key = "key" };
        var resp = await AnonClient().PostAsJsonAsync("/v1/connectors/odoo/configure", body);
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── POST /v1/connectors/odoo/test-connection ──────────────────────────────

    [Fact]
    public async Task TestConnection_Returns200()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/test-connection",
            null);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TestConnection_ResponseContainsMockModeField()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/test-connection",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("mock_mode", out _)
            .Should().BeTrue("response must include mock_mode flag");
    }

    [Fact]
    public async Task TestConnection_Returns401_WhenUnauthenticated()
    {
        var resp = await AnonClient().PostAsync("/v1/connectors/odoo/test-connection", null);
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── POST /v1/connectors/odoo/sync-now ────────────────────────────────────

    [Fact]
    public async Task SyncNow_Returns200()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SyncNow_ResponseContainsSyncModeField()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("sync_mode", out _)
            .Should().BeTrue("response must include sync_mode");
    }

    [Fact]
    public async Task SyncNow_ResponseContainsEventsDispatched()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("events_dispatched", out _)
            .Should().BeTrue();
    }

    [Fact]
    public async Task SyncNow_ResponseContainsRecordsFetched()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("records_fetched", out _)
            .Should().BeTrue("response must include records_fetched");
    }

    [Fact]
    public async Task SyncNow_ResponseContainsFailedRecords()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("failed_records", out _)
            .Should().BeTrue("response must include failed_records");
    }

    [Fact]
    public async Task SyncNow_ResponseContainsSyncRunId()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("sync_run_id", out _)
            .Should().BeTrue("response must include sync_run_id");
    }

    [Fact]
    public async Task SyncNow_ResponseContainsStatus()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("status", out _)
            .Should().BeTrue("response must include status");
    }

    [Fact]
    public async Task SyncNow_ResponseContainsDuplicatesSkipped()
    {
        var resp = await Client().PostAsync(
            "/v1/connectors/odoo/sync-now",
            null);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").TryGetProperty("duplicates_skipped", out _)
            .Should().BeTrue("response must include duplicates_skipped");
    }

    [Fact]
    public async Task SyncNow_Returns401_WhenUnauthenticated()
    {
        var resp = await AnonClient().PostAsync("/v1/connectors/odoo/sync-now", null);
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── GET /v1/connectors/odoo/sync-history ──────────────────────────────────

    [Fact]
    public async Task SyncHistory_Returns200()
    {
        var resp = await Client().GetAsync(
            "/v1/connectors/odoo/sync-history");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SyncHistory_Returns401_WhenUnauthenticated()
    {
        var resp = await AnonClient().GetAsync("/v1/connectors/odoo/sync-history");
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SyncHistory_ResponseContainsDataArray()
    {
        var resp = await Client().GetAsync(
            "/v1/connectors/odoo/sync-history");
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.TryGetProperty("data", out var data).Should().BeTrue();
        data.ValueKind.Should().Be(JsonValueKind.Array);
    }

    // ── Credential safety ─────────────────────────────────────────────────────

    [Fact]
    public async Task NoEndpoint_ReturnsCredentialRefOrApiKey_InResponse()
    {
        var configureBody = new { url = "https://odoo.example.com", database = "db",
                                  username = "admin", api_key = "sensitive-api-key-abc" };
        await Client().PostAsJsonAsync(
            "/v1/connectors/odoo/configure",
            configureBody);

        // Verify GET also does not expose the key.
        var resp = await Client().GetAsync(
            "/v1/connectors/odoo");
        var content = await resp.Content.ReadAsStringAsync();
        content.Should().NotContain("sensitive-api-key-abc");
        content.Should().NotContain("credential_ref");
    }
}
