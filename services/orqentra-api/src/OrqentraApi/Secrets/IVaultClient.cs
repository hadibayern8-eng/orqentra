namespace OrqentraApi.Secrets;

/// <summary>
/// Narrow adapter over the Vault KV v2 operations actually used by
/// <see cref="VaultSecretStore"/>. No VaultSharp type appears in this interface — VaultSharp is
/// a replaceable community dependency confined entirely to <see cref="VaultSharpClient"/>.
///
/// Paths are logical KV v2 paths (e.g. <c>orqentra/development/organizations/.../connectors/...</c>),
/// without the <c>secret/data/</c> or <c>secret/metadata/</c> API prefix — the implementation
/// is responsible for that translation.
///
/// EVERY MUTATION HERE IS COMPARE-AND-SET BOUND, AND THAT IS THE POINT.
///
/// An unconditional write can still take effect long after the caller gave up on it, which makes
/// recovery from an ambiguous outcome impossible: nothing can prove the request will not arrive
/// later. Binding every mutation to a version lets a fence exist — advance the version and the
/// stale request is permanently dead, with no reliance on elapsed time.
///
/// There is deliberately no delete operation. The runtime policy grants no delete capability, and
/// removing ONE field is a merge-patch null, not a delete of the whole version.
/// </summary>
public interface IVaultClient
{
    /// <summary>Returns the full field map at the path, or null if no readable secret exists there.</summary>
    Task<IDictionary<string, object>?> ReadAsync(string path, CancellationToken ct);

    /// <summary>
    /// Reads the CONCURRENCY BASELINE from KV v2 METADATA — the authoritative source for a path's
    /// version lineage.
    ///
    /// Metadata, never data. A soft-deleted latest version reads 404 on data while its metadata
    /// still reports the current version, so a data-derived baseline would mistake it for an absent
    /// path and bind every mutation to <c>cas=0</c>, which Vault then rejects.
    /// </summary>
    Task<ConnectorSecretMutationBaseline> ReadBaselineAsync(string path, CancellationToken ct);

    /// <summary>
    /// Applies one CAS-BOUND mutation, choosing the operation from the baseline BEFORE anything is
    /// transmitted. There is no "try one thing, fall back to another" — a fallback request is by
    /// definition not bound to the version the caller reasoned about.
    ///
    ///   NeverExisted            create-only write at cas = 0
    ///   Active                  merge-patch at cas = V   (null removes a field)
    ///   SoftDeleted/Destroyed   write at cas = V         (PATCH returns 404 on those; measured)
    ///
    /// Throws <see cref="SecretMutationException"/>; a compare-and-set mismatch surfaces as
    /// <see cref="SecretMutationFailureKind.VersionConflict"/>, which proves nothing was applied.
    /// </summary>
    Task ApplyConditionalAsync(
        string path,
        ConnectorSecretMutationBaseline baseline,
        IDictionary<string, object?> data,
        CancellationToken ct);
}
