namespace OrqentraApi.Secrets;

/// <summary>
/// Generic persistent secret store. Implementations may be PostgreSQL-backed (legacy, Phase A/B)
/// or Vault-backed (Phase C target) or in-memory (tests). Secrets are stored encrypted by the
/// implementation; callers work with plain text.
///
/// Every operation takes a <see cref="CredentialReference"/> — never raw organization/connector
/// strings. The reference must already be validated by the caller (see
/// <see cref="CredentialReferenceResolver"/>) before being passed here; implementations must not
/// attempt to reconstruct or re-derive a path from anything other than the given reference.
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// Stores (or replaces) a secret field at the given reference.
    /// The value is encrypted by the implementation before persistence.
    /// </summary>
    Task StoreSecretAsync(
        CredentialReference reference, string secretName, string secretValue,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the decrypted secret value, or null if not found.
    /// </summary>
    Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default);

    /// <summary>
    /// Deletes a secret field. No-op if it does not exist.
    /// </summary>
    Task DeleteSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default);

    /// <summary>
    /// Returns true if a secret field with the given name exists at this reference.
    /// </summary>
    Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default);
}
