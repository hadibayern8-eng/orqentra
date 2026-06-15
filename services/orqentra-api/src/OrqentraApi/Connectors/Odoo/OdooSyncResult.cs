using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Connectors.Odoo;

public sealed record OdooSyncResult(
    [property: JsonPropertyName("sync_run_id")]        Guid                   SyncRunId,
    [property: JsonPropertyName("events_dispatched")]  int                    EventsDispatched,
    [property: JsonPropertyName("sync_mode")]          string                 SyncMode,
    [property: JsonPropertyName("status")]             string                 Status,
    [property: JsonPropertyName("completed_at")]       DateTimeOffset         CompletedAt,
    [property: JsonPropertyName("records_fetched")]    int                    RecordsFetched = 0,
    [property: JsonPropertyName("duplicates_skipped")] int                    DuplicatesSkipped = 0,
    [property: JsonPropertyName("failed_records")]     int                    FailedRecords = 0,
    [property: JsonPropertyName("error")]              string?                Error = null,
    [property: JsonPropertyName("skipped_fields")]     IReadOnlyList<string>? SkippedFields = null,
    [property: JsonPropertyName("models")]             IReadOnlyList<OdooModelSyncResult>?  Models = null,
    [property: JsonPropertyName("skipped_models")]     IReadOnlyList<OdooSkippedModelResult>? SkippedModels = null,
    [property: JsonPropertyName("warnings")]           IReadOnlyList<string>? Warnings = null
);
