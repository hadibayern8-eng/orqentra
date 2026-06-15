using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OrqentraApi.Events.Models;

namespace OrqentraApi.Events;

public sealed class ClickHouseEventRepository(
    IHttpClientFactory httpFactory,
    IOptions<ClickHouseOptions> opts,
    ILogger<ClickHouseEventRepository> logger) : IEventRepository
{
    private readonly HttpClient _http = httpFactory.CreateClient("clickhouse");
    private readonly ClickHouseOptions _opts = opts.Value;

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // Base SELECT — shared by both list and search queries.
    private const string ListSelectBase = """
        SELECT
            event_id,
            organization_id,
            event_time,
            ingestion_time,
            source_system,
            source_category,
            connector_id,
            raw_event_id,
            source_raw,
            department,
            location,
            category,
            subcategory,
            preliminary_severity,
            final_severity,
            entities,
            entity_resolution_status,
            payload
        FROM orqentra.events FINAL
        WHERE organization_id = {org_id:String}
        """;

    // Appended when ?search= is provided. Uses positionCaseInsensitive for ClickHouse compat.
    private const string SearchClause = """
        AND (
              positionCaseInsensitive(source_system,                {search:String}) > 0
           OR positionCaseInsensitive(source_category,              {search:String}) > 0
           OR positionCaseInsensitive(coalesce(source_raw,     ''), {search:String}) > 0
           OR positionCaseInsensitive(coalesce(department,     ''), {search:String}) > 0
           OR positionCaseInsensitive(coalesce(location,       ''), {search:String}) > 0
           OR positionCaseInsensitive(category,                     {search:String}) > 0
           OR positionCaseInsensitive(subcategory,                  {search:String}) > 0
           OR positionCaseInsensitive(toString(event_id),           {search:String}) > 0
        )
        """;

    private const string ListSelectTail = """
        ORDER BY ingestion_time DESC
        LIMIT {lim:UInt32}
        FORMAT JSONEachRow
        """;

    public async Task<IReadOnlyList<EventRecord>> ListRecentAsync(
        string organizationId, int limit, string? search = null, CancellationToken ct = default)
    {
        var sql = ListSelectBase;
        if (!string.IsNullOrWhiteSpace(search))
            sql += "\n" + SearchClause;
        sql += "\n" + ListSelectTail;

        var parameters = new Dictionary<string, string>
        {
            ["org_id"] = organizationId,
            ["lim"]    = limit.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(search))
            parameters["search"] = search;

        var url = BuildUrl(parameters);
        var body = await ExecuteQueryAsync(url, sql, ct);
        return ParseJsonEachRow(body);
    }

    public async Task<IReadOnlyDictionary<string, int>> CountTodayGroupedByConnectorAsync(
        string organizationId, CancellationToken ct = default)
    {
        const string sql = """
            SELECT connector_id, count() AS n
            FROM orqentra.events FINAL
            WHERE organization_id = {org_id:String}
              AND toDate(ingestion_time) = today()
            GROUP BY connector_id
            FORMAT JSONEachRow
            """;

        var url  = BuildUrl(new() { ["org_id"] = organizationId });
        var body = await ExecuteQueryAsync(url, sql, ct);

        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc  = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.TryGetProperty("connector_id", out var cidProp) &&
                    root.TryGetProperty("n",            out var nProp))
                {
                    var cid   = cidProp.GetString() ?? "";
                    // ClickHouse JSONEachRow encodes UInt64/Int64 as JSON strings to avoid precision loss.
                    var count = nProp.ValueKind switch {
                        JsonValueKind.Number => (int)nProp.GetInt64(),
                        JsonValueKind.String when long.TryParse(nProp.GetString(), out var p) => (int)p,
                        _ => 0
                    };
                    if (!string.IsNullOrEmpty(cid))
                        result[cid] = count;
                }
            }
            catch (JsonException ex)
            {
                logger.LogWarning("CountTodayGroupedByConnectorAsync: failed to parse line: {Ex}", ex.Message);
            }
        }
        return result;
    }

    public async Task<IReadOnlySet<(string RecordId, string EventType)>> GetExistingEventKeysForModelAsync(
        string organizationId, string connectorId, string modelName,
        DateTimeOffset? from = null, DateTimeOffset? to = null,
        CancellationToken ct = default)
    {
        var sql = new StringBuilder("""
            SELECT
                JSONExtractString(payload, '_source_record_id')  AS record_id,
                JSONExtractString(payload, '_source_event_type') AS event_type
            FROM orqentra.events FINAL
            WHERE organization_id = {org_id:String}
              AND connector_id    = {connector_id:String}
              AND JSONExtractString(payload, '_source_record_model') = {model:String}
            """);

        var parameters = new Dictionary<string, string>
        {
            ["org_id"]       = organizationId,
            ["connector_id"] = connectorId,
            ["model"]        = modelName,
        };

        if (from.HasValue)
        {
            sql.Append("\n  AND toDate(event_time) >= toDate({from_date:String})");
            parameters["from_date"] = from.Value.UtcDateTime.ToString("yyyy-MM-dd");
        }
        if (to.HasValue)
        {
            sql.Append("\n  AND toDate(event_time) <= toDate({to_date:String})");
            parameters["to_date"] = to.Value.UtcDateTime.ToString("yyyy-MM-dd");
        }

        sql.Append("\nFORMAT JSONEachRow");

        var url  = BuildUrl(parameters);
        var body = await ExecuteQueryAsync(url, sql.ToString(), ct);

        var result = new HashSet<(string, string)>();
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc  = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.TryGetProperty("record_id",  out var ridProp) &&
                    root.TryGetProperty("event_type", out var etProp))
                {
                    var rid = ridProp.GetString()  ?? "";
                    var et  = etProp.GetString()   ?? "";
                    if (!string.IsNullOrEmpty(rid) && !string.IsNullOrEmpty(et))
                        result.Add((rid, et));
                }
            }
            catch (JsonException ex)
            {
                logger.LogWarning("GetExistingEventKeysForModelAsync: failed to parse line: {Ex}", ex.Message);
            }
        }
        return result;
    }

    public async Task<DateTimeOffset?> GetLastEventTimeForModelAsync(
        string organizationId, string connectorId, string modelName,
        CancellationToken ct = default)
    {
        const string sql = """
            SELECT max(event_time) AS last_event_time
            FROM orqentra.events FINAL
            WHERE organization_id = {org_id:String}
              AND connector_id    = {connector_id:String}
              AND JSONExtractString(payload, '_source_record_model') = {model:String}
            FORMAT JSONEachRow
            """;

        var url  = BuildUrl(new() { ["org_id"] = organizationId, ["connector_id"] = connectorId, ["model"] = modelName });
        var body = await ExecuteQueryAsync(url, sql, ct);

        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (!doc.RootElement.TryGetProperty("last_event_time", out var prop)) continue;
                var str = prop.GetString();
                // ClickHouse returns "0000-00-00 00:00:00.000" or epoch when table is empty.
                if (string.IsNullOrEmpty(str) || str.StartsWith("0000") || str == "1970-01-01 00:00:00.000")
                    continue;
                if (DateTimeOffset.TryParse(str.Replace(' ', 'T'), null,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out var dto))
                    return dto;
            }
            catch (JsonException ex)
            {
                logger.LogWarning("GetLastEventTimeForModelAsync: failed to parse line: {Ex}", ex.Message);
            }
        }
        return null;
    }

    public async Task<long> CountByConnectorAsync(
        string organizationId, string connectorId,
        CancellationToken ct = default)
    {
        const string sql = """
            SELECT count() AS n
            FROM orqentra.events FINAL
            WHERE organization_id = {org_id:String}
              AND connector_id    = {connector_id:String}
            FORMAT JSONEachRow
            """;

        var url  = BuildUrl(new() { ["org_id"] = organizationId, ["connector_id"] = connectorId });
        var body = await ExecuteQueryAsync(url, sql, ct);

        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("n", out var nProp))
                    return nProp.ValueKind switch {
                        JsonValueKind.Number => nProp.GetInt64(),
                        JsonValueKind.String when long.TryParse(nProp.GetString(), out var p) => p,
                        _ => 0L
                    };
            }
            catch (JsonException ex)
            {
                logger.LogWarning("CountByConnectorAsync: failed to parse line: {Ex}", ex.Message);
            }
        }
        return 0L;
    }

    public async Task<EventRecord?> GetByIdAsync(
        string eventId, string organizationId, CancellationToken ct = default)
    {
        const string sql = """
            SELECT
                event_id,
                organization_id,
                event_time,
                ingestion_time,
                source_system,
                source_category,
                connector_id,
                raw_event_id,
                source_raw,
                department,
                location,
                category,
                subcategory,
                preliminary_severity,
                final_severity,
                entities,
                entity_resolution_status,
                payload
            FROM orqentra.events FINAL
            WHERE event_id = toUUID({event_id:String})
              AND organization_id = {org_id:String}
            LIMIT 1
            FORMAT JSONEachRow
            """;

        var url = BuildUrl(new() { ["event_id"] = eventId, ["org_id"] = organizationId });
        var body = await ExecuteQueryAsync(url, sql, ct);
        return ParseJsonEachRow(body).FirstOrDefault();
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> GetLastIngestionTimeGroupedByConnectorAsync(
        string organizationId, CancellationToken ct = default)
    {
        const string sql = """
            SELECT connector_id, max(ingestion_time) AS last_ingested
            FROM orqentra.events FINAL
            WHERE organization_id = {org_id:String}
            GROUP BY connector_id
            FORMAT JSONEachRow
            """;

        var url  = BuildUrl(new() { ["org_id"] = organizationId });
        var body = await ExecuteQueryAsync(url, sql, ct);

        var result = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc  = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.TryGetProperty("connector_id", out var cidProp) &&
                    root.TryGetProperty("last_ingested", out var tsProp))
                {
                    var cid = cidProp.GetString() ?? "";
                    var str = tsProp.GetString() ?? "";
                    if (!string.IsNullOrEmpty(cid) && !string.IsNullOrEmpty(str) &&
                        !str.StartsWith("0000") && str != "1970-01-01 00:00:00.000")
                    {
                        if (DateTimeOffset.TryParse(str.Replace(' ', 'T'), null,
                                System.Globalization.DateTimeStyles.AssumeUniversal, out var dto))
                            result[cid] = dto;
                    }
                }
            }
            catch (JsonException ex)
            {
                logger.LogWarning("GetLastIngestionTimeGroupedByConnectorAsync: failed to parse line: {Ex}", ex.Message);
            }
        }
        return result;
    }

    private async Task<string> ExecuteQueryAsync(string url, string sql, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        // Pass credentials in headers to keep them out of logs and URLs.
        request.Headers.Add("X-ClickHouse-User", _opts.Username);
        request.Headers.Add("X-ClickHouse-Key", _opts.Password);
        request.Content = new StringContent(sql, Encoding.UTF8, "text/plain");

        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            logger.LogError("ClickHouse query failed {Status}: {Error}", (int)response.StatusCode, error);
            response.EnsureSuccessStatusCode(); // throws HttpRequestException
        }

        return await response.Content.ReadAsStringAsync(ct);
    }

    private string BuildUrl(Dictionary<string, string> parameters)
    {
        var sb = new StringBuilder();
        sb.Append(_opts.Url.TrimEnd('/'));
        sb.Append($"/?database={Uri.EscapeDataString(_opts.Database)}");
        foreach (var (key, value) in parameters)
            sb.Append($"&param_{key}={Uri.EscapeDataString(value)}");
        return sb.ToString();
    }

    private static IReadOnlyList<EventRecord> ParseJsonEachRow(string body)
    {
        var results = new List<EventRecord>();
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var record = JsonSerializer.Deserialize<EventRecord>(line, JsonOpts);
            if (record is not null) results.Add(record);
        }
        return results;
    }
}
