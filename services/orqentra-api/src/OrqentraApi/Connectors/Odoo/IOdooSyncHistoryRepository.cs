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
    /// ATOMICALLY ACQUIRES DISPATCH OWNERSHIP OF ONE SOURCE VERSION (O1a).
    ///
    /// One <c>INSERT … ON CONFLICT … DO UPDATE … WHERE reclaimable</c> statement, whose outcome is decided
    /// inside the database:
    ///   absent                          → claimed, with <paramref name="candidateClaimToken"/>
    ///   failed                          → reclaimed, with the fresh token
    ///   claimed, lease expired          → reclaimed, with the fresh token (legacy NULL-token rows too)
    ///   claimed, still inside its lease → <see cref="OdooClaimAcquisitionStatus.InFlight"/>, untouched
    ///   dispatched                      → <see cref="OdooClaimAcquisitionStatus.AlreadyDispatched"/>, untouched
    ///
    /// The lease is compared against PostgreSQL <c>NOW()</c>, never the application clock. The caller must
    /// mint a fresh random token for EVERY attempt; the returned token is the one actually committed and
    /// is the only value later marks may present.
    /// </summary>
    Task<OdooClaimAcquisition> AcquireSyncedRecordClaimAsync(
        string organizationId, Guid connectorId, string recordModel,
        string recordId, string idempotencyKey,
        Guid candidateClaimToken, TimeSpan lease,
        CancellationToken ct = default);

    /// <summary>
    /// FENCED: marks the record dispatched only if it is still <c>claimed</c> by
    /// <paramref name="claimToken"/>, and clears the token. Returns false when this caller no longer owns
    /// the claim — reclaimed after its lease, reset, or already finished — in which case nothing changed.
    /// </summary>
    Task<bool> MarkDispatchedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default);

    /// <summary>
    /// FENCED: marks the record failed (retryable, reclaimable by the next run) only if it is still
    /// <c>claimed</c> by <paramref name="claimToken"/>, and clears the token. Also the release path for a
    /// claim whose dispatch definitely never started. Returns false when this caller no longer owns it.
    /// </summary>
    Task<bool> MarkDispatchFailedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default);

    /// <summary>
    /// The current state of one claim row, for a worker whose fenced mark lost and must classify why.
    /// Only <see cref="OdooClaimState.Dispatched"/> is terminal.
    /// </summary>
    Task<OdooClaimState> GetSyncedRecordClaimStateAsync(
        string organizationId, Guid connectorId, string idempotencyKey,
        CancellationToken ct = default);

    // GetRecentRunsAsync WAS HERE AND IS RETIRED (C+1). A bare LIMIT with no cursor, its only
    // production caller was the source-wide sync-history read, now a 410 tombstone. Every history
    // read goes through GetHistoryPageAsync below.

    /// <summary>
    /// Returns up to <paramref name="fetchLimit"/> sync runs for this org's connector, ordered
    /// (started_at DESC, sync_run_id DESC) — the keyset ordering the generic connector-ID history
    /// route (GET /v1/connectors/{connectorId}/sync-history) uses. When a cursor position is
    /// supplied, only rows strictly after it in that ordering are returned. Callers fetch
    /// fetchLimit = requestedLimit + 1 so has_more can be computed from the data itself, without a
    /// COUNT query.
    /// </summary>
    Task<IReadOnlyList<OdooSyncRun>> GetHistoryPageAsync(
        string organizationId, Guid connectorId, int fetchLimit,
        DateTimeOffset? cursorStartedAt, Guid? cursorSyncRunId,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the timestamp of the last successful sync for a specific model and connector, or null.
    /// INFORMATIONAL ONLY since Item 11, O1b: Sync never reads it as a cursor. The source cursor is the raw
    /// Odoo write_date in <see cref="OdooModelSyncState.LastSeenWriteDate"/>.
    /// </summary>
    Task<DateTimeOffset?> GetLastSuccessfulModelSyncAtAsync(
        string organizationId, Guid connectorId, string modelName,
        CancellationToken ct = default);

    /// <summary>
    /// Persists per-model sync results to odoo_sync_run_models and records odoo_model_sync_state for
    /// models that completed. Called once after all models have been synced in a run.
    ///
    /// VERSION-FENCED SINCE O1a. The per-model history row is always written. The completion state write never
    /// overwrites a row somebody else changed, never moves the cursor, and a lost write is logged and skipped —
    /// never retried.
    ///
    /// OWNED GENERATION ONLY (Item 11, O1b). Every run carries the required
    /// <see cref="OdooSyncRunModel.StateOwnership"/>, and the state write uses exactly that generation — the
    /// version-1 insert for an observed absence, or a compare-and-set on the owned version. A run that does not own
    /// a generation (<see cref="OdooModelStateOwnership.Lost"/>, or no ownership at all) writes NO state. The row is
    /// never read here: state ownership is never reacquired.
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

    // ── Model state ownership (O1a) ──────────────────────────────────────────

    /// <summary>The model's state row including its ownership version, or null when no row exists.</summary>
    Task<OdooModelSyncState?> GetModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName,
        CancellationToken ct = default);

    /// <summary>
    /// FIRST WRITER. Inserts the row at version 1 with <c>ON CONFLICT DO NOTHING</c>. Returns 1, or null
    /// when a row already exists — created by a concurrent writer or by a reset tombstone. A caller that
    /// expected absence and gets null has lost: it must stop, and must NOT fall back to an update.
    /// </summary>
    Task<long?> TryInsertModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName, OdooModelStateWrite write,
        CancellationToken ct = default);

    /// <summary>
    /// COMPARE-AND-SET. Writes <paramref name="write"/> and increments the version only if the row is
    /// still at <paramref name="expectedVersion"/>. Returns the new version, or null on contention.
    /// </summary>
    Task<long?> TryAdvanceModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName, long expectedVersion,
        OdooModelStateWrite write, CancellationToken ct = default);

    /// <summary>
    /// Resets sync state for the specified models of this connector, in ONE transaction: deletes their
    /// idempotency records in odoo_synced_records and writes a RESET TOMBSTONE to odoo_model_sync_state
    /// (cursor fields NULL, status <see cref="OdooModelStateStatus.Reset"/>, version 1 if inserted or
    /// incremented if present). Model-state rows are never deleted, so the reset invalidates every version
    /// an in-flight worker read and fences out a worker that had seen no row. If the transaction fails,
    /// neither effect is committed. Returns the number of idempotency records deleted.
    /// Used only by the reset_sync_state backfill mode; the caller must audit-log it first.
    /// </summary>
    Task<int> ClearSyncStateForModelsAsync(
        string organizationId, Guid connectorId,
        IReadOnlyList<string> modelNames,
        CancellationToken ct = default);
}
