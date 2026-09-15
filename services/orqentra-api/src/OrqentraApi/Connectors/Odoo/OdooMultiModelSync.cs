using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>Per-model sync result returned in the sync response.</summary>
public sealed record OdooModelSyncResult(
    [property: JsonPropertyName("model")]              string Model,
    [property: JsonPropertyName("records_fetched")]    int    RecordsFetched,
    [property: JsonPropertyName("events_dispatched")]  int    EventsDispatched,
    [property: JsonPropertyName("duplicates_skipped")] int    DuplicatesSkipped,
    [property: JsonPropertyName("failed_records")]     int    FailedRecords,
    [property: JsonPropertyName("status")]             string Status  // "success" | "partial_success" | "failed"
);

/// <summary>A model skipped during sync — reason explains why no records were fetched.</summary>
public sealed record OdooSkippedModelResult(
    [property: JsonPropertyName("model")]  string Model,
    [property: JsonPropertyName("reason")] string Reason
);

/// <summary>
/// Per-model sync run row for odoo_sync_run_models.
/// Stores per-model counts and status for each sync run.
/// </summary>
public sealed record OdooSyncRunModel(
    Guid            SyncRunId,
    string          OrganizationId,
    Guid            ConnectorId,
    string          ModelName,
    string          Status,
    int             RecordsFetched,
    int             EventsDispatched,
    int             DuplicatesSkipped,
    int             FailedRecords,
    string?         SkippedReason,
    DateTimeOffset  StartedAt,
    DateTimeOffset? FinishedAt,
    string?         Error
);

/// <summary>
/// Per-model incremental sync cursor persisted in odoo_model_sync_state.
/// Tracks the last write_date seen per model so subsequent syncs can be incremental.
/// </summary>
public sealed record OdooModelSyncState(
    string          OrganizationId,
    Guid            ConnectorId,
    string          ModelName,
    DateTimeOffset? LastSuccessfulSyncAt,
    string?         LastSeenWriteDate,
    Guid?           LastRunId,
    string          Status,
    DateTimeOffset  UpdatedAt,
    // The row's ownership generation (V039). A persistence concurrency token, never an API field.
    long            Version
);

/// <summary>Reason codes for skipped models.</summary>
public static class SkipReason
{
    public const string NotInstalled    = "not_installed";
    public const string NoAccess        = "no_access";
    public const string NotRecommended  = "not_recommended";
    public const string NoAdapter       = "no_adapter";
    public const string DiscoveryNeeded = "discovery_required";
}
