using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Events.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Verifies that the connector List endpoint returns truthful "Events Today" metrics
/// sourced from ClickHouse (InMemoryEventRepository in tests), NOT from sync history
/// dispatch counts or skipped/fetched records.
/// </summary>
public sealed class ConnectorMetricsTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private HttpClient AuthedClient(string orgId)
    {
        var c = factory.CreateClient();
        TestJwtBuilder.SetOrg(c, orgId);
        return c;
    }

    private static async Task<Guid> RegisterConnectorAsync(HttpClient client)
    {
        var resp = await client.PostAsJsonAsync("/v1/connectors", ConnectorTestData.ValidPollingRequest());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();
    }

    private static async Task<JsonElement> GetConnectorHealthAsync(HttpClient client, string orgId, Guid connectorId)
    {
        var resp = await client.GetAsync($"/v1/connectors?organization_id={orgId}");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var arr = doc.RootElement.GetProperty("data").EnumerateArray().ToList();
        return arr.Single(e => e.GetProperty("connector_id").GetGuid() == connectorId)
                  .GetProperty("health").Clone();
    }

    // ── Core metric: events_ingested_today = ClickHouse count ─────────────────

    [Fact]
    public async Task EventsToday_IsZero_WhenNoEventsInClickHouse()
    {
        var orgId   = $"{Guid.NewGuid()}";
        var client  = AuthedClient(orgId);
        var connId  = await RegisterConnectorAsync(client);

        // No events seeded — factory EventRepository starts empty per-test.
        var health = await GetConnectorHealthAsync(client, orgId, connId);

        health.GetProperty("events_ingested_today").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task EventsToday_CountsOnlyClickHouseStoredEventsForConnector()
    {
        var orgId   = $"{Guid.NewGuid()}";
        var client  = AuthedClient(orgId);
        var connId  = await RegisterConnectorAsync(client);

        // Seed 3 events stored today for this connector.
        factory.EventRepository.Seed(BuildEvents(orgId, connId.ToString(), count: 3));

        var health = await GetConnectorHealthAsync(client, orgId, connId);

        health.GetProperty("events_ingested_today").GetInt32().Should().Be(3);
    }

    [Fact]
    public async Task EventsToday_IsZeroEvenWhenSyncHistoryHasFetchedAndSkippedRecords()
    {
        var orgId   = $"{Guid.NewGuid()}";
        var client  = AuthedClient(orgId);
        var connId  = await RegisterConnectorAsync(client);

        // Simulate a sync run that fetched 32 records, all skipped as duplicates.
        var runId = await factory.SyncHistoryRepository.StartRunAsync(connId, orgId, "real");
        await factory.SyncHistoryRepository.FinishRunAsync(
            runId, orgId, "success",
            recordsFetched: 32, eventsDispatched: 0, duplicatesSkipped: 32,
            failedRecords: 0, errorMessage: null);

        // No events seeded in ClickHouse — dispatched ≠ stored.
        var health = await GetConnectorHealthAsync(client, orgId, connId);

        health.GetProperty("events_ingested_today").GetInt32().Should().Be(0,
            "fetched/skipped records must NOT count as stored events");
    }

    [Fact]
    public async Task EventsToday_ScopedByOrganizationId_DoesNotLeakAcrossTenants()
    {
        var orgA   = $"{Guid.NewGuid()}";
        var orgB   = $"{Guid.NewGuid()}";
        var cliA   = AuthedClient(orgA);
        var cliB   = AuthedClient(orgB);
        var connA  = await RegisterConnectorAsync(cliA);
        var connB  = await RegisterConnectorAsync(cliB);

        // Seed 5 events for Org A only.
        factory.EventRepository.Seed(BuildEvents(orgA, connA.ToString(), count: 5));

        var healthA = await GetConnectorHealthAsync(cliA, orgA, connA);
        var healthB = await GetConnectorHealthAsync(cliB, orgB, connB);

        healthA.GetProperty("events_ingested_today").GetInt32().Should().Be(5);
        healthB.GetProperty("events_ingested_today").GetInt32().Should().Be(0,
            "org B must not see org A's events");
    }

    [Fact]
    public async Task EventsToday_ScopedByConnectorId_OnlyCountsOwnConnector()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);
        var connA  = await RegisterConnectorAsync(client);
        var connB  = await RegisterConnectorAsync(client);

        // 4 events for connector A, 1 event for connector B — same org.
        factory.EventRepository.Seed(BuildEvents(orgId, connA.ToString(), count: 4));
        factory.EventRepository.Seed(BuildEvents(orgId, connB.ToString(), count: 1));

        var healthA = await GetConnectorHealthAsync(client, orgId, connA);
        var healthB = await GetConnectorHealthAsync(client, orgId, connB);

        healthA.GetProperty("events_ingested_today").GetInt32().Should().Be(4);
        healthB.GetProperty("events_ingested_today").GetInt32().Should().Be(1);
    }

    // ── Sync activity metrics ─────────────────────────────────────────────────

    [Fact]
    public async Task RecordsFetchedToday_ReflectsTodaySyncHistoryTotals()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);
        var connId = await RegisterConnectorAsync(client);

        var runId = await factory.SyncHistoryRepository.StartRunAsync(connId, orgId, "real");
        await factory.SyncHistoryRepository.FinishRunAsync(
            runId, orgId, "success",
            recordsFetched: 15, eventsDispatched: 5, duplicatesSkipped: 10,
            failedRecords: 0, errorMessage: null);

        var health = await GetConnectorHealthAsync(client, orgId, connId);

        health.GetProperty("records_fetched_today").GetInt32().Should().Be(15);
        health.GetProperty("duplicates_skipped_today").GetInt32().Should().Be(10);
    }

    [Fact]
    public async Task DuplicatesSkippedToday_IsNotIncludedInEventsIngestedToday()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);
        var connId = await RegisterConnectorAsync(client);

        // Sync run fetched 10, all were duplicates — nothing reached ClickHouse.
        var runId = await factory.SyncHistoryRepository.StartRunAsync(connId, orgId, "real");
        await factory.SyncHistoryRepository.FinishRunAsync(
            runId, orgId, "success",
            recordsFetched: 10, eventsDispatched: 0, duplicatesSkipped: 10,
            failedRecords: 0, errorMessage: null);

        var health = await GetConnectorHealthAsync(client, orgId, connId);

        health.GetProperty("events_ingested_today").GetInt32().Should().Be(0,
            "skipped duplicates must not appear as stored events");
        health.GetProperty("duplicates_skipped_today").GetInt32().Should().Be(10);
    }

    [Fact]
    public async Task FailedRecords_DoNotIncreaseEventsIngestedToday()
    {
        var orgId  = $"{Guid.NewGuid()}";
        var client = AuthedClient(orgId);
        var connId = await RegisterConnectorAsync(client);

        // Sync run fetched 5, all failed to dispatch — ClickHouse has 0 events.
        var runId = await factory.SyncHistoryRepository.StartRunAsync(connId, orgId, "real");
        await factory.SyncHistoryRepository.FinishRunAsync(
            runId, orgId, "failed",
            recordsFetched: 5, eventsDispatched: 0, duplicatesSkipped: 0,
            failedRecords: 5, errorMessage: "ingest timeout");

        var health = await GetConnectorHealthAsync(client, orgId, connId);

        health.GetProperty("events_ingested_today").GetInt32().Should().Be(0,
            "failed dispatch records must not count as stored events");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static IEnumerable<EventRecord> BuildEvents(
        string orgId, string connectorId, int count)
    {
        var now = DateTimeOffset.UtcNow;
        return Enumerable.Range(0, count).Select(i => new EventRecord
        {
            EventId              = Guid.NewGuid().ToString(),
            OrganizationId       = orgId,
            ConnectorId          = connectorId,
            EventTime            = now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            IngestionTime        = now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            SourceSystem         = "odoo",
            SourceCategory       = "erp",
            Category             = "commercial",
            Subcategory          = "sales",
            PreliminarySeverity  = "info",
            Entities             = "[]",
            Payload              = "{}",
        });
    }
}
