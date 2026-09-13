namespace OrqentraApi.Connectors.Framework.Persistence;

/// <summary>
/// PERSISTENCE RECORDS ARE NOT WIRE DTOs, AND THIS NAMESPACE EXISTS TO KEEP THEM APART.
///
/// The obvious shortcut — have the repository return <c>ConnectorSyncRun</c> and
/// <c>ConnectorDiscoverySnapshot</c> from <c>Framework.Reads</c> — is wrong, and wrong in a way that
/// would have been discovered only after the schema was frozen. Those read contracts carry fields the
/// generic tables deliberately do not store:
///
///   ConnectorSyncRun.Mode           'mock'/'real' — an Odoo concept; V038 has no mode column
///   ConnectorDiscoverySnapshot.Status / .Error    a persisted snapshot is success-only by
///                                                 construction, so V038 has neither column
///
/// A repository that returned those types would have to INVENT the missing values, which is a read
/// provider's job and not persistence's: the moment a repository synthesizes a constant, the database
/// stops being the source of truth for what it returned. So persistence returns exactly what is
/// stored, and the S4/S5 read providers project the constants on top.
///
/// Nothing in this namespace references Npgsql, SQL, Odoo or Business Central.
/// </summary>
public enum ConnectorRunStatus
{
    /// <summary>In progress. The only non-terminal status, and the only one a run is created with.</summary>
    Running,

    Success,
    PartiallySucceeded,
    Failed,

    /// <summary>Nothing was done because an equivalent run was already in progress.</summary>
    Skipped,
}

/// <summary>
/// The four counters a completed run reports. Grouped rather than passed as four loose integers so a
/// caller cannot transpose two of them at a call site and have it compile.
/// </summary>
public readonly record struct ConnectorRunCounters(
    int RecordsFetched,
    int EventsDispatched,
    int DuplicatesSkipped,
    int FailedRecords)
{
    public static ConnectorRunCounters Empty => new(0, 0, 0, 0);

    /// <summary>
    /// The database enforces non-negativity too; this catches it at the call site, where the failing
    /// value is still in scope and the message can name which counter was wrong.
    /// </summary>
    public void Validate()
    {
        if (RecordsFetched < 0 || EventsDispatched < 0 || DuplicatesSkipped < 0 || FailedRecords < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ConnectorRunCounters),
                "Sync-run counters are counts and can never be negative.");
        }
    }
}

/// <summary>
/// One persisted incremental-sync cursor, exactly as stored.
///
/// <see cref="WatermarkAt"/> is the SOURCE's ordering timestamp of the last record in a fully terminal
/// prefix. <see cref="TieBreakerKey"/> disambiguates records sharing that timestamp and is null for a
/// source with no stable secondary key.
///
/// TIE-BREAKER SEMANTICS ARE NOT INTERPRETED HERE. Comparing two tie-breaker keys is source-specific
/// (one source's is a GUID, another's a sequence number, another's a composite string), so ordering at
/// equal timestamps belongs to the adapter that produced them. This type carries the value; it does not
/// understand it. It is never a URL, a nextLink, a continuation token or any other destination, and no
/// consumer may dereference it as one.
///
/// <see cref="Version"/> is the compare-and-set token. A caller that read version N must pass N back to
/// advance; a caller that read nothing passes 0, which no stored row can ever match.
/// </summary>
public sealed record ConnectorSyncCheckpoint
{
    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }
    public required string StreamKey { get; init; }
    public required DateTimeOffset WatermarkAt { get; init; }
    public string? TieBreakerKey { get; init; }
    public required long Version { get; init; }
    public required Guid LastSyncRunId { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>
/// One persisted sync run, exactly as stored — and therefore with NO <c>Mode</c>. The generic history
/// wire contract still carries that legacy field; projecting a constant onto it is the S5 read
/// provider's business, not this record's.
/// </summary>
public sealed record ConnectorPersistedSyncRun
{
    public required Guid SyncRunId { get; init; }
    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }
    public required ConnectorSyncTrigger Trigger { get; init; }
    public required ConnectorRunStatus Status { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public required ConnectorRunCounters Counters { get; init; }

    /// <summary>Sanitized, connector-authored text only. Never a vendor body, credential or URL.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Descriptive provenance. Never authority, and 0 is a legitimate value.</summary>
    public required long ConfigurationRevision { get; init; }
}

/// <summary>
/// One page of persisted runs, newest first, ordered <c>started_at DESC, sync_run_id DESC</c>.
///
/// The continuation is expressed as the two raw ordering values rather than as
/// <c>ConnectorHistoryCursor</c>: encoding, versioning and opaque wire representation belong to the
/// read layer, and persistence should not need a change when the cursor's wire format does.
/// </summary>
public sealed record ConnectorPersistedSyncRunPage
{
    public required IReadOnlyList<ConnectorPersistedSyncRun> Items { get; init; }

    public required bool HasMore { get; init; }

    /// <summary>Ordering value of the LAST returned item, or null when <see cref="HasMore"/> is false.</summary>
    public DateTimeOffset? NextStartedAt { get; init; }

    /// <summary>Tiebreak value of the LAST returned item, or null when <see cref="HasMore"/> is false.</summary>
    public Guid? NextSyncRunId { get; init; }
}

/// <summary>
/// One persisted discovery snapshot, exactly as stored — and therefore with NO <c>Status</c> and NO
/// <c>Error</c>. Only successful discoveries are ever persisted, so both would be constants; the S4
/// read provider supplies them when it projects onto the generic read contract.
/// </summary>
public sealed record ConnectorPersistedDiscoverySnapshot
{
    public required Guid SnapshotId { get; init; }
    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }
    public required DateTimeOffset DiscoveredAt { get; init; }
    public required long ConfigurationRevision { get; init; }

    /// <summary>Descriptive source/product version. Deliberately unbounded, matching the contract.</summary>
    public string? SourceVersion { get; init; }

    public required IReadOnlyList<ConnectorDiscoveredEntity> Entities { get; init; }
}
