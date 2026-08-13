namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// Safeguard: the disposable Vault integration fixtures (VaultHarnessTests and the Phase B
/// migration tests) write, mutate, and probe permission-denial against a THROWAWAY dev-mode Vault.
/// They must NEVER target the durable local-development Vault (service
/// <c>orqentra-vault-persistent</c>, persistent Raft storage) that holds real development connector
/// credentials — doing so would scribble test data into, and run delete-probes against, real secrets.
///
/// The durable Vault is published on a dedicated loopback port (see
/// <c>infra/docker/docker-compose.yml</c> / <c>VAULT_PERSISTENT_PORT</c>, default 8210), distinct
/// from any disposable dev-mode Vault. This guard refuses when <c>ORQENTRA_VAULT_TEST_ADDR</c>
/// resolves to that port, or to an explicit <c>ORQENTRA_VAULT_PERSISTENT_ADDR</c> if the developer
/// sets one. It is enforced two ways: as a loud Skip reason on the harness attributes, and as a hard
/// throw when a real store is constructed (defense in depth).
/// </summary>
internal static class PersistentVaultGuard
{
    /// <summary>Loopback port the durable local-development Vault publishes (docker-compose default).</summary>
    public const string PersistentVaultPort = "8210";

    private const string PersistentAddrVar = "ORQENTRA_VAULT_PERSISTENT_ADDR";

    /// <summary>
    /// Returns a non-null refusal reason if <paramref name="testAddress"/> resolves to the durable
    /// local-development Vault; otherwise null.
    /// </summary>
    public static string? RefusalReason(string? testAddress)
    {
        if (string.IsNullOrWhiteSpace(testAddress))
            return null;

        if (Uri.TryCreate(testAddress, UriKind.Absolute, out var uri) &&
            uri.Port.ToString() == PersistentVaultPort)
            return Refusal($"published port {PersistentVaultPort}");

        var persistent = Environment.GetEnvironmentVariable(PersistentAddrVar);
        if (!string.IsNullOrWhiteSpace(persistent) &&
            string.Equals(persistent.TrimEnd('/'), testAddress.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            return Refusal(PersistentAddrVar);

        return null;
    }

    /// <summary>Hard-fails (throws) if the address resolves to the durable local-development Vault.</summary>
    public static void EnsureNotPersistent(string? testAddress)
    {
        var reason = RefusalReason(testAddress);
        if (reason is not null)
            throw new InvalidOperationException(reason);
    }

    private static string Refusal(string match) =>
        $"REFUSING (safeguard): ORQENTRA_VAULT_TEST_ADDR resolves to the durable local-development " +
        $"Vault ({match}). Disposable Vault integration tests must never target the persistent Vault " +
        $"that holds real development connector credentials. Point ORQENTRA_VAULT_TEST_ADDR at a " +
        $"throwaway dev-mode Vault instead.";
}
