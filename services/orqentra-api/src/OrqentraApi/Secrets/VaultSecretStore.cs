namespace OrqentraApi.Secrets;

/// <summary>
/// Vault-backed secret store. Not yet registered as the runtime <see cref="ISecretStore"/> —
/// Phase A keeps <see cref="PostgresSecretStore"/> active. This class is built, tested, and
/// exercised against a disposable Vault instance now so the later DI cutover (Phase C) is a
/// single, low-risk line change.
///
/// One KV v2 document per <see cref="CredentialReference"/> (per organization+connector), holding
/// all of that connector's secret fields as a flat map. <see cref="StoreSecretAsync"/> always
/// goes through <see cref="IVaultClient.PatchAsync"/> — a server-side merge, never a client-side
/// read-merge-overwrite.
/// </summary>
public sealed class VaultSecretStore(IVaultClient vaultClient) : ISecretStore
{
    /// <summary>
    /// The Vault-backed store only accepts canonical references. Legacy Odoo references are a
    /// Phase A/B PostgreSQL-only compatibility affordance — they are rewritten to canonical during
    /// Phase B before any Vault cutover, so reaching Vault with one is a programming error and
    /// fails closed rather than writing a secret to an environment-less path.
    /// </summary>
    private static void EnsureCanonical(CredentialReference reference)
    {
        if (reference.IsLegacy)
            throw new VaultSecretStoreException(
                "Legacy connector credential references are not supported by the Vault-backed store; " +
                "they are converted to the canonical format during Phase B migration.");
    }

    public async Task StoreSecretAsync(
        CredentialReference reference, string secretName, string secretValue,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        await vaultClient.PatchAsync(
            reference.VaultPath,
            new Dictionary<string, object> { [secretName] = secretValue },
            ct);
    }

    public async Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        var data = await vaultClient.ReadAsync(reference.VaultPath, ct);
        if (data is null) return null;
        return data.TryGetValue(secretName, out var value) ? value?.ToString() : null;
    }

    public async Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        var data = await vaultClient.ReadAsync(reference.VaultPath, ct);
        return data is not null && data.ContainsKey(secretName);
    }

    /// <summary>
    /// Not supported by the Phase A runtime policy (no delete capability is granted). This call
    /// will surface a <see cref="VaultSecretStoreException"/> wrapping Vault's permission-denied
    /// response — it does not crash or hang. See the connector-deletion deferred-lifecycle note:
    /// future delete behavior is soft-delete first, with permanent destruction only through a
    /// separate, approved retention-cleanup process.
    /// </summary>
    public async Task DeleteSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        await vaultClient.DeleteAsync(reference.VaultPath, ct);
    }
}
