using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// In-memory IVaultClient test double. Mirrors the Phase A runtime policy by default: deletes
/// are denied (no delete capability granted), matching the real Vault policy written by
/// infra/docker/vault/bootstrap-dev.ps1. Supports one-shot failure injection for testing Vault
/// failure propagation without needing a real Vault server.
/// </summary>
public sealed class FakeVaultClient : IVaultClient
{
    private readonly Dictionary<string, Dictionary<string, object>> _store = new();

    /// <summary>True by default — mirrors the Phase A policy granting no delete capability.</summary>
    public bool DenyDelete { get; set; } = true;

    public Exception? ThrowOnNextRead   { get; set; }
    public Exception? ThrowOnNextPatch  { get; set; }
    public Exception? ThrowOnNextDelete { get; set; }

    public int ReadCallCount  { get; private set; }
    public int PatchCallCount { get; private set; }

    public Task<IDictionary<string, object>?> ReadAsync(string path, CancellationToken ct)
    {
        ReadCallCount++;
        if (ThrowOnNextRead is { } ex) { ThrowOnNextRead = null; throw ex; }

        if (_store.TryGetValue(path, out var data))
            return Task.FromResult<IDictionary<string, object>?>(new Dictionary<string, object>(data));

        return Task.FromResult<IDictionary<string, object>?>(null);
    }

    public Task PatchAsync(string path, IDictionary<string, object> data, CancellationToken ct)
    {
        PatchCallCount++;
        if (ThrowOnNextPatch is { } ex) { ThrowOnNextPatch = null; throw ex; }

        if (!_store.TryGetValue(path, out var existing))
        {
            existing = new Dictionary<string, object>();
            _store[path] = existing;
        }

        foreach (var kv in data)
            existing[kv.Key] = kv.Value;

        return Task.CompletedTask;
    }

    public Task DeleteAsync(string path, CancellationToken ct)
    {
        if (ThrowOnNextDelete is { } ex) { ThrowOnNextDelete = null; throw ex; }

        if (DenyDelete)
            throw new VaultSecretStoreException(
                "Vault delete failed (HTTP 403): permission denied");

        _store.Remove(path);
        return Task.CompletedTask;
    }
}
