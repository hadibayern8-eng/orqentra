using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory implementation of IOdooSyncHistoryRepository for unit tests.
/// State persists across calls to the same instance (required for repeated-sync
/// deduplication tests).
///
/// MIRRORS THE O1a OWNERSHIP CONTRACT, NOT THE DATABASE. Claims carry a random token and a lease measured
/// on <see cref="Clock"/>; marks are fenced on the token; model state carries a version that every
/// mutation increments; reset writes a tombstone. It exists so executor- and orchestrator-level tests can
/// observe ownership behaviour. The statements themselves — atomicity, row locks, RLS — are proven only
/// against real PostgreSQL, never here.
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
        LastFinishRunToken = ct;
        OnFinishRun?.Invoke(syncRunId, status, errorMessage);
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

    // ── Token-fenced claims (O1a) ─────────────────────────────────────────────

    private sealed class ClaimRow
    {
        public required string OrganizationId { get; init; }
        public required Guid ConnectorId { get; init; }
        public required string RecordModel { get; init; }
        public string Status { get; set; } = "claimed";
        public Guid? Token { get; set; }
        public DateTimeOffset ClaimedAt { get; set; }
    }

    private readonly Dictionary<string, ClaimRow> _claims = new(StringComparer.Ordinal);

    /// <summary>The lease clock. Tests advance it to make a claim stale without waiting.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>Invoked after every acquisition attempt (inside the gate) — a deterministic hook for race tests.</summary>
    public Action<string, OdooClaimAcquisition>? AfterClaimAttempt { get; set; }

    /// <summary>The token the most recent FinishRunAsync received — proves cleanup uses a fresh one.</summary>
    public CancellationToken LastFinishRunToken { get; private set; }

    /// <summary>Invoked at the start of every FinishRunAsync with (runId, status, error); may throw.</summary>
    public Action<Guid, string, string?>? OnFinishRun { get; set; }

    /// <summary>Every acquisition attempt, in order, for tests that assert what was attempted.</summary>
    public List<(string Key, Guid CandidateToken, OdooClaimAcquisitionStatus Outcome)> ClaimAttempts { get; } = [];

    /// <summary>Every fenced mark, in order, with whether it matched the owner.</summary>
    public List<(string Key, Guid Token, string Transition, bool Matched)> Marks { get; } = [];

    /// <summary>
    /// When false, marks ignore an already-cancelled token instead of throwing. Lets a test prove the caller's
    /// own cancellation handling rather than leaning on the store refusing a cancelled token.
    /// </summary>
    public bool MarksHonorCancellation { get; set; } = true;

    /// <inheritdoc />
    public Task<OdooClaimAcquisition> AcquireSyncedRecordClaimAsync(
        string organizationId, Guid connectorId, string recordModel,
        string recordId, string idempotencyKey,
        Guid candidateClaimToken, TimeSpan lease,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (candidateClaimToken == Guid.Empty) throw new ArgumentException("empty token");
        if (lease <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lease));

        lock (_claims)
        {
            var now = Clock();
            OdooClaimAcquisition outcome;

            if (!_claims.TryGetValue(idempotencyKey, out var row))
            {
                _claims[idempotencyKey] = new ClaimRow
                {
                    OrganizationId = organizationId, ConnectorId = connectorId, RecordModel = recordModel,
                    Status = "claimed", Token = candidateClaimToken, ClaimedAt = now,
                };
                outcome = OdooClaimAcquisition.Acquired(candidateClaimToken);
            }
            else if (row.Status == "failed" || (row.Status == "claimed" && row.ClaimedAt < now - lease))
            {
                row.Status = "claimed";
                row.Token = candidateClaimToken;
                row.ClaimedAt = now;
                outcome = OdooClaimAcquisition.Acquired(candidateClaimToken);
            }
            else
            {
                outcome = row.Status == "dispatched"
                    ? OdooClaimAcquisition.AlreadyDispatched()
                    : OdooClaimAcquisition.InFlight();
            }

            ClaimAttempts.Add((idempotencyKey, candidateClaimToken, outcome.Status));
            AfterClaimAttempt?.Invoke(idempotencyKey, outcome);
            return Task.FromResult(outcome);
        }
    }

    /// <inheritdoc />
    public Task<bool> MarkDispatchedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default)
        => Task.FromResult(FencedTransition(organizationId, connectorId, idempotencyKey, claimToken, "dispatched", ct));

    /// <inheritdoc />
    public Task<bool> MarkDispatchFailedAsync(
        string organizationId, Guid connectorId, string idempotencyKey, Guid claimToken,
        CancellationToken ct = default)
        => Task.FromResult(FencedTransition(organizationId, connectorId, idempotencyKey, claimToken, "failed", ct));

    private bool FencedTransition(
        string organizationId, Guid connectorId, string key, Guid token, string transition, CancellationToken ct)
    {
        if (MarksHonorCancellation)
            ct.ThrowIfCancellationRequested();
        lock (_claims)
        {
            var matched = _claims.TryGetValue(key, out var row)
                          && row.OrganizationId == organizationId
                          && row.ConnectorId == connectorId
                          && row.Status == "claimed"
                          && row.Token == token;
            if (matched)
            {
                row!.Status = transition;
                row.Token = null;
            }

            Marks.Add((key, token, transition, matched));
            return matched;
        }
    }

    /// <inheritdoc />
    public Task<OdooClaimState> GetSyncedRecordClaimStateAsync(
        string organizationId, Guid connectorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        lock (_claims)
        {
            if (!_claims.TryGetValue(idempotencyKey, out var row)
                || row.OrganizationId != organizationId || row.ConnectorId != connectorId)
                return Task.FromResult(OdooClaimState.Absent);

            return Task.FromResult(row.Status switch
            {
                "dispatched" => OdooClaimState.Dispatched,
                "failed"     => OdooClaimState.Failed,
                _            => OdooClaimState.Claimed,
            });
        }
    }

    /// <summary>Seeds a claim row directly, for ownership tests (including legacy NULL-token claims).</summary>
    public void SeedClaim(
        string idempotencyKey, string organizationId, Guid connectorId, string recordModel,
        string status, Guid? token, DateTimeOffset claimedAt)
    {
        lock (_claims)
        {
            _claims[idempotencyKey] = new ClaimRow
            {
                OrganizationId = organizationId, ConnectorId = connectorId, RecordModel = recordModel,
                Status = status, Token = token, ClaimedAt = claimedAt,
            };
        }
    }

    /// <summary>The current token of a claim row (null when absent or unowned).</summary>
    public Guid? GetClaimToken(string idempotencyKey)
    {
        lock (_claims)
            return _claims.TryGetValue(idempotencyKey, out var row) ? row.Token : null;
    }

    // ── History ───────────────────────────────────────────────────────────────
    // GetRecentRunsAsync retired with the production contract member (C+1). Tests observe history
    // through GetHistoryPageAsync, the same read the generic history route uses.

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

    private readonly Dictionary<(string, Guid, string), OdooModelSyncState> _modelStates = new();
    public  readonly List<OdooSyncRunModel> SavedModelRuns = new();

    /// <summary>State writes that lost their version check.</summary>
    public int StateContentionCount { get; private set; }

    /// <summary>One run's completion state write: written (with the new version), contention, or skipped because ownership was lost.</summary>
    public sealed record CompletionRecord(Guid RunId, string Model, string Outcome, long? Version);

    /// <summary>Every completion state decision SaveModelRunsAsync made, in order.</summary>
    public List<CompletionRecord> CompletionWrites { get; } = [];

    public Task<DateTimeOffset?> GetLastSuccessfulModelSyncAtAsync(
        string organizationId, Guid connectorId, string modelName,
        CancellationToken ct = default)
    {
        lock (_modelStates)
        {
            // Same rule as the SQL: only a 'success' row is an incremental starting point.
            return Task.FromResult(
                _modelStates.TryGetValue((organizationId, connectorId, modelName), out var st) && st.Status == "success"
                    ? st.LastSuccessfulSyncAt
                    : null);
        }
    }

    public Task SaveModelRunsAsync(
        IReadOnlyList<OdooSyncRunModel> modelRuns, CancellationToken ct = default)
    {
        SavedModelRuns.AddRange(modelRuns);
        foreach (var run in modelRuns)
        {
            if (run.Status is not ("success" or "partial_success"))
                continue;

            // Same rule as the SQL repository: a run that does not own a generation writes history only, and the
            // row is never read to reacquire one.
            if (run.StateOwnership is not { Owned: true } owned)
            {
                CompletionWrites.Add(new CompletionRecord(run.SyncRunId, run.ModelName, "skipped_ownership_lost", null));
                continue;
            }

            lock (_modelStates)
            {
                var write = new OdooModelStateWrite(
                    run.FinishedAt ?? run.StartedAt, owned.LastSeenWriteDate, run.SyncRunId, run.Status);

                var written = owned.Version is { } version
                    ? AdvanceState(run.OrganizationId, run.ConnectorId, run.ModelName, version, write)
                    : InsertState(run.OrganizationId, run.ConnectorId, run.ModelName, write);
                if (written is null) StateContentionCount++;
                CompletionWrites.Add(new CompletionRecord(
                    run.SyncRunId, run.ModelName, written is null ? "contention" : "written", written));
            }
        }
        return Task.CompletedTask;
    }

    public Task<OdooModelSyncState?> GetModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName, CancellationToken ct = default)
    {
        lock (_modelStates)
            return Task.FromResult(
                _modelStates.TryGetValue((organizationId, connectorId, modelName), out var st) ? st : null);
    }

    public Task<long?> TryInsertModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName, OdooModelStateWrite write,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        BeforeStateWrite?.Invoke(modelName);
        lock (_modelStates)
        {
            var result = InsertState(organizationId, connectorId, modelName, write);
            StateWrites.Add(new StateWriteRecord("insert", organizationId, modelName, null, write.LastSeenWriteDate, result));
            return Task.FromResult(result);
        }
    }

    public Task<long?> TryAdvanceModelSyncStateAsync(
        string organizationId, Guid connectorId, string modelName, long expectedVersion,
        OdooModelStateWrite write, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        BeforeStateWrite?.Invoke(modelName);
        lock (_modelStates)
        {
            var result = AdvanceState(organizationId, connectorId, modelName, expectedVersion, write);
            StateWrites.Add(new StateWriteRecord("advance", organizationId, modelName, expectedVersion, write.LastSeenWriteDate, result));
            return Task.FromResult(result);
        }
    }

    /// <summary>One direct model-state write (the primitives Sync uses for its watermark), with its outcome.</summary>
    public sealed record StateWriteRecord(
        string Kind, string OrganizationId, string Model, long? ExpectedVersion, string? LastSeenWriteDate, long? Result);

    /// <summary>Every call to the insert/advance primitives, in order. SaveModelRunsAsync is not recorded here.</summary>
    public List<StateWriteRecord> StateWrites { get; } = [];

    /// <summary>Invoked with the model name just before a primitive state write is evaluated — a race hook.</summary>
    public Action<string>? BeforeStateWrite { get; set; }

    /// <summary>Seeds a model-state row directly, including legacy and malformed cursor values.</summary>
    public void SeedModelState(
        string organizationId, Guid connectorId, string modelName,
        DateTimeOffset? lastSuccessfulSyncAt, string? lastSeenWriteDate, string status = "success", long version = 1)
    {
        lock (_modelStates)
            _modelStates[(organizationId, connectorId, modelName)] = new OdooModelSyncState(
                organizationId, connectorId, modelName, lastSuccessfulSyncAt, lastSeenWriteDate,
                null, status, DateTimeOffset.UtcNow, version);
    }

    private long? InsertState(string org, Guid connectorId, string model, OdooModelStateWrite write)
    {
        var key = (org, connectorId, model);
        if (_modelStates.ContainsKey(key)) return null;
        _modelStates[key] = new OdooModelSyncState(
            org, connectorId, model, write.LastSuccessfulSyncAt, write.LastSeenWriteDate,
            write.LastRunId, write.Status, DateTimeOffset.UtcNow, 1);
        return 1;
    }

    private long? AdvanceState(string org, Guid connectorId, string model, long expected, OdooModelStateWrite write)
    {
        var key = (org, connectorId, model);
        if (!_modelStates.TryGetValue(key, out var st) || st.Version != expected) return null;
        _modelStates[key] = st with
        {
            LastSuccessfulSyncAt = write.LastSuccessfulSyncAt,
            LastSeenWriteDate = write.LastSeenWriteDate,
            LastRunId = write.LastRunId,
            Status = write.Status,
            UpdatedAt = DateTimeOffset.UtcNow,
            Version = st.Version + 1,
        };
        return st.Version + 1;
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
        int deleted;

        lock (_claims)
        {
            var doomed = _claims
                .Where(kv => kv.Value.OrganizationId == organizationId
                             && kv.Value.ConnectorId == connectorId
                             && modelSet.Contains(kv.Value.RecordModel))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var k in doomed) _claims.Remove(k);
            deleted = doomed.Count;
        }

        // The reset tombstone: never a delete, always a version step.
        lock (_modelStates)
        {
            foreach (var model in modelSet)
            {
                var key = (organizationId, connectorId, model);
                _modelStates[key] = _modelStates.TryGetValue(key, out var st)
                    ? st with
                    {
                        LastSuccessfulSyncAt = null, LastSeenWriteDate = null, LastRunId = null,
                        Status = OdooModelStateStatus.Reset, UpdatedAt = DateTimeOffset.UtcNow,
                        Version = st.Version + 1,
                    }
                    : new OdooModelSyncState(
                        organizationId, connectorId, model, null, null, null,
                        OdooModelStateStatus.Reset, DateTimeOffset.UtcNow, 1);
            }
        }

        return Task.FromResult(deleted);
    }

    // ── Test helpers ──────────────────────────────────────────────────────────

    public int RunCount => _runs.Count;

    public int ClaimedKeyCount(string status = "dispatched")
    {
        lock (_claims)
            return _claims.Values.Count(r => r.Status == status);
    }

    public string? GetKeyStatus(string idempotencyKey)
    {
        lock (_claims)
            return _claims.TryGetValue(idempotencyKey, out var r) ? r.Status : null;
    }
}
