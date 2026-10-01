using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory ISecretStore for tests. No encryption — stores plain text.
/// Key: "{environment}:{organizationId}:{connectorId}:{secretName}"
/// </summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _store = new();
    private readonly object _lock = new();

    private static string Key(CredentialReference reference, string name) =>
        $"{reference.Environment}:{reference.OrganizationId}:{reference.ConnectorId}:{name}";

    public Task StoreSecretAsync(
        CredentialReference reference, string secretName, string secretValue,
        CancellationToken ct = default)
    {
        lock (_lock) _store[Key(reference, secretName)] = secretValue;
        return Task.CompletedTask;
    }

    /// <summary>Counts secret reads, so a test can prove a refused run never read a credential.</summary>
    public int GetSecretCallCount { get; private set; }

    /// <summary>Set to make a secret READ fail — a fault after a sync run has started (the run row exists).</summary>
    public Exception? ThrowOnGetSecret { get; set; }

    public Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            GetSecretCallCount++;
            if (ThrowOnGetSecret is not null) throw ThrowOnGetSecret;
            _store.TryGetValue(Key(reference, secretName), out var v);
            return Task.FromResult(v);
        }
    }

    /// <summary>
    /// Mirrors the Vault merge-patch: Set writes, Clear removes that key alone, and every other
    /// field at the reference is untouched. Applied as a unit so a partially-applied batch cannot
    /// be observed - matching the atomicity the real store gets from one KV v2 patch.
    /// </summary>
    public Task ApplySecretChangesAsync(
        CredentialReference reference, IReadOnlyList<SecretFieldChange> changes,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            foreach (var change in changes)
            {
                if (change.Kind == SecretFieldChangeKind.Set)
                    _store[Key(reference, change.Key)] = change.Value!;
                else
                    _store.Remove(Key(reference, change.Key));
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Makes a configured-state read fail, modelling an unreachable credential store. The D4 read
    /// contract answers 200 with secrets_status=unavailable in that case - never a false
    /// "not configured", and never a 5xx, because the configuration itself was read successfully.
    /// </summary>
    public Exception? ThrowOnConfiguredKeyRead { get; set; }

    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
        if (ThrowOnConfiguredKeyRead is not null) throw ThrowOnConfiguredKeyRead;

        var prefix = Key(reference, "");
        lock (_lock)
        {
            var keys = _store.Keys
                .Where(k => k.StartsWith(prefix, StringComparison.Ordinal))
                .Select(k => k[prefix.Length..])
                .ToHashSet(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlySet<string>>(keys);
        }
    }

    /// <summary>Empties the store, for suites that share one host across tests.</summary>
    public void Clear()
    {
        lock (_lock) _store.Clear();
    }

    /// <summary>Counts existence probes, so a test can prove Vault was not contacted at all.</summary>
    public int HasSecretCallCount { get; private set; }

    /// <summary>Set to model an unreachable credential service — distinct from an absent secret.</summary>
    public Exception? ThrowOnHasSecret { get; set; }

    public Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            HasSecretCallCount++;
            if (ThrowOnHasSecret is not null) throw ThrowOnHasSecret;
            return Task.FromResult(_store.ContainsKey(Key(reference, secretName)));
        }
    }

    // ── Cross-org safety helper (for RLS tests) ───────────────────────────────

    /// <summary>
    /// Returns the plain-text value ignoring org/connector scope — for asserting cross-org isolation.
    /// </summary>
    public string? PeekRaw(CredentialReference reference, string secretName)
    {
        lock (_lock)
        {
            _store.TryGetValue(Key(reference, secretName), out var v);
            return v;
        }
    }
}
