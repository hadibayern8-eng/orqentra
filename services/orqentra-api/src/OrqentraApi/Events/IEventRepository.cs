using OrqentraApi.Events.Models;

namespace OrqentraApi.Events;

public interface IEventRepository
{
    Task<IReadOnlyList<EventRecord>> ListRecentAsync(string organizationId, int limit, string? search = null, CancellationToken ct = default);
    Task<EventRecord?> GetByIdAsync(string eventId, string organizationId, CancellationToken ct = default);

    /// <summary>
    /// Returns a count of events stored today (by ingestion_time) for each connector in the org.
    /// Connectors with no events today are absent from the dictionary (treat as 0).
    /// </summary>
    Task<IReadOnlyDictionary<string, int>> CountTodayGroupedByConnectorAsync(
        string organizationId, CancellationToken ct = default);

    /// <summary>
    /// Returns the set of (record_id, event_type) tuples that already exist in ClickHouse
    /// for the given org/connector/model within the optional date range.
    /// Used by backfill to identify which records are missing and need republishing.
    /// Uses JSONExtractString to read payload fields stored as JSON string.
    /// </summary>
    Task<IReadOnlySet<(string RecordId, string EventType)>> GetExistingEventKeysForModelAsync(
        string organizationId, string connectorId, string modelName,
        DateTimeOffset? from = null, DateTimeOffset? to = null,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the timestamp of the most recent event stored in ClickHouse for the given
    /// org/connector/model combination. Returns null when no events exist yet.
    /// Used by backfill auto-detection to determine the recovery window start point.
    /// </summary>
    Task<DateTimeOffset?> GetLastEventTimeForModelAsync(
        string organizationId, string connectorId, string modelName,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the total number of events stored in ClickHouse for the given org/connector.
    /// Used to detect stale dispatch state (records marked dispatched in Postgres but absent from ClickHouse).
    /// </summary>
    Task<long> CountByConnectorAsync(
        string organizationId, string connectorId,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the most recent ingestion_time per connector for the org.
    /// Used to populate health.last_event_ingested_at in the connector list response.
    /// Connectors with no events are absent from the dictionary.
    /// </summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>> GetLastIngestionTimeGroupedByConnectorAsync(
        string organizationId, CancellationToken ct = default);
}
