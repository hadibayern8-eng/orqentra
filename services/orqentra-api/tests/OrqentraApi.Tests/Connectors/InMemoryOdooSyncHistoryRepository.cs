using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory implementation of IOdooSyncHistoryRepository for unit tests.
/// State persists across calls to the same instance (required for repeated-sync
/// deduplication tests). TryClaimSyncedRecordAsync is thread-safe so concurrent
/// tests produce deterministic results.
/// </summary>
public sealed class InMemoryOdooSyncHistoryRepository : IOdooSyncHistoryRepository
{
    private readonly Dictionary<Guid, OdooSyncRun> _runs = new();

    // idempotency_key → status: "claimed" | "dispatched" | "failed"
    private readonly Dictionary<string, string> _claimedKeys =
        new(StringComparer.Ordinal);

    // Guards _claimedKeys for thread-safe concurrent claim operations.
    private readonly SemaphoreSlim _claimGate = new(1, 1);

    /// <summary>
    /// Every run row that was STARTED, in start order. A sync that the eligibility gate refused, or that
    /// lost the overlap lock, must leave this empty — which is a property no result object can express,
    /// because both return a skipped result that looks the same from outside.
    /// </summary>
    public IReadOnlyList<OdooSyncRun> StartedRuns =>
        _runs.Values.OrderBy(r => r.StartedAt).ToList();

    /// <summary>Runs that reached a terminal status. A `running` row is absent here by design.</summary>
    public IReadOnlyList<OdooSyncRun> FinishedRuns =>
        _runs.Values.Where(r => r.FinishedAt is not null).OrderBy(r => r.StartedAt).ToList();

    // ── Run lifecycle ─────────────────────────────────────────────────────────

    public Task<Guid> StartRunAsync(
        Guid connectorId, string organizationId, string mode, string trigger = "manual",
        CancellationToken ct = default)
    {
        var runId = Guid.NewGuid();
        _runs[runId] = new OdooSyncRun(
            SyncRunId:         runId,
            ConnectorId:       connectorId,
            OrganizationId:    organizationId,
            Mode:              mode,
            Trigger:           trigger,
            StartedAt:         DateTimeOffset.UtcNow,
            FinishedAt:        null,
            Status:            "running",
            RecordsFetched:    0,
            EventsDispatched:  0,
            DuplicatesSkipped: 0,
            FailedRecords:     0,
            ErrorMessage:      null);
        return Task.FromResult(runId);
    }

    public Task FinishRunAsync(
        Guid syncRunId, string organizationId, string status,
        int recordsFetched, int eventsDispatched, int duplicatesSkipped,
        int failedRecords, string? errorMessage, CancellationToken ct = default)
    {
        if (_runs.TryGetValue(syncRunId, out var existing))
        {
            _runs[syncRunId] = existing with
            {
                FinishedAt        = DateTimeOffset.UtcNow,
                Status            = status,
                RecordsFetched    = recordsFetched,
                EventsDispatched  = eventsDispatched,
                DuplicatesSkipped = duplicatesSkipped,
                FailedRecords     = failedRecords,
                ErrorMessage      = errorMessage,
            };
        }
        return Task.CompletedTask;
    }

    // ── Atomic claim ──────────────────────────────────────────────────────────

    /// <inheritdoc />
    public async Task<bool> TryClaimSyncedRecordAsync(
        string organizationId, Guid connectorId, string recordModel,
        string recordId, string idempotencyKey,
        CancellationToken ct = default)
    {
        // Acquire the gate so concurrent claims for the same key are serialised.
        await _claimGate.WaitAsync(ct);
        try
        {
            if (_claimedKeys.TryGetValue(idempotencyKey, out var existing))
            {
                if (existing == "failed")
                {
                    // Previous dispatch failed — re-claim for retry.
                    _claimedKeys[idempotencyKey] = "claimed";
                    return true;
                }
                // Already claimed or dispatched by this or another run.
                return false;
            }

            _claimedKeys[idempotencyKey] = "claimed";
            return true;
        }
        finally
        {
            _claimGate.Release();
        }
    }

    /// <inheritdoc />
    public Task MarkDispatchedAsync(
        string organizationId, string idempotencyKey,
        CancellationToken ct = default)
    {
        lock (_claimedKeys)
        {
            if (_claimedKeys.TryGetValue(idempotencyKey, out var s) && s == "claimed")
                _claimedKeys[idempotencyKey] = "dispatched";
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task MarkDispatchFailedAsync(
        string organizationId, string idempotencyKey,
        CancellationToken ct = default)
    {
        lock (_claimedKeys)
        {
            if (_claimedKeys.TryGetValue(idempotencyKey, out var s) && s == "claimed")
                _claimedKeys[idempotencyKey] = "failed";
        }
        return Task.CompletedTask;
    }

    // ── History ───────────────────────────────────────────────────────────────

    public Task<IReadOnlyList<OdooSyncRun>> GetRecentRunsAsync(
        string organizationId, Guid connectorId, int limit, CancellationToken ct = default)
    {
        var result = _runs.Values
            .Where(r => r.OrganizationId == organizationId && r.ConnectorId == connectorId)
            .OrderByDescending(r => r.StartedAt)
            .Take(limit)
            .ToList();
        return Task.FromResult<IReadOnlyList<OdooSyncRun>>(result);
    }

    /// <summary>
    /// In-memory mirror of PostgresOdooSyncHistoryRepository's keyset page: same
    /// (started_at DESC, sync_run_id DESC) ordering, same "strictly after the cursor" semantics.
    /// Tie-break ordering here is plain <see cref="Guid"/> comparison, which is NOT guaranteed to
    /// agree with PostgreSQL's byte-order UUID comparison for two arbitrary GUIDs sharing a
    /// started_at — fixtures that exercise this fake must use distinct started_at values per row so
    /// that discrepancy can never affect a result. The real tie-break is proven separately against
    /// real PostgreSQL (see RealRlsHarnessTests).
    /// </summary>
    public Task<IReadOnlyList<OdooSyncRun>> GetHistoryPageAsync(
        string organizationId, Guid connectorId, int fetchLimit,
        DateTimeOffset? cursorStartedAt, Guid? cursorSyncRunId,
        CancellationToken ct = default)
    {
        IEnumerable<OdooSyncRun> query = _runs.Values
            .Where(r => r.OrganizationId == organizationId && r.ConnectorId == connectorId);

        if (cursorStartedAt.HasValue && cursorSyncRunId.HasValue)
        {
            query = query.Where(r =>
                r.StartedAt < cursorStartedAt.Value ||
                (r.StartedAt == cursorStartedAt.Value
                    && r.SyncRunId.CompareTo(cursorSyncRunId.Value) < 0));
        }

        var result = query
            .OrderByDescending(r => r.StartedAt)
            .ThenByDescending(r => r.SyncRunId)
            .Take(fetchLimit)
            .ToList();

        return Task.FromResult<IReadOnlyList<OdooSyncRun>>(result);
    }

    /// <summary>Directly inserts a fully-formed run, for tests that need explicit control over
    /// SyncRunId/StartedAt/Status (StartRunAsync assigns these itself and cannot express that).</summary>
    public void SeedRun(OdooSyncRun run) => _runs[run.SyncRunId] = run;

    // ── Multi-model sync support ──────────────────────────────────────────────

    private readonly Dictionary<(string, Guid, string), DateTimeOffset> _modelSyncTimes = new();
    public  readonly List<OdooSyncRunModel> SavedModelRuns = new();

    public Task<DateTimeOffset?> GetLastSuccessfulModelSyncAtAsync(
        string organizationId, Guid connectorId, string modelName,
        CancellationToken ct = default)
    {
        var key = (organizationId, connectorId, modelName);
        return Task.FromResult(
            _modelSyncTimes.TryGetValue(key, out var t) ? (DateTimeOffset?)t : null);
    }

    public Task SaveModelRunsAsync(
        IReadOnlyList<OdooSyncRunModel> modelRuns, CancellationToken ct = default)
    {
        SavedModelRuns.AddRange(modelRuns);
        foreach (var run in modelRuns)
        {
            if (run.Status is "success" or "partial_success")
                _modelSyncTimes[(run.OrganizationId, run.ConnectorId, run.ModelName)] =
                    run.FinishedAt ?? run.StartedAt;
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<Guid, (int RecordsFetchedToday, int DuplicatesSkippedToday)>> GetTodaySyncTotalsGroupedAsync(
        string organizationId, CancellationToken ct = default)
    {
        var todayUtc = DateTimeOffset.UtcNow.Date;
        var result = _runs.Values
            .Where(r => r.OrganizationId == organizationId && r.StartedAt.UtcDateTime.Date >= todayUtc)
            .GroupBy(r => r.ConnectorId)
            .ToDictionary(
                g => g.Key,
                g => (RecordsFetchedToday: g.Sum(r => r.RecordsFetched),
                      DuplicatesSkippedToday: g.Sum(r => r.DuplicatesSkipped)));
        return Task.FromResult<IReadOnlyDictionary<Guid, (int, int)>>(result);
    }

    public Task<int> ClearSyncStateForModelsAsync(
        string organizationId, Guid connectorId,
        IReadOnlyList<string> modelNames,
        CancellationToken ct = default)
    {
        var modelSet = new HashSet<string>(modelNames, StringComparer.Ordinal);

        // Remove matching idempotency keys
        var keysToRemove = new List<string>();
        foreach (var (key, _) in _claimedKeys)
        {
            // In-memory: we can't filter by model since we only store the key hash.
            // For test purposes, clear all keys when reset_sync_state is used.
            keysToRemove.Add(key);
        }
        lock (_claimedKeys)
        {
            foreach (var k in keysToRemove)
                _claimedKeys.Remove(k);
        }

        // Remove model sync times
        var timeKeysToRemove = _modelSyncTimes.Keys
            .Where(k => k.Item1 == organizationId && k.Item2 == connectorId &&
                        modelSet.Contains(k.Item3))
            .ToList();
        foreach (var k in timeKeysToRemove)
            _modelSyncTimes.Remove(k);

        return Task.FromResult(keysToRemove.Count);
    }

    // ── Test helpers ──────────────────────────────────────────────────────────

    public int RunCount => _runs.Count;

    public int ClaimedKeyCount(string status = "dispatched")
    {
        lock (_claimedKeys)
            return _claimedKeys.Values.Count(s => s == status);
    }

    public string? GetKeyStatus(string idempotencyKey)
    {
        lock (_claimedKeys)
            return _claimedKeys.TryGetValue(idempotencyKey, out var s) ? s : null;
    }
}
