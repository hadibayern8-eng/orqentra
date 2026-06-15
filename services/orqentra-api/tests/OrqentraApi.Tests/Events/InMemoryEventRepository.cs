using OrqentraApi.Events;
using OrqentraApi.Events.Models;

namespace OrqentraApi.Tests.Events;

public sealed class InMemoryEventRepository : IEventRepository
{
    private readonly List<EventRecord> _store = [];

    public void Seed(IEnumerable<EventRecord> records)
    {
        lock (_store) { _store.AddRange(records); }
    }

    public Task<IReadOnlyList<EventRecord>> ListRecentAsync(
        string organizationId, int limit, string? search = null, CancellationToken ct = default)
    {
        lock (_store)
        {
            var query = _store.Where(e => e.OrganizationId == organizationId);

            if (!string.IsNullOrWhiteSpace(search))
                query = query.Where(e =>
                    Contains(e.SourceSystem,   search) ||
                    Contains(e.SourceCategory, search) ||
                    Contains(e.SourceRaw,      search) ||
                    Contains(e.Department,     search) ||
                    Contains(e.Location,       search) ||
                    Contains(e.Category,       search) ||
                    Contains(e.Subcategory,    search) ||
                    Contains(e.EventId,        search));

            IReadOnlyList<EventRecord> result = query
                .OrderByDescending(e => e.IngestionTime)
                .Take(limit)
                .ToList();
            return Task.FromResult(result);
        }
    }

    private static bool Contains(string? field, string term) =>
        field?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false;

    public Task<EventRecord?> GetByIdAsync(
        string eventId, string organizationId, CancellationToken ct = default)
    {
        lock (_store)
        {
            var result = _store.FirstOrDefault(
                e => e.EventId == eventId && e.OrganizationId == organizationId);
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyDictionary<string, int>> CountTodayGroupedByConnectorAsync(
        string organizationId, CancellationToken ct = default)
    {
        lock (_store)
        {
            var todayUtc = DateTime.UtcNow.Date;
            var dict = _store
                .Where(e => e.OrganizationId == organizationId && ParseIngestionDate(e.IngestionTime) >= todayUtc)
                .GroupBy(e => e.ConnectorId)
                .ToDictionary(g => g.Key, g => g.Count());
            return Task.FromResult<IReadOnlyDictionary<string, int>>(dict);
        }
    }

    public Task<IReadOnlySet<(string RecordId, string EventType)>> GetExistingEventKeysForModelAsync(
        string organizationId, string connectorId, string modelName,
        DateTimeOffset? from = null, DateTimeOffset? to = null,
        CancellationToken ct = default)
    {
        lock (_store)
        {
            var query = _store.Where(e =>
                e.OrganizationId == organizationId &&
                e.ConnectorId    == connectorId);

            if (from.HasValue)
                query = query.Where(e => ParseIngestionDate(e.EventTime) >= from.Value.UtcDateTime);
            if (to.HasValue)
                query = query.Where(e => ParseIngestionDate(e.EventTime) <= to.Value.UtcDateTime);

            // Extract _source_record_id and _source_event_type from the payload JSON string.
            var result = new HashSet<(string, string)>();
            foreach (var e in query)
            {
                try
                {
                    if (string.IsNullOrEmpty(e.Payload)) continue;
                    using var doc = System.Text.Json.JsonDocument.Parse(e.Payload);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("_source_record_model", out var modelProp) &&
                        modelProp.GetString() == modelName &&
                        root.TryGetProperty("_source_record_id",    out var ridProp) &&
                        root.TryGetProperty("_source_event_type",   out var etProp))
                    {
                        var rid = ridProp.GetString() ?? "";
                        var et  = etProp.GetString()  ?? "";
                        if (!string.IsNullOrEmpty(rid) && !string.IsNullOrEmpty(et))
                            result.Add((rid, et));
                    }
                }
                catch { /* unparseable payload — skip */ }
            }
            return Task.FromResult<IReadOnlySet<(string, string)>>(result);
        }
    }

    public Task<long> CountByConnectorAsync(
        string organizationId, string connectorId,
        CancellationToken ct = default)
    {
        lock (_store)
        {
            var count = _store.LongCount(e =>
                e.OrganizationId == organizationId &&
                e.ConnectorId    == connectorId);
            return Task.FromResult(count);
        }
    }

    public Task<IReadOnlyDictionary<string, DateTimeOffset>> GetLastIngestionTimeGroupedByConnectorAsync(
        string organizationId, CancellationToken ct = default)
    {
        lock (_store)
        {
            var result = _store
                .Where(e => e.OrganizationId == organizationId)
                .GroupBy(e => e.ConnectorId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(e => {
                        var dt = ParseIngestionDate(e.IngestionTime);
                        return new DateTimeOffset(dt, TimeSpan.Zero);
                    }).Max());
            return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(result);
        }
    }

    public Task<DateTimeOffset?> GetLastEventTimeForModelAsync(
        string organizationId, string connectorId, string modelName,
        CancellationToken ct = default)
    {
        lock (_store)
        {
            DateTimeOffset? latest = null;
            foreach (var e in _store)
            {
                if (e.OrganizationId != organizationId || e.ConnectorId != connectorId) continue;
                if (string.IsNullOrEmpty(e.Payload)) continue;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(e.Payload);
                    if (!doc.RootElement.TryGetProperty("_source_record_model", out var m) ||
                        m.GetString() != modelName) continue;
                    var dt  = ParseIngestionDate(e.EventTime);
                    var dto = new DateTimeOffset(dt, TimeSpan.Zero);
                    if (latest is null || dto > latest) latest = dto;
                }
                catch { }
            }
            return Task.FromResult(latest);
        }
    }

    private static DateTime ParseIngestionDate(string? timeStr)
    {
        if (string.IsNullOrEmpty(timeStr)) return DateTime.MinValue;
        // ClickHouse DateTime64: "2026-06-10 12:00:00.000" — replace space with T for standard parsing
        if (DateTime.TryParse(timeStr.Replace(' ', 'T'), null, System.Globalization.DateTimeStyles.AssumeUniversal, out var dt))
            return dt.ToUniversalTime();
        return DateTime.MinValue;
    }
}
