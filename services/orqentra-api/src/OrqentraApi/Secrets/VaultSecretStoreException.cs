namespace OrqentraApi.Secrets;

/// <summary>
/// Thrown when a Vault operation fails — unreachable server, authentication failure, or a
/// denied capability (for example, DeleteSecretAsync under the Phase A runtime policy, which
/// intentionally grants no delete capability). Derives directly from <see cref="Exception"/> so
/// it cannot be silently absorbed by narrow client/degraded-result catch blocks.
///
/// The message never contains a secret value, a Vault token, or a connection string — only the
/// operation, path shape, and underlying error category.
/// </summary>
public sealed class VaultSecretStoreException : Exception
{
    public VaultSecretStoreException(string message) : base(message) { }

    public VaultSecretStoreException(string message, Exception innerException)
        : base(message, innerException) { }
}
