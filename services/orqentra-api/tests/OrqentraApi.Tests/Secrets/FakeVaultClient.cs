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

    /// <summary>
    /// Mirrors KV v2 merge-patch: a null value REMOVES that key, everything else at the path is
    /// untouched, and a batch containing only removals against a non-existent path is a no-op
    /// rather than a document of nulls.
    /// </summary>
    public Task PatchWithRemovalsAsync(
        string path, IDictionary<string, object?> data, CancellationToken ct)
    {
        PatchCallCount++;
        if (ThrowOnNextPatch is { } ex) { ThrowOnNextPatch = null; throw ex; }

        if (!_store.TryGetValue(path, out var existing))
        {
            var sets = data.Where(kv => kv.Value is not null).ToList();
            if (sets.Count == 0) return Task.CompletedTask;   // clear-only on an absent path

            existing = new Dictionary<string, object>();
            _store[path] = existing;
            foreach (var kv in sets) existing[kv.Key] = kv.Value!;
            return Task.CompletedTask;
        }

        foreach (var kv in data)
        {
            if (kv.Value is null) existing.Remove(kv.Key);
            else                  existing[kv.Key] = kv.Value;
        }

        return Task.CompletedTask;
    }

    /// <summary>Test-only view of what is stored at a path, for asserting field-level effects.</summary>
    public IReadOnlyDictionary<string, object>? Peek(string path)
        => _store.TryGetValue(path, out var data) ? data : null;
}
