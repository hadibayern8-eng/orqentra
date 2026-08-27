namespace OrqentraApi.Connectors.Framework.Configuration;

/// <summary>
/// The persisted generic-configuration state of ONE connector instance.
///
/// Four values and two derivations, and deliberately nothing else.
///
/// WHAT IS NOT HERE, AND WHY
///
///   HealthStatus / Enabled  — health is not verification. A connector can be 'healthy' having
///                             never had its configuration tested, and the whole point of
///                             VerifiedRevision is to stop those two being confused. Putting them
///                             in one model is how they get conflated again.
///   CredentialRef / secrets — this model is returned to callers; nothing on it can carry a
///                             credential, and there is no property for one to hide in.
///   IsSchemaCurrent         — the persistence layer does not know which schema version is current
///                             GLOBALLY. Only the configuration provider does. Deriving it here
///                             would mean injecting the provider resolver into a persistence model
///                             or hard-coding a version; both are wrong. Schema-compatibility is
///                             composed above this type, from this state plus the provider.
/// </summary>
public sealed record ConnectorConfigurationState
{
    /// <summary>The stored non-secret document. Empty is a legitimate configured value.</summary>
    public required ConnectorConfigurationDocument Configuration { get; init; }

    /// <summary>
    /// Which adapter configuration-definition version <see cref="Configuration"/> conforms to.
    /// NULL means generic configuration has never been adopted.
    /// </summary>
    public required int? SchemaVersion { get; init; }

    /// <summary>
    /// The monotonic configuration EPOCH. Not a count of changes: a future secret write advances it
    /// BEFORE attempting the Vault mutation, so a failed secret change can consume an epoch without
    /// altering the effective secret. Gaps are expected and are not corruption.
    /// </summary>
    public required long Revision { get; init; }

    /// <summary>
    /// The exact epoch that most recently passed verification, or NULL if none ever did. Never 0 —
    /// 0 is a real epoch meaning "generic persistence not yet authoritative", so using it for
    /// "unverified" would make the two indistinguishable.
    /// </summary>
    public required long? VerifiedRevision { get; init; }

    /// <summary>
    /// Whether this connector has committed configuration into the GENERIC model.
    ///
    /// Deliberately NOT called "Unconfigured" when false. The live Odoo connector sits at revision 0
    /// and is fully configured and working through ues_mapping['_odoo_config'] plus its Vault
    /// credential. Revision 0 says where the configuration LIVES, not whether it EXISTS.
    /// </summary>
    public bool HasGenericConfiguration => Revision > 0;

    /// <summary>
    /// Whether the configuration as it stands right now has been verified.
    ///
    /// Derived rather than stored, which is what makes verification go stale by itself: a
    /// configuration write advances <see cref="Revision"/> and leaves
    /// <see cref="VerifiedRevision"/> alone, so 10 == 11 simply stops being true. Nothing has to
    /// remember to invalidate anything.
    ///
    /// Schema currency is NOT part of this — see the type comment.
    /// </summary>
    public bool IsCurrentRevisionVerified => Revision > 0 && VerifiedRevision == Revision;
}

/// <summary>
/// Configuration state AND pending-marker state, read as ONE row version.
///
/// Two facts that must be consistent with each other are read together, because the D4 read
/// contract turns on their combination: a connector with a pending mutation is answered from
/// PostgreSQL alone, with no Vault call at all. Reading them separately would leave a window in
/// which the marker appeared between the two statements and Vault was contacted anyway.
///
/// Carries no credential reference, no Vault path, no Vault version and no pending operation id —
/// the marker is reported as a BOOLEAN plus a diagnostic timestamp, which is everything a caller
/// needs to know it must go to the recovery surface, and nothing it could act on directly.
/// </summary>
public sealed record ConnectorConfigurationSnapshot
{
    public required ConnectorConfigurationState State { get; init; }

    /// <summary>True when a secret mutation owns the marker and the connector is blocked.</summary>
    public required bool HasPendingSecretMutation { get; init; }

    /// <summary>
    /// When the pending mutation began. DIAGNOSTIC ONLY — age is never evidence that anything is
    /// safe to clear, and no decision here reads it.
    /// </summary>
    public required DateTimeOffset? PendingSince { get; init; }
}
