using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Models;

public sealed record ConnectorLastError(
    [property: JsonPropertyName("message")]     string Message,
    [property: JsonPropertyName("occurred_at")] DateTimeOffset OccurredAt
);

public sealed class ConnectorHealth
{
    // Maintained by orqentra-ingest at runtime; defaulted here for newly registered connectors.
    [JsonPropertyName("health_status")]
    public string HealthStatus { get; set; } = "healthy";

    [JsonPropertyName("last_successful_sync_at")]
    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }

    [JsonPropertyName("last_error")]
    public ConnectorLastError? LastError { get; set; }

    /// <summary>
    /// Count of events actually stored in ClickHouse today for this connector.
    /// Computed on-the-fly from ClickHouse on every List request — not persisted.
    /// </summary>
    [JsonPropertyName("events_ingested_today")]
    public int EventsIngestedToday { get; set; }

    /// <summary>Total records fetched from the source system today (all sync runs).</summary>
    [JsonPropertyName("records_fetched_today")]
    public int RecordsFetchedToday { get; set; }

    /// <summary>Total duplicate records skipped today (idempotency hits).</summary>
    [JsonPropertyName("duplicates_skipped_today")]
    public int DuplicatesSkippedToday { get; set; }

    /// <summary>
    /// IANA timezone used when computing the "today" window for events_ingested_today.
    /// "UTC" means the query used toDate(ingestion_time) = today() in ClickHouse server time (UTC).
    /// </summary>
    [JsonPropertyName("timezone_used_for_today")]
    public string TimezoneUsedForToday { get; set; } = "UTC";

    /// <summary>Timestamp of the most recently ingested event for this connector. Null if no events exist.</summary>
    [JsonPropertyName("last_event_ingested_at")]
    public DateTimeOffset? LastEventIngestedAt { get; set; }

    [JsonPropertyName("consecutive_failures")]
    public int ConsecutiveFailures { get; set; }
}
