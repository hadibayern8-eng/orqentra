using System.Net;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Events.Models;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Events;

/// <summary>
/// HTTP integration tests for GET /v1/events and GET /v1/events/{id}.
/// Uses InMemoryEventRepository (registered via ApiWebApplicationFactory)
/// so no real ClickHouse connection is required.
/// </summary>
public sealed class EventEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private static EventRecord MakeRecord(
        string orgId,
        string? eventId = null,
        string? sourceRaw = null,
        string? department = null,
        string? location = null,
        string? entityResolutionStatus = null) => new()
    {
        EventId                = eventId ?? Guid.NewGuid().ToString(),
        OrganizationId         = orgId,
        EventTime              = "2026-06-10 17:04:48.604",
        IngestionTime          = "2026-06-10 17:05:00.000",
        SourceSystem           = "odoo",
        SourceCategory         = "erp",
        ConnectorId            = Guid.NewGuid().ToString(),
        SourceRaw              = sourceRaw,
        Department             = department,
        Location               = location,
        Category               = "operational",
        Subcategory            = "logistics",
        PreliminarySeverity    = "warning",
        FinalSeverity          = null,
        EntityResolutionStatus = entityResolutionStatus,
        Payload                = """{"order_name":"S00001","order_id":"42"}""",
        Entities               = """[{"type":"product","canonical_id":"p-1"}]""",
    };

    // ── List endpoint ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetEvents_ReturnsEvents_ViaJwtOrgClaim()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgId)]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync("/v1/events");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data").EnumerateArray().ToList();
        data.Should().NotBeEmpty();
        data[0].GetProperty("organization_id").GetString().Should().Be(orgId);
        data[0].GetProperty("source_system").GetString().Should().Be("odoo");
    }

    /// <summary>
    /// This used to be the anonymous <c>?organization_id=</c> read path. It is now the negative:
    /// naming a tenant on the URL with no token gets nothing.
    /// </summary>
    [Fact]
    public async Task GetEvents_Returns401_WhenOnlyQueryParamOrgIdIsSupplied()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgId)]);

        var resp = await factory.CreateClient().GetAsync($"/v1/events?organization_id={orgId}");

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await resp.Content.ReadAsStringAsync()).Should().NotContain(orgId);
    }

    [Fact]
    public async Task GetEvents_Returns401_WhenUnauthenticated()
    {
        var resp = await factory.CreateClient().GetAsync("/v1/events");
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetEvents_ReturnsOnlyCallerOrgEvents()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgA), MakeRecord(orgB)]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgA);

        var resp = await client.GetAsync("/v1/events");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("data").EnumerateArray().ToList();

        items.Should().AllSatisfy(item =>
            item.GetProperty("organization_id").GetString().Should().Be(orgA));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(200)]
    public async Task GetEvents_RespectsLimitParameter(int limit)
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed(Enumerable.Range(0, 250).Select(_ => MakeRecord(orgId)));

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events?limit={limit}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Count().Should().BeLessOrEqualTo(limit);
    }

    [Fact]
    public async Task GetEvents_ClampsLimitAboveMax()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed(Enumerable.Range(0, 250).Select(_ => MakeRecord(orgId)));

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync("/v1/events?limit=9999");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Count().Should().BeLessOrEqualTo(200);
    }

    // ── /recent alias ─────────────────────────────────────────────────────────

    [Fact]
    public async Task GetRecentEvents_AliasWorks()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgId)]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync("/v1/events/recent");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Get by ID endpoint ────────────────────────────────────────────────────

    [Fact]
    public async Task GetEvent_ReturnsEvent_WhenFound()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(orgId, eventId.ToString())]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events/{eventId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").GetProperty("event_id").GetString()
            .Should().Be(eventId.ToString());
    }

    [Fact]
    public async Task GetEvent_Returns404_WhenEventBelongsToDifferentOrg()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(orgA, eventId.ToString())]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgB);

        var resp = await client.GetAsync($"/v1/events/{eventId}");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetEvent_Returns404_WhenEventDoesNotExist()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events/{Guid.NewGuid()}");
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetEvent_Returns401_WhenUnauthenticated()
    {
        var resp = await factory.CreateClient().GetAsync($"/v1/events/{Guid.NewGuid()}");
        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── JSON parsing ──────────────────────────────────────────────────────────

    [Fact]
    public async Task GetEvent_ReturnsPayloadAsJsonObject_NotString()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(orgId, eventId.ToString())]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events/{eventId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var payload = doc.RootElement.GetProperty("data").GetProperty("payload");

        payload.ValueKind.Should().Be(JsonValueKind.Object);
        payload.GetProperty("order_name").GetString().Should().Be("S00001");
    }

    [Fact]
    public async Task GetEvent_ReturnsEntitiesAsJsonArray_NotString()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(orgId, eventId.ToString())]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events/{eventId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var entities = doc.RootElement.GetProperty("data").GetProperty("entities");

        entities.ValueKind.Should().Be(JsonValueKind.Array);
    }

    // ── Previously-null fields ────────────────────────────────────────────────

    [Fact]
    public async Task GetEvent_ReturnsSourceRaw_WhenPresent()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(orgId, eventId.ToString(), sourceRaw: "raw-payload-body")]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events/{eventId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").GetProperty("source_raw").GetString()
            .Should().Be("raw-payload-body");
    }

    [Fact]
    public async Task GetEvent_ReturnsDepartmentAndLocation_WhenPresent()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(orgId, eventId.ToString(), department: "Engineering", location: "BH-MN-DC1")]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events/{eventId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");
        data.GetProperty("department").GetString().Should().Be("Engineering");
        data.GetProperty("location").GetString().Should().Be("BH-MN-DC1");
    }

    [Fact]
    public async Task GetEvent_ReturnsEntityResolutionStatus_WhenPresent()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(orgId, eventId.ToString(), entityResolutionStatus: "resolved")]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync($"/v1/events/{eventId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").GetProperty("entity_resolution_status").GetString()
            .Should().Be("resolved");
    }

    // ── Search parameter ──────────────────────────────────────────────────────

    [Fact]
    public async Task GetEvents_WithSearch_ReturnsMatchingEvents()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([
            MakeRecord(orgId) with { SourceSystem = "odoo"       },
            MakeRecord(orgId) with { SourceSystem = "sap-hana"   },
        ]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync("/v1/events?search=odoo");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("data").EnumerateArray().ToList();
        items.Should().HaveCount(1);
        items[0].GetProperty("source_system").GetString().Should().Be("odoo");
    }

    [Fact]
    public async Task GetEvents_WithSearch_DoesNotReturnNonMatchingEvents()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgId) with { SourceSystem = "sap-hana" }]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync("/v1/events?search=odoo");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async Task GetEvents_WithSearch_IsAlwaysOrgScoped()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([
            MakeRecord(orgA) with { SourceSystem = "odoo" },
            MakeRecord(orgB) with { SourceSystem = "odoo" },
        ]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgA);

        var resp = await client.GetAsync("/v1/events?search=odoo");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var items = doc.RootElement.GetProperty("data").EnumerateArray().ToList();
        items.Should().HaveCount(1);
        items[0].GetProperty("organization_id").GetString().Should().Be(orgA);
    }

    [Fact]
    public async Task GetEvents_WithEmptySearch_ReturnsAllRecentEvents()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgId), MakeRecord(orgId)]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync("/v1/events?search=");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").EnumerateArray().Should().HaveCount(2);
    }

    // ── meta.organization_id ──────────────────────────────────────────────────

    [Fact]
    public async Task GetEvents_MetaIncludesOrganizationId_ViaJwt()
    {
        var orgId = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgId)]);

        var client = factory.CreateClient();
        TestJwtBuilder.SetOrg(client, orgId);

        var resp = await client.GetAsync("/v1/events");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("meta").GetProperty("organization_id").GetString()
            .Should().Be(orgId);
    }

    /// <summary>
    /// The response envelope must report the token's organization, not one the caller asked for.
    /// A mismatch here would mean the envelope and the data came from different tenants.
    /// </summary>
    [Fact]
    public async Task GetEvents_MetaReportsTokenOrg_NotQueryParam()
    {
        var orgA = $"org-{Guid.NewGuid():N}";
        var orgB = $"org-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([MakeRecord(orgA)]);

        var client = factory.CreateClientForOrg(orgA);

        var resp = await client.GetAsync($"/v1/events?organization_id={orgB}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("meta").GetProperty("organization_id").GetString()
            .Should().Be(orgA);
        body.Should().NotContain(orgB);
    }
}
