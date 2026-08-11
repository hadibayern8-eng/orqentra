namespace OrqentraApi.Secrets;

/// <summary>
/// Narrow adapter over the Vault KV v2 operations actually used by
/// <see cref="VaultSecretStore"/>. No VaultSharp type appears in this interface — VaultSharp is
/// a replaceable community dependency confined entirely to <see cref="VaultSharpClient"/>.
///
/// Paths are logical KV v2 paths (e.g. <c>orqentra/development/organizations/.../connectors/...</c>),
/// without the <c>secret/data/</c> or <c>secret/metadata/</c> API prefix — the implementation
/// is responsible for that translation.
/// </summary>
public interface IVaultClient
{
    /// <summary>Returns the full field map at the path, or null if no secret exists there.</summary>
    Task<IDictionary<string, object>?> ReadAsync(string path, CancellationToken ct);

    /// <summary>
    /// Merges the given fields into the document at the path using a server-side patch when a
    /// version already exists, or a compare-and-set create (only succeeds if no version exists
    /// yet) when it does not. Never performs a client-side read-merge-overwrite.
    /// </summary>
    Task PatchAsync(string path, IDictionary<string, object> data, CancellationToken ct);

    /// <summary>
    /// Soft-deletes the latest version at the path. The Phase A runtime policy grants no delete
    /// capability — callers must expect this to fail with <see cref="VaultSecretStoreException"/>.
    /// </summary>
    Task DeleteAsync(string path, CancellationToken ct);
}
