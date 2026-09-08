using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Controllers;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-C2 — full HTTP-level proof for
/// <c>GET /v1/connectors/{connectorId}/odoo/discovery-detail</c>.
///
/// Runs through the REAL DI graph (real <see cref="OdooDiscoveryDetailController"/>, the real
/// <see cref="IOdooDiscoveryRepository"/> registration point) against the test host's in-memory
/// discovery repository (<see cref="ApiWebApplicationFactory.DiscoveryRepository"/>). Unlike
/// <see cref="ConnectorReadController"/>, this controller does NOT go through
/// <c>IConnectorAdapterResolver</c> or any read-provider resolver at all — it checks
/// <c>source_system == "odoo"</c> directly, so there is no 409/422 "unsupported source" case to
/// prove here; a non-Odoo source is simply 404, same as a nonexistent connector.
/// </summary>
public sealed class OdooDiscoveryDetailControllerTests
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;
    private const string OrgB = "00000000-0000-0000-0000-000000000002";
    private static readonly DateTimeOffset Epoch = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    private static ConnectorRecord SeedConnector(
        ApiWebApplicationFactory factory, string org, string sourceSystem, Guid? id = null)
    {
        var record = new ConnectorRecord
        {
            ConnectorId = id ?? Guid.NewGuid(),
            OrganizationId = org,
            ConnectorType = "erp",
            SourceSystem = sourceSystem,
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{org}/connectors/{Guid.NewGuid()}",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Version = "17.0",
            Enabled = true,
        };
        factory.Services.GetRequiredService<IConnectorRepository>()
            .CreateAsync(record).GetAwaiter().GetResult();
        return record;
    }

    private static OdooDiscoverySnapshot Snapshot(
        Guid connectorId, string org, Guid snapshotId,
        string odooVersion = "17.0", string apiMode = "xmlrpc",
        string timezone = "UTC", string dateFormat = "%Y-%m-%d") => new()
    {
        SnapshotId = snapshotId,
        OrganizationId = org,
        ConnectorId = connectorId.ToString(),
        OdooVersion = odooVersion,
        ApiMode = apiMode,
        Timezone = timezone,
        DateFormat = dateFormat,
        Modules = ["sale", "crm"],
        Status = "success",
        DiscoveredAt = Epoch,
        SyncPlan = new OdooSyncPlanResponse
        {
            OrganizationId = org,
            ConnectorId = connectorId.ToString(),
            Domains =
            [
                new OdooDiscoveryDomain
                {
                    Domain = "sales",
                    Status = "available",
                    Models =
                    [
                        new OdooDiscoveryModelResult
                        {
                            Model = "sale.order",
                            Available = true,
                            Accessible = true,
                            AvailableFields = ["id", "name"],
                            MissingFields = ["custom_field"],
                        },
                    ],
                },
            ],
        },
    };

    // ── 404: nonexistent / cross-tenant ────────────────────────────────────────

    [Fact]
    public async Task NonexistentConnector_Returns404NotFound()
    {
        using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClientForOrg(OrgA, "admin");

        var response = await client.GetAsync($"/v1/connectors/{Guid.NewGuid()}/odoo/discovery-detail");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCodeOf(response)).Should().Be("NOT_FOUND");
    }

    [Fact]
    public async Task CrossTenantConnector_Returns404_IndistinguishableFromNonexistent()
    {
        using var factory = new ApiWebApplicationFactory();
        var ownedByOrgB = SeedConnector(factory, OrgB, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var crossTenant = await client.GetAsync(
            $"/v1/connectors/{ownedByOrgB.ConnectorId}/odoo/discovery-detail");
        var nonexistent = await client.GetAsync($"/v1/connectors/{Guid.NewGuid()}/odoo/discovery-detail");

        crossTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nonexistent.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCodeOf(crossTenant)).Should().Be("NOT_FOUND");
        (await ErrorCodeOf(nonexistent)).Should().Be("NOT_FOUND");
    }

    // ── 404: same-tenant, wrong source (not "odoo") ───────────────────────────

    [Fact]
    public async Task SameTenantNonOdooConnector_Returns404_IndistinguishableFromNonexistent()
    {
        using var factory = new ApiWebApplicationFactory();
        var nonOdoo = SeedConnector(factory, OrgA, "some-other-source");

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var wrongSource = await client.GetAsync($"/v1/connectors/{nonOdoo.ConnectorId}/odoo/discovery-detail");
        var nonexistent = await client.GetAsync($"/v1/connectors/{Guid.NewGuid()}/odoo/discovery-detail");

        wrongSource.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a same-tenant connector whose source_system is not exactly 'odoo' does not have this " +
            "Odoo-shaped resource — it is not 409/422, it genuinely does not exist in this shape");
        (await ErrorCodeOf(wrongSource)).Should().Be("NOT_FOUND");
        (await ErrorCodeOf(nonexistent)).Should().Be("NOT_FOUND");
    }

    // ── 404: no snapshot ever persisted ───────────────────────────────────────

    [Fact]
    public async Task NoSnapshotPersisted_Returns404NotFound()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/odoo/discovery-detail");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCodeOf(response)).Should().Be("NOT_FOUND");
    }

    // ── Multi-instance isolation ───────────────────────────────────────────────

    [Fact]
    public async Task SameOrganization_TwoConnectors_EachSeesOnlyItsOwnDetail()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector1 = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);
        var connector2 = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        factory.DiscoveryRepository.SeedSnapshot(
            Snapshot(connector1.ConnectorId, OrgA, Guid.NewGuid(), odooVersion: "16.0"));
        factory.DiscoveryRepository.SeedSnapshot(
            Snapshot(connector2.ConnectorId, OrgA, Guid.NewGuid(), odooVersion: "17.0"));

        var client = factory.CreateClientForOrg(OrgA, "admin");

        var doc1 = await GetDetail(client, connector1.ConnectorId);
        var doc2 = await GetDetail(client, connector2.ConnectorId);

        doc1.RootElement.GetProperty("data").GetProperty("odoo_version").GetString().Should().Be("16.0");
        doc2.RootElement.GetProperty("data").GetProperty("odoo_version").GetString().Should().Be("17.0");
    }

    // ── Exact 4-field response, nothing else ──────────────────────────────────

    [Fact]
    public async Task ResponseContainsExactlyTheFourApprovedFields()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);
        factory.DiscoveryRepository.SeedSnapshot(Snapshot(connector.ConnectorId, OrgA, Guid.NewGuid()));

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/odoo/discovery-detail");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");

        var fieldNames = data.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        fieldNames.Should().Equal("api_mode", "date_format", "odoo_version", "timezone");

        data.GetProperty("odoo_version").GetString().Should().Be("17.0");
        data.GetProperty("api_mode").GetString().Should().Be("xmlrpc");
        data.GetProperty("timezone").GetString().Should().Be("UTC");
        data.GetProperty("date_format").GetString().Should().Be("%Y-%m-%d");
    }

    [Fact]
    public async Task ResponseNeverContainsDeadLegacyFields()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);
        factory.DiscoveryRepository.SeedSnapshot(Snapshot(connector.ConnectorId, OrgA, Guid.NewGuid()));

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/odoo/discovery-detail");
        var body = await response.Content.ReadAsStringAsync();

        foreach (var forbidden in new[]
        {
            "modules", "sync_plan", "domains", "models",
            "available_fields", "missing_fields", "sync_type", "priority",
            "required_fields_available", "sync_enabled_recommended",
        })
        {
            body.Should().NotContain(forbidden,
                $"the Odoo detail response must never carry dead legacy field '{forbidden}'");
        }
    }

    // ── Envelope shape ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ResponseEnvelope_HasTheStandardShape()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);
        factory.DiscoveryRepository.SeedSnapshot(Snapshot(connector.ConnectorId, OrgA, Guid.NewGuid()));

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/odoo/discovery-detail");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;

        root.TryGetProperty("data", out _).Should().BeTrue();
        root.TryGetProperty("meta", out var meta).Should().BeTrue();
        root.TryGetProperty("errors", out var errors).Should().BeTrue();
        errors.GetArrayLength().Should().Be(0);
        meta.TryGetProperty("request_id", out _).Should().BeTrue();
        meta.TryGetProperty("organization_id", out _).Should().BeTrue();
    }

    // ── No external contact ────────────────────────────────────────────────────

    [Fact]
    public void Controller_DeclaresOnlyTheDependenciesItNeeds_NoAdapterResolverNoVaultNoOdooClient()
    {
        var ctor = typeof(OdooDiscoveryDetailController).GetConstructors().Should().ContainSingle().Subject;
        var paramTypes = ctor.GetParameters().Select(p => p.ParameterType.Name).ToArray();

        paramTypes.Should().Equal("IConnectorService", "IOdooDiscoveryRepository");
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private static async Task<JsonDocument> GetDetail(HttpClient client, Guid connectorId)
    {
        var response = await client.GetAsync($"/v1/connectors/{connectorId}/odoo/discovery-detail");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
    }
}
