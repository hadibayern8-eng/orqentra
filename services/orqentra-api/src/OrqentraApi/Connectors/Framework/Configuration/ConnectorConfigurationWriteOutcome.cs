namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// How a compare-and-set CONFIGURATION WRITE ended.
///
/// Structured rather than exceptional, because all three are ordinary results a caller must handle,
/// and because a zero-row UPDATE cannot be classified from its row count alone.
/// </summary>
public enum ConnectorConfigurationWriteStatus
{
    /// <summary>The expected epoch was still current; the write applied and the epoch advanced.</summary>
    Success,

    /// <summary>
    /// The connector does not exist, OR it belongs to another organization. These are deliberately
    /// INDISTINGUISHABLE — the same rule the connector lookup already follows, so a caller cannot
    /// probe for the existence of another tenant's connector.
    /// </summary>
    NotFound,

    /// <summary>
    /// The connector is visible but its epoch has moved: somebody else wrote first. The caller's
    /// intent was never applied. Correct response is to re-read and re-apply.
    /// </summary>
    RevisionConflict,
}

/// <summary>
/// The result of a configuration-write compare-and-set.
///
/// <see cref="ObservedRevision"/> is populated only when the connector was visible to this tenant,
/// so it can never disclose another organization's state — and for a caller that can already read
/// the row through the ordinary lookup it adds no information, only a better error message.
/// </summary>
public sealed record ConnectorConfigurationWriteOutcome
{
    private ConnectorConfigurationWriteOutcome(
        ConnectorConfigurationWriteStatus status,
        long? previousRevision,
        long? newRevision,
        long? observedRevision)
    {
        Status = status;
        PreviousRevision = previousRevision;
        NewRevision = newRevision;
        ObservedRevision = observedRevision;
    }

    public ConnectorConfigurationWriteStatus Status { get; }

    /// <summary>The epoch the write was applied against. Set on success only.</summary>
    public long? PreviousRevision { get; }

    /// <summary>The epoch PostgreSQL assigned. Set on success only, and never chosen by a caller.</summary>
    public long? NewRevision { get; }

    /// <summary>The epoch actually stored, for a tenant-visible connector. Null when NotFound.</summary>
    public long? ObservedRevision { get; }

    public bool IsSuccess => Status == ConnectorConfigurationWriteStatus.Success;

    public static ConnectorConfigurationWriteOutcome Succeeded(long previousRevision, long newRevision)
        => new(ConnectorConfigurationWriteStatus.Success, previousRevision, newRevision, newRevision);

    public static ConnectorConfigurationWriteOutcome NotFound()
        => new(ConnectorConfigurationWriteStatus.NotFound, null, null, null);

    public static ConnectorConfigurationWriteOutcome Conflict(long observedRevision)
        => new(ConnectorConfigurationWriteStatus.RevisionConflict, null, null, observedRevision);
}

/// <summary>
/// How a compare-and-set VERIFICATION WRITE ended.
///
/// <see cref="VerificationStale"/> is NOT named RevisionConflict, even though both arise from a
/// zero-row UPDATE, because the correct caller behaviour is opposite:
///
///     RevisionConflict   -> re-read and re-apply the intent. Retrying is correct.
///     VerificationStale  -> DISCARD the verification result. Retrying against the new epoch would
///                           certify configuration that was never tested.
///
/// Giving them one name is precisely how the second turns into the first by accident.
/// </summary>
public enum ConnectorVerificationWriteStatus
{
    /// <summary>The tested epoch was still current; it is now recorded as verified.</summary>
    Success,

    /// <summary>Connector missing or belonging to another organization — indistinguishable.</summary>
    NotFound,

    /// <summary>
    /// The configuration changed while the verification was running, or its schema version no
    /// longer matches. The result certifies an epoch that is no longer current and MUST be thrown
    /// away — a network test performed against epoch 7 says nothing whatsoever about epoch 8.
    /// </summary>
    VerificationStale,
}

/// <summary>The result of a verification compare-and-set.</summary>
public sealed record ConnectorVerificationWriteOutcome
{
    private ConnectorVerificationWriteOutcome(
        ConnectorVerificationWriteStatus status,
        long? verifiedRevision,
        long? observedRevision)
    {
        Status = status;
        VerifiedRevision = verifiedRevision;
        ObservedRevision = observedRevision;
    }

    public ConnectorVerificationWriteStatus Status { get; }

    /// <summary>The epoch now recorded as verified. Set on success only.</summary>
    public long? VerifiedRevision { get; }

    /// <summary>The epoch actually stored, for a tenant-visible connector. Null when NotFound.</summary>
    public long? ObservedRevision { get; }

    public bool IsSuccess => Status == ConnectorVerificationWriteStatus.Success;

    public static ConnectorVerificationWriteOutcome Succeeded(long verifiedRevision)
        => new(ConnectorVerificationWriteStatus.Success, verifiedRevision, verifiedRevision);

    public static ConnectorVerificationWriteOutcome NotFound()
        => new(ConnectorVerificationWriteStatus.NotFound, null, null);

    public static ConnectorVerificationWriteOutcome Stale(long observedRevision)
        => new(ConnectorVerificationWriteStatus.VerificationStale, null, observedRevision);
}
