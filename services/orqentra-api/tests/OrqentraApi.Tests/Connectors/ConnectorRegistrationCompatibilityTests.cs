using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// AC-0 — THE REGISTRATION COMPATIBILITY SNAPSHOT.
///
/// Captured against `POST /v1/connectors` BEFORE the registration catalog existed, and kept permanently: the catalog is
/// presentation metadata and must never change which registrations the server accepts. Every case pins the wire status
/// and, for refusals, the error code. Two cases are DELIBERATELY permissive — Odoo's descriptor constrains neither auth
/// method nor transport mode, so an Odoo registration with `oauth2` or `webhook` is accepted today. The catalog exposes
/// the truthful choices (`api_key`, `polling`) through its own metadata precisely so these cases keep their outcome; a
/// change that tightens them is a POST behavior change and needs its own authorization.
/// </summary>
public sealed class ConnectorRegistrationCompatibilityTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly EventTypeDefinition SaleOrderCreated = new()
    {
        EventType = "sale_order_created", DefaultCategory = "commercial", DefaultSubcategory = "sales", DefaultSeverity = "info",
    };

    private static readonly EventTypeDefinition[] BusinessCentralRequired =
    [
        new() { EventType = "inventory_ledger_entry_upserted", DefaultCategory = "inventory", DefaultSubcategory = "item_ledger_entry", DefaultSeverity = "info" },
        new() { EventType = "sales_order_upserted", DefaultCategory = "commercial", DefaultSubcategory = "sales_order", DefaultSeverity = "info" },
    ];

    private static RegisterConnectorRequest Odoo(
        string auth = "api_key", string transport = "polling", int? interval = 300, string type = "erp",
        EventTypeDefinition[]? declarations = null, bool? backfill = null, string? credentialRef = null) => new()
    {
        ConnectorType = type,
        SourceSystem = "odoo",
        AuthMethod = auth,
        TransportMode = transport,
        PollingIntervalSec = interval,
        CredentialRef = credentialRef,
        EventTypeDefinitions = [.. declarations ?? [SaleOrderCreated]],
        UesMapping = [],
        RetryPolicy = new RetryPolicy { MaxRetries = 3, BackoffStrategy = "exponential", DlqTopic = "orqentra.dlq.pipeline" },
        RateLimitPolicy = new RateLimitPolicy { MaxRequestsPerMinute = 60, BurstCeiling = 10 },
        Version = "17.0",
        BackfillSupported = backfill,
    };

    private static RegisterConnectorRequest BusinessCentral(
        string auth = "oauth2", string transport = "polling", EventTypeDefinition[]? declarations = null, bool? backfill = null) => new()
    {
        ConnectorType = "erp",
        SourceSystem = "dynamics365_business_central",
        AuthMethod = auth,
        TransportMode = transport,
        PollingIntervalSec = 300,
        EventTypeDefinitions = [.. declarations ?? BusinessCentralRequired],
        UesMapping = [],
        RetryPolicy = new RetryPolicy { MaxRetries = 3, BackoffStrategy = "exponential", DlqTopic = "orqentra.dlq.pipeline" },
        RateLimitPolicy = new RateLimitPolicy { MaxRequestsPerMinute = 60, BurstCeiling = 10 },
        Version = "v2.0",
        BackfillSupported = backfill,
    };

    public static TheoryData<string, RegisterConnectorRequest, int, string?> Cases => new()
    {
        { "odoo valid", Odoo(), 201, null },
        { "odoo oauth2 (descriptor unconstrained: ACCEPTED today)", Odoo(auth: "oauth2"), 201, null },
        { "odoo webhook (descriptor unconstrained: ACCEPTED today)", Odoo(transport: "webhook", interval: null), 201, null },
        { "odoo backfill_supported=true", Odoo(backfill: true), 201, null },
        { "odoo wrong connector_type", Odoo(type: "collaboration"), 422, "VALIDATION_ERROR" },
        { "odoo undeclarable event type", Odoo(declarations: [new() { EventType = "made_up_event", DefaultCategory = "commercial", DefaultSubcategory = "sales", DefaultSeverity = "info" }]), 422, "VALIDATION_ERROR" },
        { "odoo empty declaration", Odoo(declarations: []), 422, "VALIDATION_ERROR" },
        { "odoo polling without interval", Odoo(interval: null), 422, "VALIDATION_ERROR" },
        { "odoo credential_ref supplied", Odoo(credentialRef: "vault:secret/x"), 422, "VALIDATION_ERROR" },
        { "bc valid", BusinessCentral(), 201, null },
        { "bc api_key", BusinessCentral(auth: "api_key"), 422, "VALIDATION_ERROR" },
        { "bc webhook", BusinessCentral(transport: "webhook"), 422, "VALIDATION_ERROR" },
        { "bc backfill_supported=true", BusinessCentral(backfill: true), 422, "VALIDATION_ERROR" },
        { "bc missing a required type", BusinessCentral(declarations: [BusinessCentralRequired[0]]), 422, "VALIDATION_ERROR" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task RegistrationOutcomes_AreExactlyThePreCatalogOutcomes(string name, RegisterConnectorRequest body, int status, string? code)
    {
        var response = await factory.CreateClientForOrg().PostAsJsonAsync("/v1/connectors", body);

        ((int)response.StatusCode).Should().Be(status, name);
        if (code is not null)
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be(code, name);
        }
    }

    [Fact]
    public async Task UnknownAndNonCanonicalSourceSystems_AreStillRefused()
    {
        foreach (var source in new[] { "sap", "Odoo", "odoo ", "jira" })
        {
            var body = Odoo();
            var request = new RegisterConnectorRequest
            {
                ConnectorType = body.ConnectorType, SourceSystem = source, AuthMethod = body.AuthMethod,
                TransportMode = body.TransportMode, PollingIntervalSec = body.PollingIntervalSec,
                EventTypeDefinitions = body.EventTypeDefinitions, UesMapping = body.UesMapping,
                RetryPolicy = body.RetryPolicy, RateLimitPolicy = body.RateLimitPolicy, Version = body.Version,
            };
            var response = await factory.CreateClientForOrg().PostAsJsonAsync("/v1/connectors", request);
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, source);
        }
    }

    [Fact]
    public async Task TwoConnectorsOfTheSameSource_InOneOrganization_AreBothAccepted()
    {
        var client = factory.CreateClientForOrg();
        var first = await client.PostAsJsonAsync("/v1/connectors", Odoo());
        var second = await client.PostAsJsonAsync("/v1/connectors", Odoo());
        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Created, "multiple same-source instances are allowed");
    }
}
