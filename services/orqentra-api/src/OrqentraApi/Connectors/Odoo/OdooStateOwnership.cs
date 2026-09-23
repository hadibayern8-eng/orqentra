using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// THE OWNERSHIP RULES FOR ODOO'S DURABLE SYNC STATE (Item 11, O1a).
///
/// Two independent fences live here, and they answer two different questions:
///
///   * WHO MAY FINISH A RECORD'S DISPATCH — the per-record claim in <c>odoo_synced_records</c>. The
///     owner is whoever holds the row's current <c>claim_token</c>, a random UUID minted afresh on every
///     acquisition. <c>claimed_at</c> is only the lease clock; it is never an ownership token.
///
///   * WHO MAY MOVE A MODEL'S STATE — <c>odoo_model_sync_state.version</c>, a BIGINT incremented by
///     every mutation of the row. A writer must name the version it read, and loses if anything wrote in
///     between. Timestamps are never used as a generation, because nothing guarantees they are unique.
///
/// Why explicit tokens rather than timestamps: <c>NOW()</c> is a transaction start time, not a unique
/// value, and a database clock step can repeat one. A stale worker holding a repeated timestamp could
/// then commit against somebody else's live claim or state. A random token and a monotonic version
/// have no such failure mode.
/// </summary>
public static class OdooClaimLease
{
    /// <summary>
    /// How long a claim is protected before another worker may reclaim it.
    ///
    /// SIZED AGAINST PER-RECORD OWNERSHIP, NOT A PAGE. One record is owned from its acquisition to its
    /// mark: the acquire statement, one ingest POST and the mark. With today's defaults that is bounded
    /// by <see cref="MaxExpectedRecordOwnership"/>, and this lease leaves several times that as margin.
    /// A worker that pauses beyond the lease anyway (GC, suspension, a clock step) loses nothing: its
    /// token no longer matches, so its late mark affects zero rows.
    /// </summary>
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The ingest dispatch bound. THIS IS THE PRODUCTION DEADLINE ITSELF, not a guess about a client timeout —
    /// and SINCE O3c THE DEADLINE THAT GOVERNS A CLAIM-OWNING ODOO DISPATCH IS THE GENERIC ONE.
    ///
    /// WHY THE REFERENCE MOVED. O2b made this point at <c>OdooHttpDeadlines.Default.Ingest</c>, which was then
    /// the bound on every Odoo ingest POST. O3b moved Backfill onto <see cref="IConnectorRawEventDispatcher"/>
    /// and O3c moved Sync, so the only dispatch that can still hold a claim open is bounded by
    /// <see cref="ConnectorRawEventDispatcher.DispatchDeadline"/>. Continuing to reference the Odoo deadline
    /// would have made this arithmetic track a value that no longer governs ANY claim: the two are both 15
    /// seconds today, so nothing would have failed — which is precisely why the reference, and not merely the
    /// number, has to be correct.
    ///
    /// Referencing the live owner directly is what keeps this arithmetic true — a changed deadline cannot drift
    /// away from the lease that depends on it. O4 then retired the dead legacy Odoo ingest client altogether, so
    /// <c>OdooHttpDeadlines</c> now carries SOURCE-SIDE bounds only and has no ingest member at all: this
    /// dispatcher deadline is the one and only bound a claim's lifetime depends on.
    /// </summary>
    public static TimeSpan AssumedIngestTimeout => ConnectorRawEventDispatcher.DispatchDeadline;

    /// <summary>Npgsql's default connection-open bound, which a mark may wait on under pool pressure.</summary>
    public static readonly TimeSpan AssumedDatabaseConnectTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Npgsql's default per-command bound.</summary>
    public static readonly TimeSpan AssumedDatabaseCommandTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest a healthy worker legitimately owns one record: the acquire command, the ingest POST,
    /// then a mark that may wait for a connection and run the context SET plus the UPDATE.
    /// </summary>
    public static TimeSpan MaxExpectedRecordOwnership =>
        AssumedDatabaseCommandTimeout
        + AssumedIngestTimeout
        + AssumedDatabaseConnectTimeout
        + AssumedDatabaseCommandTimeout
        + AssumedDatabaseCommandTimeout;
}

/// <summary>
/// The three answers a claim attempt can give. A bool cannot express them: one is terminal, one is not,
/// and a caller that confuses them would treat a record still being dispatched elsewhere as finished.
/// </summary>
public enum OdooClaimAcquisitionStatus
{
    /// <summary>This caller owns the record's dispatch and holds the current claim token.</summary>
    Acquired,

    /// <summary>TERMINAL. The record already reached the ingest boundary; this is a duplicate.</summary>
    AlreadyDispatched,

    /// <summary>
    /// NOT TERMINAL. Another worker holds a live claim — including a legacy claim with no token that is
    /// still inside its lease. Never treat this as finished.
    /// </summary>
    InFlight,
}

/// <summary>
/// The outcome of one claim attempt. <see cref="ClaimToken"/> is non-null if and only if the status is
/// <see cref="OdooClaimAcquisitionStatus.Acquired"/>, so a caller cannot present a token for a claim it
/// does not hold. The token is the one the DATABASE committed, read back from the statement.
/// </summary>
public readonly record struct OdooClaimAcquisition
{
    private OdooClaimAcquisition(OdooClaimAcquisitionStatus status, Guid? claimToken)
    {
        Status = status;
        ClaimToken = claimToken;
    }

    public OdooClaimAcquisitionStatus Status { get; }

    public Guid? ClaimToken { get; }

    public bool IsAcquired => Status == OdooClaimAcquisitionStatus.Acquired;

    public static OdooClaimAcquisition Acquired(Guid claimToken)
    {
        if (claimToken == Guid.Empty)
            throw new ArgumentException("An acquired claim must carry a real token.", nameof(claimToken));

        return new(OdooClaimAcquisitionStatus.Acquired, claimToken);
    }

    public static OdooClaimAcquisition AlreadyDispatched() => new(OdooClaimAcquisitionStatus.AlreadyDispatched, null);

    public static OdooClaimAcquisition InFlight() => new(OdooClaimAcquisitionStatus.InFlight, null);
}

/// <summary>
/// What a claim row looks like right now, for a worker whose fenced mark affected zero rows and must
/// learn why. Only <see cref="Dispatched"/> is terminal; every other answer means "not yours, not done".
/// </summary>
public enum OdooClaimState
{
    Absent,
    Claimed,
    Dispatched,
    Failed,
}

/// <summary>
/// The fields one model-state mutation writes. The version is never part of it: the repository alone
/// assigns version 1 on first insert and increments it on every conditional update.
/// </summary>
public sealed record OdooModelStateWrite(
    DateTimeOffset? LastSuccessfulSyncAt,
    string?         LastSeenWriteDate,
    Guid?           LastRunId,
    string          Status);

/// <summary>
/// THE MODEL-STATE GENERATION A WORKER STILL OWNS WHEN ITS RUN COMPLETES (Item 11, O1b).
///
/// A worker may mutate odoo_model_sync_state only with the exact generation it owns: the absence it observed
/// (a first-writer insert), the version it read, or the version its latest successful compare-and-set returned.
/// Once a compare-and-set is lost — or a write's outcome is unknown — ownership is gone for the rest of the run.
/// A worker that lost ownership still records its per-model run history, but it never re-reads the row to
/// reacquire a newer generation for an informational completion write: that would move the version a winning
/// worker is holding and make the winner lose its next legitimate compare-and-set. Nothing represents "not
/// tracked": the completion write treats anything but an owned generation as lost.
/// </summary>
public sealed record OdooModelStateOwnership
{
    private OdooModelStateOwnership(bool owned, long? version, string? lastSeenWriteDate)
    {
        Owned = owned;
        Version = version;
        LastSeenWriteDate = lastSeenWriteDate;
    }

    /// <summary>False once the worker lost (or cannot confirm) its generation. Nothing may be written.</summary>
    public bool Owned { get; }

    /// <summary>The owned version; null when the worker observed no row and may only first-insert.</summary>
    public long? Version { get; }

    /// <summary>The row's cursor at the owned generation, carried unchanged by a completion write.</summary>
    public string? LastSeenWriteDate { get; }

    public static OdooModelStateOwnership Lost { get; } = new(false, null, null);

    /// <summary>The worker observed no row: its only permitted state write is the version-1 insert.</summary>
    public static OdooModelStateOwnership Absent { get; } = new(true, null, null);

    public static OdooModelStateOwnership AtVersion(long version, string? lastSeenWriteDate) =>
        new(true, version, lastSeenWriteDate);
}

/// <summary>Persisted model-state status values that are not run outcomes.</summary>
public static class OdooModelStateStatus
{
    /// <summary>
    /// A reset tombstone. It replaces the old DELETE so a reset changes the row's version instead of
    /// removing the row: a worker that read the pre-reset state must lose its compare-and-set, and a
    /// worker that saw no row must lose its first insert, rather than recreate pre-reset progress.
    /// </summary>
    public const string Reset = "reset";
}
