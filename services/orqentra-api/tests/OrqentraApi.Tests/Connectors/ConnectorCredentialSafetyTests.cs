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
        TestJwtBuilder.SetOrg(c, Guid.NewGuid().ToString());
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
                new { event_type = "invoice_posted", default_category = "ops", default_subcategory = "inv", default_severity = "info" }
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
    public async Task Register_RejectsACallerSuppliedCredentialRef()
    {
        // THIS TEST'S PREMISE IS DELIBERATELY REVERSED (D5-B).
        //
        // It used to assert that registration ACCEPTS a caller-supplied Vault path. That contract
        // could never actually work: a canonical reference embeds the connector id, and the id is
        // minted INSIDE RegisterAsync — so no caller could supply one that CredentialReference.Parse
        // would later accept. The only code that minted a usable reference was the legacy Odoo
        // configure route, as a side effect, which is why retiring that route exposed the gap.
        //
        // A supplied value is REJECTED rather than ignored. A caller who sends a reference believes
        // it will be used; silently overriding it would put their secret somewhere they did not
        // choose, discovered much later as a missing credential.
        var request = ConnectorTestData.WithCredentialRef(
            "vault:secret/orqentra/development/organizations/"
            + "00000000-0000-0000-0000-000000000001/connectors/"
            + "00000000-0000-0000-0000-000000000002");

        var resp = await Client().PostAsJsonAsync("/v1/connectors", request);

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity,
            "credential_ref is server-owned; supplying one is refused, never silently discarded");
    }

    /// <summary>
    /// EXPLICIT JSON NULL ON THE WIRE — a genuinely different case from an omitted property.
    ///
    /// Every other registration test builds a C# object and lets the serializer decide; a nullable
    /// property left unset may be omitted entirely depending on serializer settings, so those tests
    /// prove the OMITTED case and say nothing about an explicit null. A client that sends
    /// <c>"credential_ref": null</c> — which is what most generated SDKs do for an unset optional
    /// field — must be accepted, not refused as "supplied".
    ///
    /// Raw JSON is used deliberately so the wire shape is exactly what is asserted.
    /// </summary>
    [Fact]
    public async Task Register_AcceptsAnExplicitJsonNullCredentialRef()
    {
        var body = """
            {
              "connector_type": "erp",
              "source_system": "odoo",
              "auth_method": "api_key",
              "credential_ref": null,
              "transport_mode": "polling",
              "polling_interval_sec": 60,
              "version": "1.0.0",
              "event_type_definitions": [
                {
                  "event_type": "delivery_snapshot",
                  "default_category": "operational",
                  "default_subcategory": "inventory",
                  "default_severity": "warning"
                }
              ],
              "ues_mapping": { "inventory_threshold": { "event_time": "$.write_date" } },
              "retry_policy": {
                "max_retries": 3,
                "backoff_strategy": "exponential",
                "dlq_topic": "orqentra.dlq.connectors"
              },
              "rate_limit_policy": { "max_requests_per_minute": 60, "burst_ceiling": 10 }
            }
            """;

        var resp = await Client().PostAsync("/v1/connectors",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        resp.StatusCode.Should().Be(HttpStatusCode.Created,
            "an explicit null is the ABSENCE of a value, not the supply of one");

        var payload = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(payload);
        var data = doc.RootElement.GetProperty("data");

        // The server derived one anyway — proven by the connector being usable and by the reference
        // never appearing on the wire.
        data.TryGetProperty("credential_ref", out _).Should().BeFalse();
        data.GetProperty("connector_id").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Register_DerivesTheCanonicalCredentialRef_AndNeverSerializesIt()
    {
        var resp = await Client().PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.TryGetProperty("credential_ref", out _)
            .Should().BeFalse("credential_ref must never be serialized in API responses");

        // credentials_configured was REMOVED, not merely emptied. It meant "a reference string
        // exists", which a server-derived reference makes permanently true and therefore
        // meaningless. The authoritative credential state is the configuration response's
        // secrets_status — which asks Vault once, for one connector, when someone is looking at it,
        // rather than once per row behind a listing.
        data.TryGetProperty("credentials_configured", out _)
            .Should().BeFalse("reference presence is not secret presence and must not masquerade as it");
    }

    [Theory]
    [InlineData("my-raw-secret")]
    [InlineData("Bearer eyJhbGci...")]
    public async Task Update_RejectsNonVaultCredentialRef(string badRef)
    {
        var orgId = Guid.NewGuid().ToString();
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
                new { event_type = "invoice_posted", default_category = "ops", default_subcategory = "inv", default_severity = "info" }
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
        defs[0].GetProperty("event_type").GetString().Should().Be("delivery_snapshot");
    }
}
