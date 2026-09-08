using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Persists Odoo sync run metadata and per-record idempotency state.
/// All methods enforce tenant isolation via the PostgreSQL app.current_organization_id session variable.
/// </summary>
public interface IOdooSyncHistoryRepository
{
    /// <summary>Inserts a new sync run in 'running' status and returns its ID.</summary>
    Task<Guid> StartRunAsync(
        Guid connectorId, string organizationId, string mode, string trigger = "manual",
        CancellationToken ct = default);

    /// <summary>Updates the sync run with final counts and status.</summary>
    Task FinishRunAsync(
        Guid syncRunId, string organizationId, string status,
        int recordsFetched, int eventsDispatched, int duplicatesSkipped,
        int failedRecords, string? errorMessage,
        CancellationToken ct = default);

    /// <summary>
    /// Atomically claims an idempotency key for dispatch.
    /// Uses INSERT … ON CONFLICT (idempotency_key) DO NOTHING RETURNING, so only one
    /// concurrent caller can succeed for the same key — preventing duplicate events.
    ///
    /// Returns true  → this caller owns the record and MUST dispatch the event.
    /// Returns false → another run already dispatched this key — skip without dispatch.
    ///
    /// Special case: if the key exists with status 'failed' (previous dispatch failed),
    /// the row is re-claimed (status reset to 'claimed') and true is returned so the
    /// caller can retry the dispatch.
    /// </summary>
    Task<bool> TryClaimSyncedRecordAsync(
        string organizationId, Guid connectorId, string recordModel,
        string recordId, string idempotencyKey,
        CancellationToken ct = default);

    /// <summary>
    /// Marks a claimed record as successfully dispatched (status → 'dispatched').
    /// Must be called after the ingest endpoint returns 2xx.
    /// </summary>
    Task MarkDispatchedAsync(
        string organizationId, string idempotencyKey,
        CancellationToken ct = default);

    /// <summary>
    /// Marks a claimed record as failed (status → 'failed').
    /// The next sync run will re-claim and retry this record.
    /// </summary>
    Task MarkDispatchFailedAsync(
        string organizationId, string idempotencyKey,
        CancellationToken ct = default);

    /// <summary>Returns the most-recent sync runs for an org's connector, newest first.</summary>
    Task<IReadOnlyList<OdooSyncRun>> GetRecentRunsAsync(
        string organizationId, Guid connectorId, int limit,
        CancellationToken ct = default);

    /// <summary>
    /// Returns up to <paramref name="fetchLimit"/> sync runs for this org's connector, ordered
    /// (started_at DESC, sync_run_id DESC) — the keyset ordering the generic connector-ID history
    /// route (GET /v1/connectors/{connectorId}/sync-history) uses. When a cursor position is
    /// supplied, only rows strictly after it in that ordering are returned. Callers fetch
    /// fetchLimit = requestedLimit + 1 so has_more can be computed from the data itself, without a
    /// COUNT query. Unlike <see cref="GetRecentRunsAsync"/> above (a bare LIMIT, no cursor), this
    /// backs cursor pagination and is unrelated to that method's fixed cap.
    /// </summary>
    Task<IReadOnlyList<OdooSyncRun>> GetHistoryPageAsync(
        string organizationId, Guid connectorId, int fetchLimit,
        DateTimeOffset? cursorStartedAt, Guid? cursorSyncRunId,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the timestamp of the last successful sync for a specific model and connector.
    /// Used for incremental sync — only fetch records with write_date >= this value.
    /// Returns null when no successful sync exists (triggers a full snapshot).
    /// </summary>
    Task<DateTimeOffset?> GetLastSuccessfulModelSyncAtAsync(
        string organizationId, Guid connectorId, string modelName,
        CancellationToken ct = default);

    /// <summary>
    /// Persists per-model sync results to odoo_sync_run_models and upserts odoo_model_sync_state.
    /// Called once after all models have been synced in a run.
    /// </summary>
    Task SaveModelRunsAsync(
        IReadOnlyList<OdooSyncRunModel> modelRuns,
        CancellationToken ct = default);

    /// <summary>
    /// Returns today's records_fetched and duplicates_skipped totals for each connector in the org.
    /// "Today" is UTC calendar day. Connectors with no runs today are absent from the dictionary.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, (int RecordsFetchedToday, int DuplicatesSkippedToday)>> GetTodaySyncTotalsGroupedAsync(
        string organizationId, CancellationToken ct = default);

    /// <summary>
    /// Deletes all idempotency records in odoo_synced_records for the specified models
    /// and resets odoo_model_sync_state for those models, scoped to this connector.
    /// Used only by the reset_sync_state backfill mode — allows a full re-sync on the next run.
    /// Caller must audit-log this action before calling.
    /// </summary>
    Task<int> ClearSyncStateForModelsAsync(
        string organizationId, Guid connectorId,
        IReadOnlyList<string> modelNames,
        CancellationToken ct = default);
}
