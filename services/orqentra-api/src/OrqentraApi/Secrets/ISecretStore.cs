namespace OrqentraApi.Secrets;

/// <summary>
/// Generic persistent secret store. Implementations may be PostgreSQL-backed (dev/prod)
/// or in-memory (tests). Secrets are stored encrypted; callers work with plain text.
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// Stores (or replaces) a secret for the given connector.
    /// The value is encrypted by the implementation before persistence.
    /// </summary>
    Task StoreSecretAsync(
        string organizationId, string connectorId, string secretName, string secretValue,
        CancellationToken ct = default);

    /// <summary>
    /// Returns the decrypted secret value, or null if not found.
    /// </summary>
    Task<string?> GetSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default);

    /// <summary>
    /// Deletes a secret. No-op if it does not exist.
    /// </summary>
    Task DeleteSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default);

    /// <summary>
    /// Returns true if a secret with the given name exists for this connector.
    /// </summary>
    Task<bool> HasSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default);
}
