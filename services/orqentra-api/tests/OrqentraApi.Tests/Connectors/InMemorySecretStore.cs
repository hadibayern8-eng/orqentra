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

    public Task<string?> GetSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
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

    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
        CredentialReference reference, CancellationToken ct = default)
    {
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

    public Task<bool> HasSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock)
            return Task.FromResult(_store.ContainsKey(Key(reference, secretName)));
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
