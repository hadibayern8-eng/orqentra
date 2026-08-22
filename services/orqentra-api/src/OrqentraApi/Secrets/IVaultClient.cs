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
    /// Merges the given fields into the document at the path, where a NULL value REMOVES that key
    /// (RFC 7386 merge-patch semantics) and every other field is left untouched.
    ///
    /// Separate from <see cref="PatchAsync"/> only in its signature: nullable values are what make
    /// field removal expressible, and the non-null overload is kept so existing single-field writes
    /// cannot accidentally pass a null.
    ///
    /// There is deliberately no delete operation on this interface. The runtime Vault policy grants
    /// no delete capability, and removing ONE field must never be able to soft-delete the whole
    /// version at the path.
    /// </summary>
    Task PatchWithRemovalsAsync(string path, IDictionary<string, object?> data, CancellationToken ct);
}
