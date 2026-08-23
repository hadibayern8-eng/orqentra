namespace OrqentraApi.Secrets;

/// <summary>
/// Vault-backed secret store - the ONLY <see cref="ISecretStore"/> implementation in the API
/// since Phase D retired the legacy PostgreSQL/AES path. This class is built, tested, and
/// exercised against a disposable Vault instance now so the later DI cutover (Phase C) is a
/// single, low-risk line change.
///
/// One KV v2 document per <see cref="CredentialReference"/> (per organization+connector), holding
/// all of that connector's secret fields as a flat map. EVERY mutation is compare-and-set bound:
/// the operation is chosen from a METADATA baseline before anything is sent, so a request delayed
/// in the network can never apply once a fence has advanced the version past it.
///
/// It also implements <see cref="IConnectorSecretCoordinationStore"/>, the internal surface used by
/// secret routing and recovery. That is where the reserved <c>__orqentra_</c> namespace lives; the
/// ordinary secret methods reject it outright.
/// </summary>
public sealed class VaultSecretStore(IVaultClient vaultClient)
    : ISecretStore, IConnectorSecretCoordinationStore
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
        ReservedSecretKeys.RejectIfReserved(secretName, nameof(secretName));

        // The legacy single-field path, still used by Odoo's configure. It is NOT CAS-bound: Odoo
        // is outside generic secret routing (it sits at configuration epoch 0) and has no
        // pending-mutation coordination to fence. Generic routing must use
        // ApplyConditionalSecretChangesAsync instead — a structural test enforces that.
        var baseline = await vaultClient.ReadBaselineAsync(reference.VaultPath, ct);
        await vaultClient.ApplyConditionalAsync(
            reference.VaultPath, baseline,
            new Dictionary<string, object?> { [secretName] = secretValue }, ct);
    }

    public async Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        ReservedSecretKeys.RejectIfReserved(secretName, nameof(secretName));

        var data = await vaultClient.ReadAsync(reference.VaultPath, ct);
        if (data is null) return null;
        return data.TryGetValue(secretName, out var value) ? value?.ToString() : null;
    }

    public async Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        ReservedSecretKeys.RejectIfReserved(secretName, nameof(secretName));

        var data = await vaultClient.ReadAsync(reference.VaultPath, ct);
        return data is not null && data.ContainsKey(secretName);
    }

    /// <summary>
    /// The concurrency baseline a mutation will be CAS-bound to. Metadata only — no secret value,
    /// no key list, no path leaves the store.
    /// </summary>
    public Task<ConnectorSecretMutationBaseline> ReadMutationBaselineAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        return vaultClient.ReadBaselineAsync(reference.VaultPath, ct);
    }

    /// <summary>
    /// One connector configuration request becomes ONE CAS-bound Vault operation carrying every
    /// change AND the coordination token that identifies it.
    ///
    /// The token rides in the same operation on purpose: a separate write would leave a window in
    /// which the secrets changed but nothing records which mutation did it, which is precisely what
    /// recovery must be able to determine after a crash.
    /// </summary>
    public async Task ApplyConditionalSecretChangesAsync(
        CredentialReference reference,
        ConnectorSecretMutationBaseline baseline,
        IReadOnlyList<SecretFieldChange> changes,
        string coordinationToken,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(changes);

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var change in changes)
        {
            // A caller-supplied reserved key would let the coordination state be forged.
            ReservedSecretKeys.RejectIfReserved(change.Key, nameof(changes));

            if (!payload.TryAdd(change.Key,
                    change.Kind == SecretFieldChangeKind.Set ? change.Value : null))
            {
                throw new ArgumentException(
                    $"Secret field '{change.Key}' appears more than once in one batch.",
                    nameof(changes));
            }
        }

        payload[ReservedSecretKeys.CoordinationKey] = coordinationToken;

        await vaultClient.ApplyConditionalAsync(reference.VaultPath, baseline, payload, ct);
    }

    /// <summary>
    /// A recovery fence: a CAS-bound operation that writes ONLY coordination metadata.
    ///
    /// It changes no connector secret. Its entire purpose is to advance the Vault version away from
    /// the one a stuck mutation is bound to, after which that mutation can never apply — which is
    /// what makes releasing the PostgreSQL marker safe, with no reliance on elapsed time.
    /// </summary>
    public Task FenceAsync(
        CredentialReference reference,
        ConnectorSecretMutationBaseline baseline,
        string fenceToken,
        CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        ArgumentNullException.ThrowIfNull(baseline);

        return vaultClient.ApplyConditionalAsync(
            reference.VaultPath, baseline,
            new Dictionary<string, object?> { [ReservedSecretKeys.CoordinationKey] = fenceToken }, ct);
    }

    /// <summary>Reads the coordination token, for recovery classification only. Never a secret.</summary>
    public async Task<string?> ReadCoordinationTokenAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        var data = await vaultClient.ReadAsync(reference.VaultPath, ct);
        return data is not null
            && data.TryGetValue(ReservedSecretKeys.CoordinationKey, out var v) ? v?.ToString() : null;
    }

    public async Task ApplySecretChangesAsync(
        CredentialReference reference,
        IReadOnlyList<SecretFieldChange> changes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0) return;

        // Legacy entry point, retained for callers with no mutation coordination. Generic secret
        // routing must not use it — it derives its own baseline rather than being handed the one
        // the PostgreSQL marker was bound to, so a fence could not exclude it.
        EnsureCanonical(reference);
        var baseline = await vaultClient.ReadBaselineAsync(reference.VaultPath, ct);
        await ApplyConditionalSecretChangesAsync(
            reference, baseline, changes, ReservedSecretKeys.MutationToken(Guid.Empty), ct);
    }

    /// <summary>
    /// Key names only, with Orqentra's reserved coordination keys FILTERED OUT.
    ///
    /// The document is read internally — KV v2 offers no way to enumerate field names without it —
    /// but no value crosses this boundary, and the caller never learns that internal metadata is
    /// present at all.
    /// </summary>
    public async Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
        EnsureCanonical(reference);
        var data = await vaultClient.ReadAsync(reference.VaultPath, ct);
        return data is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(
                data.Keys.Where(k => !ReservedSecretKeys.IsReserved(k)), StringComparer.Ordinal);
    }
}
