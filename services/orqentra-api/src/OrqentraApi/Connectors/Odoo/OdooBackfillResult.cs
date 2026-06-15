using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>Top-level result returned by POST /v1/connectors/odoo/backfill.</summary>
public sealed record OdooBackfillResult
{
    [JsonPropertyName("mode")]
    public required string Mode { get; init; }

    [JsonPropertyName("dry_run")]
    public bool DryRun { get; init; }

    [JsonPropertyName("models")]
    public required IReadOnlyList<OdooBackfillModelResult> Models { get; init; }

    [JsonPropertyName("total_records_scanned")]
    public int TotalRecordsScanned { get; init; }

    [JsonPropertyName("total_events_missing")]
    public int TotalEventsMissing { get; init; }

    [JsonPropertyName("total_events_republished")]
    public int TotalEventsRepublished { get; init; }

    [JsonPropertyName("total_events_already_present")]
    public int TotalEventsAlreadyPresent { get; init; }

    [JsonPropertyName("total_failed_records")]
    public int TotalFailedRecords { get; init; }

    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("started_at")]
    public DateTimeOffset StartedAt { get; init; }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset CompletedAt { get; init; }

    /// <summary>
    /// Non-fatal informational warnings (e.g. "fallback to sale.order — run discovery first",
    /// "date range exceeds 90 days — only the most recent 500 records per model were fetched").
    /// Empty list when no warnings.
    /// </summary>
    [JsonPropertyName("warnings")]
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Per-model breakdown within a backfill result.</summary>
public sealed record OdooBackfillModelResult
{
    [JsonPropertyName("model")]
    public required string Model { get; init; }

    [JsonPropertyName("records_scanned")]
    public int RecordsScanned { get; init; }

    [JsonPropertyName("events_missing")]
    public int EventsMissing { get; init; }

    [JsonPropertyName("events_republished")]
    public int EventsRepublished { get; init; }

    [JsonPropertyName("events_already_present")]
    public int EventsAlreadyPresent { get; init; }

    [JsonPropertyName("failed_records")]
    public int FailedRecords { get; init; }

    [JsonPropertyName("status")]
    public required string Status { get; init; }

    [JsonPropertyName("error")]
    public string? Error { get; init; }

    /// <summary>
    /// Odoo record IDs that failed to dispatch (capped at 10).
    /// Null when no records failed.
    /// </summary>
    [JsonPropertyName("failed_record_ids")]
    public IReadOnlyList<string>? FailedRecordIds { get; init; }

    /// <summary>
    /// The auto-detected start of the recovery window (max event_time from ClickHouse for this model).
    /// Null when no prior events exist (full history fetch) or when date was explicitly overridden.
    /// </summary>
    [JsonPropertyName("detected_from")]
    public DateTimeOffset? DetectedFrom { get; init; }
}
