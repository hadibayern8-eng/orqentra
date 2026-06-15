using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Request body for POST /v1/connectors/odoo/backfill.
/// Controls mode, scope, and safety of the rebuild operation.
/// </summary>
public sealed record OdooBackfillRequest
{
    /// <summary>
    /// rebuild_missing_events — check ClickHouse first, only republish records missing there (safe default).
    /// force_republish        — republish records even if they are already in ClickHouse.
    /// reset_sync_state       — clear odoo_synced_records deduplication state so the next sync treats
    ///                          all records as new. Protected/auditable — does not dispatch events.
    /// </summary>
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "rebuild_missing_events";

    /// <summary>
    /// Specific Odoo model names to target (e.g. ["sale.order", "account.move"]).
    /// Null or empty = use models from the tenant's latest discovery snapshot.
    /// </summary>
    [JsonPropertyName("models")]
    public IReadOnlyList<string>? Models { get; init; }

    /// <summary>Optional ISO-8601 start date for write_date scoping (e.g. "2026-01-01").</summary>
    [JsonPropertyName("from")]
    public string? From { get; init; }

    /// <summary>Optional ISO-8601 end date for write_date scoping (e.g. "2026-06-01").</summary>
    [JsonPropertyName("to")]
    public string? To { get; init; }

    /// <summary>
    /// When true, returns what would be republished without actually dispatching any events.
    /// Safe to run before committing to a real backfill.
    /// </summary>
    [JsonPropertyName("dry_run")]
    public bool DryRun { get; init; }

    /// <summary>
    /// Required when Mode = "force_republish". Must be explicitly set to true to confirm
    /// the caller understands this will re-dispatch all records regardless of ClickHouse state.
    /// Prevents accidental mass-republish via the API.
    /// </summary>
    [JsonPropertyName("confirm_force_republish")]
    public bool ConfirmForceRepublish { get; init; }
}
