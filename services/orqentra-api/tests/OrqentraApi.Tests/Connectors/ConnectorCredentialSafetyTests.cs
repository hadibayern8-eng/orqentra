using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Verifies credential safety rules:
/// - credential_ref must always be a Vault path (vault:secret/orqentra/...)
/// - raw credentials are rejected at both registration and update
/// - event_type_definitions must be declared and non-empty
/// </summary>
public sealed class ConnectorCredentialSafetyTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private HttpClient Client()
    {
        var c = factory.CreateClient();
        TestJwtBuilder.SetOrg(c, $"org-{Guid.NewGuid():N}");
        return c;
    }

    // ── credential_ref validation ─────────────────────────────────────────────

    [Theory]
    [InlineData("my_api_key_12345")]
    [InlineData("sk-abc123secretkey")]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("password123")]
    [InlineData("https://source-api/token?secret=abc")]
    public async Task Register_RejectsNonVaultCredentialRef(string badRef)
    {
        var payload = new
        {
            connector_type = "erp",
            source_system = "odoo",
            auth_method = "api_key",
            credential_ref = badRef,           // invalid — not a vault path
            transport_mode = "polling",
            polling_interval_sec = 60,
            event_type_definitions = new[]
            {
                new { event_type = "inv", default_category = "ops", default_subcategory = "inv", default_severity = "info" }
            },
            ues_mapping = new { },
            retry_policy = new { max_retries = 3, backoff_strategy = "linear", dlq_topic = "orqentra.dlq.c" },
            rate_limit_policy = new { max_requests_per_minute = 60, burst_ceiling = 10 },
            version = "1.0.0",
        };

        var resp = await Client().PostAsJsonAsync("/v1/connectors", payload);

        ((int)resp.StatusCode).Should().BeOneOf(new[] { 400, 422 },
            "non-vault credential_ref must be rejected");

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("errors").GetArrayLength().Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Register_AcceptsVaultPath_AndSetsCredentialsConfiguredTrue()
    {
        var resp = await Client().PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("credentials_configured").GetBoolean()
            .Should().BeTrue("a vault ref was supplied at registration");

        data.TryGetProperty("credential_ref", out _)
            .Should().BeFalse("credential_ref must never be serialized in API responses");
    }

    [Theory]
    [InlineData("my-raw-secret")]
    [InlineData("Bearer eyJhbGci...")]
    public async Task Update_RejectsNonVaultCredentialRef(string badRef)
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        // First register a valid connector
        var regResp = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        regResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var regBody = JsonDocument.Parse(await regResp.Content.ReadAsStringAsync());
        var connectorId = regBody.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();

        // Attempt to update with a non-vault credential
        var updateResp = await client.PutAsJsonAsync(
            $"/v1/connectors/{connectorId}",
            new { credential_ref = badRef });

        ((int)updateResp.StatusCode).Should().BeOneOf(new[] { 400, 422 },
            "non-vault credential_ref on update must be rejected");
    }

    // ── event_type_definitions validation ────────────────────────────────────

    [Fact]
    public async Task Register_RejectsEmptyEventTypeDefinitions()
    {
        var payload = new
        {
            connector_type = "erp",
            source_system = "odoo",
            auth_method = "api_key",
            credential_ref = "vault:secret/orqentra/test-org/connectors/odoo",
            transport_mode = "polling",
            polling_interval_sec = 60,
            event_type_definitions = Array.Empty<object>(),  // empty — must be rejected
            ues_mapping = new { },
            retry_policy = new { max_retries = 3, backoff_strategy = "linear", dlq_topic = "orqentra.dlq.c" },
            rate_limit_policy = new { max_requests_per_minute = 60, burst_ceiling = 10 },
            version = "1.0.0",
        };

        var resp = await Client().PostAsJsonAsync("/v1/connectors", payload);
        ((int)resp.StatusCode).Should().BeOneOf(new[] { 400, 422 },
            "empty event_type_definitions must be rejected");
    }

    [Fact]
    public async Task Register_RejectsPollingWithoutInterval()
    {
        var payload = new
        {
            connector_type = "erp",
            source_system = "odoo",
            auth_method = "api_key",
            credential_ref = "vault:secret/orqentra/test-org/connectors/odoo",
            transport_mode = "polling",
            // polling_interval_sec omitted intentionally
            event_type_definitions = new[]
            {
                new { event_type = "inv", default_category = "ops", default_subcategory = "inv", default_severity = "info" }
            },
            ues_mapping = new { },
            retry_policy = new { max_retries = 3, backoff_strategy = "linear", dlq_topic = "orqentra.dlq.c" },
            rate_limit_policy = new { max_requests_per_minute = 60, burst_ceiling = 10 },
            version = "1.0.0",
        };

        var resp = await Client().PostAsJsonAsync("/v1/connectors", payload);
        ((int)resp.StatusCode).Should().BeOneOf(new[] { 400, 422 },
            "polling transport without polling_interval_sec must be rejected");
    }

    // ── response safety ───────────────────────────────────────────────────────

    [Fact]
    public async Task Register_Response_DoesNotContainCredentialRef()
    {
        var resp = await Client().PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);

        doc.RootElement.GetProperty("data")
            .TryGetProperty("credential_ref", out _)
            .Should().BeFalse("credential_ref (even a Vault path) must never be returned in API responses");
    }

    [Fact]
    public async Task Register_DeclaredEventTypes_AreReturnedInResponse()
    {
        var resp = await Client().PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var defs = doc.RootElement
            .GetProperty("data")
            .GetProperty("event_type_definitions")
            .EnumerateArray()
            .ToList();

        defs.Should().HaveCount(1);
        defs[0].GetProperty("event_type").GetString().Should().Be("inventory_threshold");
    }
}
