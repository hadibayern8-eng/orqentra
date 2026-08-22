namespace OrqentraApi.Secrets;

/// <summary>
/// Vault-backed secret store - the ONLY <see cref="ISecretStore"/> implementation in the API
/// since Phase D retired the legacy PostgreSQL/AES path. This class is built, tested, and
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
    /// One connector configuration request becomes ONE Vault merge-patch.
    ///
    /// Set writes the value; Clear passes a null, which removes that key and leaves every other
    /// field at the path untouched. A retained field never reaches here at all — the caller drops
    /// it when mapping to <see cref="SecretFieldChange"/>.
    /// </summary>
    public async Task ApplySecretChangesAsync(
        CredentialReference reference,
        IReadOnlyList<SecretFieldChange> changes,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        ArgumentNullException.ThrowIfNull(changes);

        // Nothing to do is not an error, and must not produce an empty Vault write.
        if (changes.Count == 0) return;

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            if (!payload.TryAdd(change.Key,
                    change.Kind == SecretFieldChangeKind.Set ? change.Value : null))
            {
                // Two operations on one key in one batch has no defined outcome — patch order is
                // not a contract. Refusing is better than silently applying whichever came last.
                throw new ArgumentException(
                    $"Secret field '{change.Key}' appears more than once in one batch.",
                    nameof(changes));
            }
        }

        await vaultClient.PatchWithRemovalsAsync(reference.VaultPath, payload, ct);
    }

    /// <summary>
    /// Key names only. The document is read internally — KV v2 offers no way to enumerate field
    /// names without it — but no value crosses this boundary.
    /// </summary>
    public async Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        var data = await vaultClient.ReadAsync(reference.VaultPath, ct);
        return data is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(data.Keys, StringComparer.Ordinal);
    }
}
