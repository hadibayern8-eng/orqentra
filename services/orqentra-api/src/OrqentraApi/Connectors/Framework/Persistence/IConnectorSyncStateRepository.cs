namespace OrqentraApi.Connectors.Framework.Persistence;

/// <summary>
/// Durable execution state for ANY connector: sync runs, incremental checkpoints, and the per-record
/// dispatch claim ledger.
///
/// EVERY OPERATION NAMES BOTH THE TENANT AND THE INSTANCE. Row-level security separates tenants, but
/// it cannot separate two connectors inside one tenant — that is what the explicit
/// <c>connectorId</c> on every member is for, and every statement behind this interface carries it as
/// a predicate in addition to whatever RLS does.
///
/// NO SOLE-INSTANCE INFERENCE. Nothing here accepts a source system and guesses which connector was
/// meant. No Npgsql type, no SQL string, no <c>ConnectorRecord</c>, no Odoo type and no Business
/// Central type appears in any signature.
///
/// THERE IS NO UNCONDITIONAL WRITER. Every state transition is a compare-and-set: complete-run
/// requires the run to still be running, advance-checkpoint requires the exact version, and both marks
/// require the current ownership token. A method that just overwrote state would make every
/// concurrency guarantee here unprovable.
///
/// SINGLE-STATEMENT ATOMICITY. Each operation is one SQL statement, so none needs an explicit
/// transaction and none holds a lock across a round trip. That is deliberate and load-bearing for S5:
/// the claim commits, the ingest HTTP call happens with no transaction open, and only then is the
/// result marked. No external call may ever occur inside a transaction opened here.
/// </summary>
public interface IConnectorSyncStateRepository
{
    /// <summary>
    /// Records a new run in the <c>running</c> state and returns its id. The database stamps
    /// <c>started_at</c>.
    /// </summary>
    /// <param name="configurationRevision">
    /// Descriptive provenance only. 0 is legitimate — it means generic configuration persistence is
    /// not yet authoritative for this connector, not that the connector is unconfigured. Nothing may
    /// read it back to re-authorize work.
    /// </param>
    Task<Guid> BeginRunAsync(
        string organizationId,
        Guid connectorId,
        ConnectorSyncTrigger trigger,
        long configurationRevision,
        CancellationToken ct = default);

    /// <summary>
    /// Transitions a run from <c>running</c> to a terminal status, stamping <c>finished_at</c> from the
    /// database clock.
    ///
    /// Returns false when the run was not found, belongs to another tenant or connector, or has already
    /// reached a terminal status. A terminal run is never reopened: there is no method that could.
    /// </summary>
    Task<bool> CompleteRunAsync(
        string organizationId,
        Guid connectorId,
        Guid syncRunId,
        ConnectorRunStatus status,
        ConnectorRunCounters counters,
        string? errorMessage,
        CancellationToken ct = default);

    /// <summary>
    /// Reads one stream's checkpoint, or null when the stream has never been advanced. Null IS the
    /// uninitialized state — no placeholder row is ever persisted.
    /// </summary>
    Task<ConnectorSyncCheckpoint?> GetCheckpointAsync(
        string organizationId,
        Guid connectorId,
        string streamKey,
        CancellationToken ct = default);

    /// <summary>
    /// Advances a checkpoint by compare-and-set, in one atomic statement that both creates and updates.
    ///
    /// <paramref name="expectedVersion"/> is 0 to mean "expect no row" (the first advance inserts at
    /// version 1) or the exact version previously read. Because stored rows always have version &gt;= 1,
    /// 0 can never match an existing row, so the two cases cannot be confused.
    ///
    /// The database additionally refuses to move <c>watermark_at</c> BACKWARDS — timestamps are
    /// generically comparable, so that guard is safe to express in shared SQL. Ordering at EQUAL
    /// timestamps is not: comparing tie-breaker keys is source-specific, so the caller must decide
    /// whether an equal-timestamp advance is legitimate before calling.
    ///
    /// Returns false when the version did not match, the watermark would move backwards, or another
    /// caller created the row first.
    /// </summary>
    Task<bool> TryAdvanceCheckpointAsync(
        string organizationId,
        Guid connectorId,
        string streamKey,
        long expectedVersion,
        DateTimeOffset watermarkAt,
        string? tieBreakerKey,
        Guid syncRunId,
        CancellationToken ct = default);

    /// <summary>
    /// Attempts to take ownership of one record's dispatch, in one atomic statement, and reports which
    /// of the four possible situations was found.
    ///
    /// Acquires when the key is absent, when the previous attempt failed TRANSIENTLY, or when a
    /// previous claim's lease has expired. Never acquires a dispatched row or a permanently failed one:
    /// both are terminal for that exact key forever.
    /// </summary>
    /// <param name="candidateClaimToken">
    /// A freshly generated ownership token. On success the committed token comes back on the result and
    /// is the one later marks must present.
    /// </param>
    /// <param name="staleAfter">
    /// How long a <c>claimed</c> row may sit before another worker may take it over, measured against
    /// the DATABASE clock. Supplied by the caller on every call: no lease is persisted, none is read
    /// from configuration, and this repository has no default — the correct value derives from the
    /// maximum legitimate per-record ownership duration, which only the sync layer knows.
    /// </param>
    Task<ConnectorClaimAcquisitionResult> AcquireClaimAsync(
        string organizationId,
        Guid connectorId,
        Guid syncRunId,
        string idempotencyKey,
        Guid candidateClaimToken,
        TimeSpan staleAfter,
        CancellationToken ct = default);

    /// <summary>
    /// Records that the event reached the ingest boundary. Requires the caller to still hold the
    /// current ownership token and the claim to still be <c>claimed</c>.
    ///
    /// False means ownership was lost — the lease expired and another worker took over. The caller must
    /// report that, NOT retry the write as a different owner.
    /// </summary>
    Task<bool> MarkDispatchedAsync(
        string organizationId,
        Guid connectorId,
        string idempotencyKey,
        Guid claimToken,
        CancellationToken ct = default);

    /// <summary>
    /// Records a dispatch failure under the same ownership predicate as
    /// <see cref="MarkDispatchedAsync"/>. <see cref="ConnectorClaimFailureClass.Permanent"/> makes the
    /// key terminal forever.
    /// </summary>
    Task<bool> MarkFailedAsync(
        string organizationId,
        Guid connectorId,
        string idempotencyKey,
        Guid claimToken,
        ConnectorClaimFailureClass failureClass,
        CancellationToken ct = default);

    /// <summary>
    /// One page of run history, newest first, by keyset rather than OFFSET.
    ///
    /// The continuation is the raw ordering pair of the last item returned; pass both to resume, or
    /// neither to start from the newest run. Encoding that into an opaque wire cursor belongs to the
    /// read layer.
    /// </summary>
    Task<ConnectorPersistedSyncRunPage> GetHistoryPageAsync(
        string organizationId,
        Guid connectorId,
        int limit,
        DateTimeOffset? afterStartedAt = null,
        Guid? afterSyncRunId = null,
        CancellationToken ct = default);
}

/// <summary>
/// Persisted discovery snapshots for any connector. APPEND-ONLY: there is no update and no delete
/// here, and the runtime role holds neither privilege. Correcting a snapshot means appending a newer
/// one.
/// </summary>
public interface IConnectorDiscoverySnapshotRepository
{
    /// <summary>
    /// Appends one successful discovery result and returns its id.
    ///
    /// Only successes are ever persisted — a failed discovery is returned to the caller of the live
    /// operation and stored nowhere — which is why there is no status parameter and no failure variant
    /// of this method.
    /// </summary>
    Task<Guid> AppendSuccessAsync(
        string organizationId,
        Guid connectorId,
        IReadOnlyList<ConnectorDiscoveredEntity> entities,
        string? sourceVersion,
        long configurationRevision,
        CancellationToken ct = default);

    /// <summary>
    /// The most recent snapshot for one connector instance, or null when none was ever persisted.
    /// Absence is null, never a synthetic "never run" record.
    /// </summary>
    Task<ConnectorPersistedDiscoverySnapshot?> GetLatestAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);
}
