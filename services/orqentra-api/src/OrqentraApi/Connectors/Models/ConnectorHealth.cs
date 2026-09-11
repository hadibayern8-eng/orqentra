using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Models;

public sealed record ConnectorLastError(
    [property: JsonPropertyName("message")]     string Message,
    [property: JsonPropertyName("occurred_at")] DateTimeOffset OccurredAt
);

public sealed class ConnectorHealth
{
    // OWNERSHIP IS FIELD-LEVEL, AND orqentra-ingest OWNS NONE OF IT. An earlier rule assigned these
    // columns to orqentra-ingest; that service has no PostgreSQL data layer at all, and structurally
    // cannot observe what these fields describe — it never sees an authentication refusal, and a clean
    // zero-event sync is indistinguishable from a total auth failure from where it stands.
    //
    // orqentra-api connector EXECUTION owns health_status (healthy/degraded/failed), last_error,
    // last_error_occurred_at, consecutive_failures and last_successful_sync_at, through
    // IConnectorHealthWriter and nothing else. The CONTROL PLANE owns health_status = "disabled".
    // Defaulted here for newly registered connectors.
    [JsonPropertyName("health_status")]
    public string HealthStatus { get; set; } = "healthy";

    [JsonPropertyName("last_successful_sync_at")]
    public DateTimeOffset? LastSuccessfulSyncAt { get; set; }

    [JsonPropertyName("last_error")]
    public ConnectorLastError? LastError { get; set; }

    /// <summary>
    /// Count of events actually stored in ClickHouse today for this connector.
    ///
    /// CLICKHOUSE IS AUTHORITATIVE, AT READ TIME. Computed on-the-fly on every List request, because
    /// the only truthful answer to "how many events were stored" is the count of stored events. The
    /// connectors.events_ingested_today column added by V017 is VESTIGIAL: nothing increments it and
    /// nothing reads it, and a persisted counter would only be able to disagree with the store.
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

    /// <summary>
    /// Consecutive SOURCE-REACHABILITY failures. Degraded at
    /// <see cref="ConnectorHealthThresholds.DegradedAt"/>, failed at
    /// <see cref="ConnectorHealthThresholds.FailedAt"/>; a successful reachability observation resets
    /// it to zero.
    ///
    /// It counts reachability only. A deterministic configuration fault — a valid credential_ref whose
    /// expected secret is absent — sets the status to failed immediately and leaves this alone, because
    /// a missing credential is not a connectivity streak and three more attempts could not learn
    /// anything about it.
    /// </summary>
    [JsonPropertyName("consecutive_failures")]
    public int ConsecutiveFailures { get; set; }
}
