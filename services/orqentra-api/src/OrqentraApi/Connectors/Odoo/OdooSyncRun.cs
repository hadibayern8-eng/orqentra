using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Represents one completed or in-progress Odoo sync run persisted to odoo_sync_runs.
/// </summary>
public sealed record OdooSyncRun(
    [property: JsonPropertyName("sync_run_id")]        Guid            SyncRunId,
    [property: JsonPropertyName("connector_id")]       Guid            ConnectorId,
    [property: JsonPropertyName("organization_id")]    string          OrganizationId,
    [property: JsonPropertyName("mode")]               string          Mode,
    [property: JsonPropertyName("trigger")]            string          Trigger,
    [property: JsonPropertyName("started_at")]         DateTimeOffset  StartedAt,
    [property: JsonPropertyName("finished_at")]        DateTimeOffset? FinishedAt,
    [property: JsonPropertyName("status")]             string          Status,
    [property: JsonPropertyName("records_fetched")]    int             RecordsFetched,
    [property: JsonPropertyName("events_dispatched")]  int             EventsDispatched,
    [property: JsonPropertyName("duplicates_skipped")] int             DuplicatesSkipped,
    [property: JsonPropertyName("failed_records")]     int             FailedRecords,
    [property: JsonPropertyName("error_message")]      string?         ErrorMessage
);
