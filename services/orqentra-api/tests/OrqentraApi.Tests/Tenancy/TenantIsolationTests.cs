using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Events.Models;
using OrqentraApi.Invitations;
using OrqentraApi.Organizations;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Organizations;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// End-to-end tenant-isolation tests for a second organization (org B).
///
/// Mirrors the dev-only seed in scripts/dev/seed-second-org.sql: org B has the
/// canonical UUID …0002 ("Isolation Test Org"). Uses the in-memory repositories
/// registered by ApiWebApplicationFactory, so no Postgres/ClickHouse is required.
///
/// These tests assert that org A's organizations/connectors/events never leak
/// into org B, that the same source_record_id can exist in both tenants without
/// collision, and that the Odoo idempotency key is organization-scoped.
/// </summary>
public sealed class TenantIsolationTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    // Canonical local org A (pre-seeded in InMemoryOrganizationRepository).
    private static readonly string OrgA = InMemoryOrganizationRepository.DevOrgId.ToString();

    // Canonical local org B — matches scripts/dev/seed-second-org.sql.
    private const string OrgB = "00000000-0000-0000-0000-000000000002";

    /// <summary>Seeds org B into the org repository, matching the dev seed script.</summary>
    private void SeedOrgB() => factory.OrganizationRepository.Seed(new OrganizationRecord(
        Id:       Guid.Parse(OrgB),
        Name:     "Isolation Test Org",
        Slug:     "org-isolation-test-002",
        Timezone: "America/New_York",
        Region:   "us-east"));

    private static EventRecord MakeRecord(
        string orgId, string eventId, string sourceRecordId, string? sourceRaw = null) => new()
    {
        EventId                = eventId,
        OrganizationId         = orgId,
        EventTime              = "2026-06-10 17:04:48.604",
        IngestionTime          = "2026-06-10 17:05:00.000",
        SourceSystem           = "odoo",
        SourceCategory         = "erp",
        ConnectorId            = Guid.NewGuid().ToString(),
        SourceRaw              = sourceRaw,
        Department             = null,
        Location               = null,
        Category               = "operational",
        Subcategory            = "logistics",
        PreliminarySeverity    = "warning",
        FinalSeverity          = null,
        EntityResolutionStatus = null,
        Payload                = $$"""{"_source_record_id":"{{sourceRecordId}}","_source_record_model":"sale.order","_source_event_type":"order_created"}""",
        Entities               = "[]",
    };

    // Materializes values out of the response before the JsonDocument is disposed —
    // JsonElement is a view into the document, so it must not escape the using scope.
    private static async Task<int> ReadDataCountAsync(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").GetArrayLength();
    }

    private static async Task<List<string?>> ReadDataPropAsync(HttpResponseMessage resp, string prop)
    {
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").EnumerateArray()
            .Select(e => e.TryGetProperty(prop, out var p) ? p.GetString() : null)
            .ToList();
    }

    // ── /organizations/me resolves each org independently ──────────────────────

    [Fact]
    public async Task OrgA_Me_ReturnsIntegrationTestOrg()
    {
        var client = factory.CreateClientForOrg(OrgA);
        var resp   = await client.GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("id").GetString().Should().Be(OrgA);
        data.GetProperty("name").GetString().Should().Be("Integration Test Org");
    }

    [Fact]
    public async Task OrgB_Me_ReturnsIsolationTestOrg()
    {
        SeedOrgB();

        var client = factory.CreateClientForOrg(OrgB);
        var resp   = await client.GetAsync("/v1/organizations/me");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        data.GetProperty("id").GetString().Should().Be(OrgB);
        data.GetProperty("name").GetString().Should().Be("Isolation Test Org");
        data.GetProperty("slug").GetString().Should().Be("org-isolation-test-002");
        data.GetProperty("region").GetString().Should().Be("us-east");
        data.GetProperty("timezone").GetString().Should().Be("America/New_York");
    }

    [Fact]
    public async Task OrgA_And_OrgB_Me_ReturnDistinctOrganizations()
    {
        SeedOrgB();

        // Two clients, two tokens: "me" follows the token, so distinct organizations require
        // distinct callers rather than one caller naming each tenant in turn.
        var nameA = await GetOrgNameAsync(factory.CreateClientForOrg(OrgA));
        var nameB = await GetOrgNameAsync(factory.CreateClientForOrg(OrgB));

        nameA.Should().Be("Integration Test Org");
        nameB.Should().Be("Isolation Test Org");
        nameA.Should().NotBe(nameB);

        static async Task<string?> GetOrgNameAsync(HttpClient c)
        {
            var resp = await c.GetAsync("/v1/organizations/me");
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("data").GetProperty("name").GetString();
        }
    }

    // ── Connector isolation ────────────────────────────────────────────────────

    [Fact]
    public async Task OrgB_Connectors_AreEmpty_WhenOnlyOrgAHasConnector()
    {
        // Register a connector for org A only.
        var authedA = factory.CreateClientForOrg(OrgA);
        var create = await authedA.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        create.StatusCode.Should().Be(HttpStatusCode.Created);

        // Org B must see zero connectors.
        var respB = await factory.CreateClientForOrg(OrgB).GetAsync("/v1/connectors");
        respB.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadDataCountAsync(respB)).Should().Be(0, "org B has no connectors of its own");

        // Sanity: org A does see its connector.
        var respA = await factory.CreateClientForOrg(OrgA).GetAsync("/v1/connectors");
        respA.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadDataCountAsync(respA)).Should().BeGreaterThan(0);
    }

    // ── Event isolation ────────────────────────────────────────────────────────

    [Fact]
    public async Task OrgA_Events_ReturnOnlyOrgAEvents()
    {
        var recId = $"rec-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([
            MakeRecord(OrgA, Guid.NewGuid().ToString(), recId),
            MakeRecord(OrgB, Guid.NewGuid().ToString(), recId),
        ]);

        var resp = await factory.CreateClientForOrg(OrgA).GetAsync("/v1/events?limit=200");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var orgs = await ReadDataPropAsync(resp, "organization_id");
        orgs.Should().NotBeEmpty();
        orgs.Should().AllSatisfy(o => o.Should().Be(OrgA));
    }

    [Fact]
    public async Task OrgB_Events_ReturnOnlyOrgBEvents()
    {
        var recId = $"rec-{Guid.NewGuid():N}";
        factory.EventRepository.Seed([
            MakeRecord(OrgA, Guid.NewGuid().ToString(), recId),
            MakeRecord(OrgB, Guid.NewGuid().ToString(), recId),
        ]);

        var resp = await factory.CreateClientForOrg(OrgB).GetAsync("/v1/events?limit=200");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var orgs = await ReadDataPropAsync(resp, "organization_id");
        orgs.Should().NotBeEmpty();
        orgs.Should().AllSatisfy(o => o.Should().Be(OrgB));
    }

    [Fact]
    public async Task SameSourceRecordId_DoesNotLeakOrCollide_AcrossOrgs()
    {
        // Identical source_record_id in both tenants — must produce two
        // independent events, each visible only to its own org.
        var recId   = $"SO/2026/{Guid.NewGuid():N}";
        var eventIdA = Guid.NewGuid().ToString();
        var eventIdB = Guid.NewGuid().ToString();
        factory.EventRepository.Seed([
            MakeRecord(OrgA, eventIdA, recId, sourceRaw: "org-a-raw"),
            MakeRecord(OrgB, eventIdB, recId, sourceRaw: "org-b-raw"),
        ]);

        var idsA = await ReadDataPropAsync(
            await factory.CreateClientForOrg(OrgA).GetAsync("/v1/events?limit=200"), "event_id");
        var idsB = await ReadDataPropAsync(
            await factory.CreateClientForOrg(OrgB).GetAsync("/v1/events?limit=200"), "event_id");

        // Each org sees its own event for this shared record id…
        idsA.Should().Contain(eventIdA);
        idsB.Should().Contain(eventIdB);
        // …and never the other tenant's event (no leak, no collision/dedup).
        idsA.Should().NotContain(eventIdB);
        idsB.Should().NotContain(eventIdA);
    }

    [Fact]
    public async Task OrgAEvent_FetchedWithOrgBContext_ReturnsNotFound()
    {
        var eventId = Guid.NewGuid();
        factory.EventRepository.Seed([MakeRecord(OrgA, eventId.ToString(), $"rec-{Guid.NewGuid():N}")]);

        // Org B context must NOT find org A's event.
        var respB = await factory.CreateClientForOrg(OrgB).GetAsync($"/v1/events/{eventId}");
        respB.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Sanity: org A context does find it.
        var respA = await factory.CreateClientForOrg(OrgA).GetAsync($"/v1/events/{eventId}");
        respA.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Idempotency-key guard (no production change — reflection) ───────────────

    [Fact]
    public void IdempotencyKey_IsOrgScoped_SameRecordDifferentOrgsProduceDifferentKeys()
    {
        // Guards the load-bearing isolation invariant: the Odoo idempotency key
        // (the global primary key of odoo_synced_records) must include
        // organization_id, or two tenants syncing the same record would collide.
        //
        // ITEM 11, O4 — THIS GUARD MOVED TO THE LIVE KEY PRODUCERS. It used to reflect into
        // OdooConnectorService.ComputeIdempotencyKey, which belonged to the dead RunMockSyncAsync island
        // that O4 deleted. The invariant did not die with it: EVERY reachable path that writes a claim
        // computes its own key, so each one is checked INDEPENDENTLY here. Comparing the two against each
        // other would only prove they agree — including agreeing on being wrong.
        var producers = new[]
        {
            ("Sync",     typeof(OdooModelSyncOrchestrator)),
            ("Backfill", typeof(OdooBackfillExecutor)),
        };

        foreach (var (name, owner) in producers)
        {
            var method = owner.GetMethod(
                "ComputeIdempotencyKey", BindingFlags.NonPublic | BindingFlags.Static);
            method.Should().NotBeNull(
                $"{name} ({owner.Name}) must still compute an idempotency key — tenant isolation of "
                + "odoo_synced_records depends on every live producer doing so");

            string Key(string orgId) => (string)method!.Invoke(null, new object[]
            {
                orgId, "conn-1", "sale.order", "42", "order_created", "2026-01-01 00:00:00",
            })!;

            Key(OrgA).Should().NotBe(Key(OrgB),
                "{0} ({1}): the same source record in two orgs must produce different idempotency keys",
                name, owner.Name);
            Key(OrgA).Should().Be(Key(OrgA),
                "{0} ({1}): the key must be deterministic for a given org", name, owner.Name);

            // ITEM 11, O5 — THE INSTANCE BOUNDARY, WHICH RLS CANNOT DEFEND.
            //
            // odoo_synced_records has a GLOBAL primary key on idempotency_key alone — no
            // organization_id, no connector_id. Organization variance above is what stops two TENANTS
            // colliding. Nothing above stops two CONNECTOR INSTANCES of the SAME tenant colliding, and
            // RLS never could: both rows are inside the same organization, so every policy in the
            // schema admits them equally.
            //
            // A collision would not raise. The second instance's claim would come back
            // AlreadyDispatched and be counted as a duplicate skip — silent data loss, inside one
            // tenant, with a green suite. The connector predicate on the claim statements is proven
            // separately by OdooStateOwnershipRlsTests.TheSameOrganizationsOtherConnector_IsIsolated;
            // that test passes ONE key to both connectors on purpose, so it cannot see this. Only the
            // preimage can.
            string KeyFor(string orgId, string connectorId) => (string)method!.Invoke(null, new object[]
            {
                orgId, connectorId, "sale.order", "42", "order_created", "2026-01-01 00:00:00",
            })!;

            KeyFor(OrgA, "conn-1").Should().NotBe(KeyFor(OrgA, "conn-2"),
                "{0} ({1}): one organization's two connector instances must not collide on the global "
                + "odoo_synced_records primary key", name, owner.Name);
            KeyFor(OrgA, "conn-1").Should().Be(KeyFor(OrgA, "conn-1"),
                "{0} ({1}): the key must stay deterministic for a given connector", name, owner.Name);
        }
    }

    // ── Invitation isolation ───────────────────────────────────────────────────

    [Fact]
    public async Task OrgA_Invitations_AreNotVisibleTo_OrgB()
    {
        factory.InvitationRepository.Clear();

        factory.InvitationRepository.Seed(new InvitationRecord(
            Id:             Guid.NewGuid(),
            OrganizationId: Guid.Parse(OrgA),
            Email:          "orgA-invitee@example.com",
            Role:           "analyst",
            Status:         "pending",
            ExpiresAt:      DateTimeOffset.UtcNow.AddDays(3),
            AcceptedAt:     null,
            RevokedAt:      null,
            CreatedAt:      DateTimeOffset.UtcNow.AddMinutes(-10)));

        var client = factory.CreateClient();

        // Org B must see zero invitations.
        var respB = await factory.CreateClientForOrg(OrgB).GetAsync("/v1/invitations");
        respB.StatusCode.Should().Be(HttpStatusCode.OK);
        var bodyB = await respB.Content.ReadAsStringAsync();
        using var docB = JsonDocument.Parse(bodyB);
        docB.RootElement.GetProperty("data").GetArrayLength()
            .Should().Be(0, "org B must not see org A's invitations");

        // Sanity: org A does see its own invitation.
        var respA = await factory.CreateClientForOrg(OrgA).GetAsync("/v1/invitations");
        respA.StatusCode.Should().Be(HttpStatusCode.OK);
        var bodyA = await respA.Content.ReadAsStringAsync();
        using var docA = JsonDocument.Parse(bodyA);
        docA.RootElement.GetProperty("data").GetArrayLength()
            .Should().Be(1, "org A must see its own invitation");

        factory.InvitationRepository.Clear();
    }
}
