namespace OrqentraApi.Secrets;

/// <summary>
/// The Vault-side state a secret mutation is prepared against.
///
/// WHY THIS IS NOT JUST (Exists, Version)
///
/// Data visibility and version lineage are DIFFERENT THINGS, and conflating them produces an
/// unfenceable mutation. Measured against a real Vault under the runtime policy:
///
///   after a root soft-delete of the latest version V
///     DATA read              -> 404          ("looks like it never existed")
///     METADATA read          -> current_version = V
///     write with cas = 0     -> HTTP 400     (the path is NOT absent)
///     write with cas = V     -> succeeds
///
/// A baseline taken from a data read would conclude "absent, use cas=0" and every mutation on such
/// a path would fail. The state below is taken from METADATA, which is authoritative for the
/// concurrency lineage, and the runtime token is granted metadata read precisely for this.
/// </summary>
public enum ConnectorSecretPathState
{
    /// <summary>
    /// No metadata at this path: it has genuinely never held a version. Mutations are bound to
    /// Vault's create-only <c>cas=0</c>.
    /// </summary>
    NeverExisted,

    /// <summary>Latest version holds readable data. Mutations are bound to <c>cas=V</c> via PATCH.</summary>
    Active,

    /// <summary>
    /// Latest version is soft-deleted: metadata still reports it, data reads 404.
    ///
    /// PATCH is NOT usable here — measured to return 404 — so a mutation must use a conditional
    /// WRITE at <c>cas=V</c>. That does not resurrect the deleted values (measured), which is the
    /// behaviour we want: a deleted secret stays deleted.
    /// </summary>
    SoftDeleted,

    /// <summary>
    /// Latest version is destroyed. Behaves like <see cref="SoftDeleted"/> for our purposes: data
    /// reads 404, PATCH returns 404, conditional WRITE at <c>cas=V</c> succeeds.
    /// </summary>
    Destroyed,
}

/// <summary>
/// The concurrency baseline for one connector's secret document. Carries no secret value, no
/// configured-key list and no path — only what a mutation needs in order to be CAS-bound.
///
/// Configured-key questions are deliberately NOT answered here: they require a DATA read that
/// fencing itself does not need, and <c>GetConfiguredSecretKeysAsync</c> already exists for them.
/// </summary>
public sealed record ConnectorSecretMutationBaseline
{
    public required ConnectorSecretPathState State { get; init; }

    /// <summary>
    /// The version a mutation must be bound to. 0 exactly when <see cref="State"/> is
    /// <see cref="ConnectorSecretPathState.NeverExisted"/>; otherwise the metadata's current
    /// version, which is always &gt; 0.
    /// </summary>
    public required long Version { get; init; }

    /// <summary>True when the latest version holds no readable data (deleted or destroyed).</summary>
    public bool DataUnavailable =>
        State is ConnectorSecretPathState.SoftDeleted or ConnectorSecretPathState.Destroyed;

    public static ConnectorSecretMutationBaseline NeverExisted() =>
        new() { State = ConnectorSecretPathState.NeverExisted, Version = 0 };
}
