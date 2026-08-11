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

    public Task DeleteSecretAsync(
        CredentialReference reference, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock) _store.Remove(Key(reference, secretName));
        return Task.CompletedTask;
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
