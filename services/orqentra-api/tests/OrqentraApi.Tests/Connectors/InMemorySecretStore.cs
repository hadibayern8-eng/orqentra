using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory ISecretStore for tests. No encryption — stores plain text.
/// Key: "{organizationId}:{connectorId}:{secretName}"
/// </summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _store = new();
    private readonly object _lock = new();

    private static string Key(string orgId, string connectorId, string name)
        => $"{orgId}:{connectorId}:{name}";

    public Task StoreSecretAsync(
        string organizationId, string connectorId, string secretName, string secretValue,
        CancellationToken ct = default)
    {
        lock (_lock) _store[Key(organizationId, connectorId, secretName)] = secretValue;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock)
        {
            _store.TryGetValue(Key(organizationId, connectorId, secretName), out var v);
            return Task.FromResult(v);
        }
    }

    public Task DeleteSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock) _store.Remove(Key(organizationId, connectorId, secretName));
        return Task.CompletedTask;
    }

    public Task<bool> HasSecretAsync(
        string organizationId, string connectorId, string secretName,
        CancellationToken ct = default)
    {
        lock (_lock)
            return Task.FromResult(_store.ContainsKey(Key(organizationId, connectorId, secretName)));
    }

    // ── Cross-org safety helper (for RLS tests) ───────────────────────────────

    /// <summary>
    /// Returns the plain-text value ignoring org/connector scope — for asserting cross-org isolation.
    /// </summary>
    public string? PeekRaw(string organizationId, string connectorId, string secretName)
    {
        lock (_lock)
        {
            _store.TryGetValue(Key(organizationId, connectorId, secretName), out var v);
            return v;
        }
    }
}
