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

    /// <summary>
    /// The expected epoch is still current, but a SECRET MUTATION owns the pending marker — this
    /// connector's secret material is not known to be stable right now.
    ///
    /// Distinct from <see cref="RevisionConflict"/> because the cause and the remedy differ. A
    /// conflict means somebody else got there first, and re-reading then re-applying is correct.
    /// This means the connector is mid-mutation: re-applying immediately would just fail again, and
    /// if the marker is stuck after an unknown Vault outcome it would keep failing until the
    /// mutation is resolved by hand. Collapsing the two would send callers into a pointless retry
    /// loop and hide a state an operator needs to see.
    /// </summary>
    SecretMutationInProgress,

    /// <summary>
    /// The connector has not adopted generic configuration (epoch 0), so generic secret routing
    /// does not apply to it. The live Odoo connector sits in exactly this state and stays there
    /// until its own separately approved cutover.
    /// </summary>
    ConfigurationNotAdopted,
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

    public static ConnectorConfigurationWriteOutcome MutationInProgress(long observedRevision)
        => new(ConnectorConfigurationWriteStatus.SecretMutationInProgress, null, null, observedRevision);

    public static ConnectorConfigurationWriteOutcome NotAdopted(long observedRevision)
        => new(ConnectorConfigurationWriteStatus.ConfigurationNotAdopted, null, null, observedRevision);
}

/// <summary>
/// The result of clearing a pending secret-mutation marker.
///
/// Deliberately NOT reusing <see cref="ConnectorConfigurationWriteOutcome"/>: completion advances no
/// epoch, so PreviousRevision/NewRevision would be permanently null and the shared type would
/// suggest a write that never happens.
/// </summary>
public enum ConnectorSecretMutationCompletionStatus
{
    /// <summary>The marker was owned by this operation at this epoch, and is now cleared.</summary>
    Success,

    /// <summary>Connector missing or belonging to another organization — indistinguishable.</summary>
    NotFound,

    /// <summary>
    /// The marker was NOT owned by this operation at this epoch — a different mutation owns it, the
    /// epoch moved, or it was already cleared.
    ///
    /// The correct response is to LEAVE IT ALONE and surface the state. There is deliberately no
    /// force-clear anywhere in this codebase: clearing a marker you do not own is exactly how a
    /// connector ends up unblocked while its secret material is still in an unknown state.
    /// </summary>
    NotOwned,
}

/// <summary>The result of a completion compare-and-set.</summary>
public sealed record ConnectorSecretMutationCompletionOutcome(
    ConnectorSecretMutationCompletionStatus Status,
    long? ObservedRevision)
{
    public bool IsSuccess => Status == ConnectorSecretMutationCompletionStatus.Success;

    public static ConnectorSecretMutationCompletionOutcome Succeeded(long observedRevision)
        => new(ConnectorSecretMutationCompletionStatus.Success, observedRevision);

    public static ConnectorSecretMutationCompletionOutcome NotFound()
        => new(ConnectorSecretMutationCompletionStatus.NotFound, null);

    public static ConnectorSecretMutationCompletionOutcome NotOwned(long? observedRevision)
        => new(ConnectorSecretMutationCompletionStatus.NotOwned, observedRevision);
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

    /// <summary>
    /// The tested epoch IS still current, but a secret mutation owns the pending marker, so the
    /// secret material behind this epoch is not known to be stable.
    ///
    /// This is the status that closes the race this whole mechanism exists for: a verification that
    /// began against epoch N+1 before its secret was written must not certify it. Like
    /// <see cref="VerificationStale"/> the result is DISCARDED — but the reason is different and an
    /// operator needs to be able to tell them apart, because this one can also mean a mutation is
    /// stuck and the connector needs attention.
    /// </summary>
    SecretMutationInProgress,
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

    public static ConnectorVerificationWriteOutcome MutationInProgress(long observedRevision)
        => new(ConnectorVerificationWriteStatus.SecretMutationInProgress, null, observedRevision);
}

/// <summary>
/// The pending-mutation state of one connector, for diagnostics and for the tests that prove a
/// stuck marker really does stay stuck.
///
/// Carries no secret value, no Vault path and no credential reference — the operation id is
/// coordination metadata with no cryptographic role, and the timestamp is diagnostic only.
/// </summary>
public sealed record ConnectorSecretMutationState
{
    public required long Revision { get; init; }

    /// <summary>Null when no mutation is pending. Non-null means the connector is BLOCKED.</summary>
    public required Guid? PendingOperationId { get; init; }

    /// <summary>
    /// The Vault KV v2 version the pending mutation is compare-and-set bound to, or null when none
    /// is pending. 0 means the Vault path had never existed when the mutation was prepared - which
    /// is NOT the same as unset, and is what lets an absent-path mutation be fenced with cas=0.
    ///
    /// A VAULT version, not a configuration epoch. The two are never derived from one another.
    /// </summary>
    public required long? PendingVaultBaseVersion { get; init; }

    /// <summary>
    /// When the pending mutation began. DIAGNOSTIC ONLY — age is not evidence that a marker can
    /// safely be cleared, because a client-side timeout says nothing about whether the Vault server
    /// already applied the request.
    /// </summary>
    public required DateTimeOffset? PendingStartedAt { get; init; }

    public bool HasPendingMutation => PendingOperationId is not null;
}
