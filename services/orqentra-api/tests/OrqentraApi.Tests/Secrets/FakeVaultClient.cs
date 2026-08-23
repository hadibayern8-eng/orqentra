using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// In-memory IVaultClient test double. Models KV v2 closely enough for the fencing protocol to be
/// exercised without a server: a per-path version counter, compare-and-set enforcement, merge-patch
/// null removal, and the deleted/destroyed states where PATCH is unusable.
///
/// The REAL semantics are proven in VaultHarnessTests against a live Vault; this double exists so
/// orchestration-level races can be driven deterministically.
/// </summary>
public sealed class FakeVaultClient : IVaultClient
{
    private sealed class Entry
    {
        public Dictionary<string, object> Data = new(StringComparer.Ordinal);
        public long Version;
        public ConnectorSecretPathState State = ConnectorSecretPathState.Active;
    }

    private readonly Dictionary<string, Entry> _store = new(StringComparer.Ordinal);

    public Exception? ThrowOnNextRead     { get; set; }
    public Exception? ThrowOnNextPatch    { get; set; }
    public Exception? ThrowOnNextBaseline { get; set; }

    public int ReadCallCount     { get; private set; }
    public int PatchCallCount    { get; private set; }
    public int BaselineCallCount { get; private set; }

    /// <summary>Runs just before a mutation is applied — used to drive a competing CAS operation.</summary>
    public Func<Task>? BeforeApply { get; set; }

    public Task<IDictionary<string, object>?> ReadAsync(string path, CancellationToken ct)
    {
        ReadCallCount++;
        if (ThrowOnNextRead is { } ex) { ThrowOnNextRead = null; throw ex; }

        if (!_store.TryGetValue(path, out var e)) return Task.FromResult<IDictionary<string, object>?>(null);

        // Deleted and destroyed versions read 404, exactly as measured against Vault.
        if (e.State != ConnectorSecretPathState.Active)
            return Task.FromResult<IDictionary<string, object>?>(null);

        return Task.FromResult<IDictionary<string, object>?>(new Dictionary<string, object>(e.Data));
    }

    public Task<ConnectorSecretMutationBaseline> ReadBaselineAsync(string path, CancellationToken ct)
    {
        BaselineCallCount++;
        if (ThrowOnNextBaseline is { } ex) { ThrowOnNextBaseline = null; throw ex; }

        if (!_store.TryGetValue(path, out var e))
            return Task.FromResult(ConnectorSecretMutationBaseline.NeverExisted());

        return Task.FromResult(new ConnectorSecretMutationBaseline
        {
            State = e.State,
            Version = e.Version,
        });
    }

    public async Task ApplyConditionalAsync(
        string path, ConnectorSecretMutationBaseline baseline,
        IDictionary<string, object?> data, CancellationToken ct)
    {
        if (BeforeApply is { } hook) { BeforeApply = null; await hook(); }

        PatchCallCount++;
        if (ThrowOnNextPatch is { } ex) { ThrowOnNextPatch = null; throw ex; }

        var exists = _store.TryGetValue(path, out var e);
        var currentVersion = exists ? e!.Version : 0;

        // Compare-and-set, server-side. This is the whole mechanism the fence depends on.
        if (currentVersion != baseline.Version)
            throw new SecretMutationException(
                SecretMutationFailureKind.VersionConflict,
                "Vault secret mutation failed (HTTP 400).");

        if (!exists)
        {
            e = new Entry();
            _store[path] = e;
        }

        if (baseline.State == ConnectorSecretPathState.Active)
        {
            // Merge-patch: null removes, everything else is merged in.
            foreach (var (k, v) in data)
            {
                if (v is null) e!.Data.Remove(k);
                else e!.Data[k] = v;
            }
        }
        else
        {
            // Create, or a write over a deleted/destroyed version: only Sets materialise, and the
            // previous values are NOT resurrected.
            e!.Data = data.Where(kv => kv.Value is not null)
                          .ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.Ordinal);
        }

        e!.Version = currentVersion + 1;
        e.State = ConnectorSecretPathState.Active;
    }

    // ── Test-only state manipulation ─────────────────────────────────────────

    public IReadOnlyDictionary<string, object>? Peek(string path)
        => _store.TryGetValue(path, out var e) ? e.Data : null;

    public long VersionOf(string path) => _store.TryGetValue(path, out var e) ? e.Version : 0;

    /// <summary>Simulates a root-level soft-delete: metadata keeps the version, data reads 404.</summary>
    public void SoftDelete(string path)
    {
        if (_store.TryGetValue(path, out var e)) e.State = ConnectorSecretPathState.SoftDeleted;
    }

    public void Destroy(string path)
    {
        if (_store.TryGetValue(path, out var e)) e.State = ConnectorSecretPathState.Destroyed;
    }

    /// <summary>Simulates out-of-band metadata deletion — the lineage-loss case.</summary>
    public void DeleteMetadata(string path) => _store.Remove(path);
}
