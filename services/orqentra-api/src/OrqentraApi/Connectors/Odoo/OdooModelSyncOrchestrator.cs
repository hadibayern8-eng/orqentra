using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Orchestrates the multi-model sync loop.
/// Reads the tenant's latest discovery snapshot to determine which models to sync,
/// iterates each model with its adapter, and dispatches events to the ingest API.
/// Falls back to sale.order-only sync when no discovery exists.
/// </summary>
public sealed class OdooModelSyncOrchestrator(
    IOdooSyncHistoryRepository historyRepository,
    IOdooDiscoveryRepository   discoveryRepository,
    IHttpClientFactory         httpClientFactory,
    IConfiguration             configuration,
    ILogger<OdooModelSyncOrchestrator> logger)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // ── Entry point ───────────────────────────────────────────────────────────

    /// <summary>
    /// Runs discovery-driven multi-model sync for one connector.
    /// Returns per-model results and aggregate counters.
    /// Never throws — all model-level errors are captured in results.
    /// </summary>
    public async Task<MultiModelSyncOutcome> RunAsync(
        Guid syncRunId,
        Guid connectorId,
        string organizationId,
        IOdooApiClient apiClient,
        int uid,
        string apiKey,
        string db,
        string? connectorTimezone,
        string? dateFormat,
        string ingestBaseUrl,
        CancellationToken ct)
    {
        var snapshot = await discoveryRepository.GetLatestSnapshotAsync(
            organizationId, connectorId, ct);

        // Determine which models to sync
        List<string> targetModels;
        List<string> warnings = [];
        bool fallbackMode;

        if (snapshot is null || snapshot.Status == "failed")
        {
            targetModels  = ["sale.order"];
            fallbackMode  = true;
            warnings.Add(
                "No discovery snapshot found. Falling back to sale.order only. " +
                "Run discovery to enable multi-model sync.");
        }
        else
        {
            targetModels = BuildTargetModels(snapshot);
            fallbackMode = false;
        }

        var modelResults   = new List<OdooModelSyncResult>();
        var skippedModels  = new List<OdooSkippedModelResult>();
        var syncRunModels  = new List<OdooSyncRunModel>();
        var httpClient     = httpClientFactory.CreateClient("ingest");

        var totalFetched    = 0;
        var totalDispatched = 0;
        var totalSkipped    = 0;
        var totalFailed     = 0;

        foreach (var modelName in targetModels)
        {
            // CALLER CANCELLATION PROPAGATES. The Odoo API clients convert their own exceptions into
            // failed results, so without this check a cancelled run would race through every remaining
            // model recording each as a source failure.
            ct.ThrowIfCancellationRequested();

            if (!OdooAdapterRegistry.TryGet(modelName, out var adapter))
            {
                skippedModels.Add(new OdooSkippedModelResult(modelName, SkipReason.NoAdapter));
                continue;
            }

            // Tenant-safe: get model-specific available fields from THIS tenant's snapshot
            var availableFields = GetAvailableFieldsForModel(snapshot, modelName);

            var modelStarted = DateTimeOffset.UtcNow;
            var modelRun = await RunModelAsync(
                syncRunId, connectorId, organizationId,
                apiClient, uid, apiKey, db,
                adapter, availableFields,
                connectorTimezone, dateFormat,
                ingestBaseUrl, httpClient, ct);

            syncRunModels.Add(modelRun with { StartedAt = modelStarted, FinishedAt = DateTimeOffset.UtcNow });

            if (modelRun.Status == "skipped")
            {
                skippedModels.Add(new OdooSkippedModelResult(modelName, modelRun.SkippedReason ?? SkipReason.NoAdapter));
                continue;
            }

            modelResults.Add(new OdooModelSyncResult(
                Model:             modelName,
                RecordsFetched:    modelRun.RecordsFetched,
                EventsDispatched:  modelRun.EventsDispatched,
                DuplicatesSkipped: modelRun.DuplicatesSkipped,
                FailedRecords:     modelRun.FailedRecords,
                Status:            modelRun.Status));

            totalFetched    += modelRun.RecordsFetched;
            totalDispatched += modelRun.EventsDispatched;
            totalSkipped    += modelRun.DuplicatesSkipped;
            // A "failed" model with 0 failed records means the fetch itself failed.
            // Count it as 1 failure so the top-level status is never "success" when a model failed.
            totalFailed += modelRun.Status == "failed" && modelRun.FailedRecords == 0
                ? 1 : modelRun.FailedRecords;
        }

        // Persist per-model run details
        try
        {
            await historyRepository.SaveModelRunsAsync(syncRunModels, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Failed to persist model run details connector_id={ConnectorId}: {Error}",
                connectorId, ex.Message);
        }

        return new MultiModelSyncOutcome(
            TotalFetched:    totalFetched,
            TotalDispatched: totalDispatched,
            TotalSkipped:    totalSkipped,
            TotalFailed:     totalFailed,
            Models:          modelResults,
            SkippedModels:   skippedModels,
            Warnings:        warnings,
            FallbackMode:    fallbackMode);
    }

    // ── Per-model sync ────────────────────────────────────────────────────────

    private async Task<OdooSyncRunModel> RunModelAsync(
        Guid syncRunId, Guid connectorId, string organizationId,
        IOdooApiClient apiClient, int uid, string apiKey, string db,
        IOdooModelSyncAdapter adapter, IReadOnlySet<string> availableFields,
        string? connectorTimezone, string? dateFormat,
        string ingestBaseUrl, HttpClient httpClient,
        CancellationToken ct)
    {
        var modelName = adapter.ModelName;
        var started   = DateTimeOffset.UtcNow;

        // Determine incremental sync boundary for this model
        DateTimeOffset? since = null;
        if (adapter.SupportsIncrementalSync)
        {
            try
            {
                since = await historyRepository.GetLastSuccessfulModelSyncAtAsync(
                    organizationId, connectorId, modelName, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Could not read last sync time for model={Model} connector_id={ConnectorId}: {Error}",
                    modelName, connectorId, ex.Message);
            }
        }

        var domain     = adapter.BuildSearchDomain(since);
        var fieldList  = adapter.BuildFieldList(availableFields);

        OdooFetchRecordsResult fetchResult;
        try
        {
            fetchResult = await apiClient.FetchRecordsAsync(
                db, uid, apiKey, modelName, domain, fieldList, limit: 100, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Fetch threw for model={Model} connector_id={ConnectorId}: {Error}",
                modelName, connectorId, ex.Message);
            return new OdooSyncRunModel(
                SyncRunId: syncRunId, OrganizationId: organizationId,
                ConnectorId: connectorId, ModelName: modelName,
                Status: "failed", RecordsFetched: 0, EventsDispatched: 0,
                DuplicatesSkipped: 0, FailedRecords: 0, SkippedReason: null,
                StartedAt: started, FinishedAt: DateTimeOffset.UtcNow,
                Error: ex.Message);
        }

        // A client that swallowed a cancellation reports it as a failed fetch; it is not one.
        ct.ThrowIfCancellationRequested();

        if (!fetchResult.Success)
        {
            logger.LogWarning(
                "Fetch failed model={Model} connector_id={ConnectorId}: {Error}",
                modelName, connectorId, fetchResult.Error);
            return new OdooSyncRunModel(
                SyncRunId: syncRunId, OrganizationId: organizationId,
                ConnectorId: connectorId, ModelName: modelName,
                Status: "failed", RecordsFetched: fetchResult.Records.Count,
                EventsDispatched: 0, DuplicatesSkipped: 0, FailedRecords: 0,
                SkippedReason: null,
                StartedAt: started, FinishedAt: DateTimeOffset.UtcNow,
                Error: fetchResult.Error);
        }

        var dispatched  = 0;
        var dupSkipped  = 0;
        var failedRecs  = 0;

        foreach (var record in fetchResult.Records)
        {
            AdapterEvent? mapped = null;
            try
            {
                mapped = adapter.MapRecord(
                    record, connectorId.ToString(), organizationId,
                    connectorTimezone, dateFormat);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "MapRecord threw model={Model} connector_id={ConnectorId}: {Error}",
                    modelName, connectorId, ex.Message);
                failedRecs++;
                continue;
            }

            if (mapped is null)
            {
                failedRecs++;
                continue;
            }

            var key = ComputeIdempotencyKey(
                organizationId, connectorId.ToString(),
                modelName, mapped.RecordId, mapped.EventType, mapped.WriteDate);

            ct.ThrowIfCancellationRequested();

            // ── OWNERSHIP (O1a) ──────────────────────────────────────────────
            // A FRESH token for every attempt. Only the token the database committed may mark the row, so a
            // worker that stalls past the lease and resumes can never overwrite whoever reclaimed it.
            OdooClaimAcquisition claim;
            try
            {
                claim = await historyRepository.AcquireSyncedRecordClaimAsync(
                    organizationId, connectorId, modelName, mapped.RecordId, key,
                    Guid.NewGuid(), OdooClaimLease.Duration, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Claim failed model={Model} record={RecordId}: {Error}",
                    modelName, mapped.RecordId, ex.Message);
                failedRecs++;
                continue;
            }

            // Not acquired: already dispatched, or held by another live owner. Both are counted as they were
            // before O1a; neither is dispatched here.
            if (!claim.IsAcquired)
            {
                dupSkipped++;
                continue;
            }

            var claimToken = claim.ClaimToken!.Value;

            // CANCELLED BEFORE THE DISPATCH STARTED: nothing was sent, so the owned claim is released with a
            // fresh bounded cleanup token and the cancellation propagates.
            if (ct.IsCancellationRequested)
            {
                await ReleaseUnstartedClaimAsync(organizationId, connectorId, key, claimToken, modelName);
                ct.ThrowIfCancellationRequested();
            }

            HttpResponseMessage response;
            try
            {
                var json = JsonSerializer.Serialize(mapped.Payload, JsonOpts);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                response = await httpClient.PostAsync($"{ingestBaseUrl}/v1/events", content, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // CANCELLED DURING THE DISPATCH: delivery is ambiguous, so the claim is deliberately left
                // claimed for lease recovery rather than falsely marked failed.
                throw;
            }
            catch (Exception ex)
            {
                // A transport failure or the client's own timeout (not the caller's cancellation).
                failedRecs++;
                logger.LogError(
                    "Dispatch threw model={Model} record={RecordId}: {Error}",
                    modelName, mapped.RecordId, ex.Message);
                await MarkFailedOrReportLossAsync(organizationId, connectorId, key, claimToken, modelName, mapped.RecordId, ct);
                continue;
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                {
                    bool marked;
                    try
                    {
                        marked = await historyRepository.MarkDispatchedAsync(
                            organizationId, connectorId, key, claimToken, ct);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        // The mark itself failed (a database error). Counted as a failed record, exactly as
                        // before O1a — but the claim is NOT marked failed on a guess: it stays owned and the
                        // lease recovers it, so nothing is overwritten.
                        failedRecs++;
                        logger.LogError(
                            "Marking dispatched failed model={Model} record={RecordId}: {Error}",
                            modelName, mapped.RecordId, ex.Message);
                        continue;
                    }

                    dispatched++;
                    if (!marked)
                        await ReportLostOwnershipAsync(organizationId, connectorId, key, modelName, mapped.RecordId, ct);
                }
                else
                {
                    failedRecs++;
                    logger.LogWarning(
                        "Ingest rejected model={Model} record={RecordId}: HTTP {Status}",
                        modelName, mapped.RecordId, (int)response.StatusCode);
                    await MarkFailedOrReportLossAsync(organizationId, connectorId, key, claimToken, modelName, mapped.RecordId, ct);
                }
            }
        }

        var status = failedRecs == 0 && fetchResult.Records.Count > 0
                   ? "success"
                   : failedRecs > 0 && dispatched > 0
                   ? "partial_success"
                   : failedRecs > 0
                   ? "failed"
                   : "success"; // 0 records fetched = up to date

        return new OdooSyncRunModel(
            SyncRunId: syncRunId, OrganizationId: organizationId,
            ConnectorId: connectorId, ModelName: modelName,
            Status: status,
            RecordsFetched:    fetchResult.Records.Count,
            EventsDispatched:  dispatched,
            DuplicatesSkipped: dupSkipped,
            FailedRecords:     failedRecs,
            SkippedReason:     null,
            StartedAt: started, FinishedAt: DateTimeOffset.UtcNow,
            Error: null);
    }

    // ── Claim ownership helpers (O1a) ─────────────────────────────────────────

    /// <summary>How long a claim release may take once the caller has already cancelled.</summary>
    private static readonly TimeSpan CleanupBudget = TimeSpan.FromSeconds(10);

    private async Task MarkFailedOrReportLossAsync(
        string organizationId, Guid connectorId, string key, Guid claimToken,
        string modelName, string recordId, CancellationToken ct)
    {
        bool marked;
        try
        {
            marked = await historyRepository.MarkDispatchFailedAsync(
                organizationId, connectorId, key, claimToken, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Left owned; the lease recovers it. The record is already counted as failed.
            logger.LogWarning(
                "Marking failed did not complete model={Model} record={RecordId}: {Error}",
                modelName, recordId, ex.Message);
            return;
        }

        if (!marked)
            await ReportLostOwnershipAsync(organizationId, connectorId, key, modelName, recordId, ct);
    }

    /// <summary>
    /// A fenced mark affected zero rows: this worker no longer owns the claim. It re-reads the row only to
    /// say WHY, and never writes. Dispatched means somebody finished it; anything else means it is not
    /// this worker's and not finished. Duplicate delivery is possible and acceptable; a stale overwrite is
    /// not, and cannot happen.
    /// </summary>
    private async Task ReportLostOwnershipAsync(
        string organizationId, Guid connectorId, string key, string modelName, string recordId,
        CancellationToken ct)
    {
        OdooClaimState state;
        try
        {
            state = await historyRepository.GetSyncedRecordClaimStateAsync(organizationId, connectorId, key, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Odoo claim ownership lost and its current state could not be read model={Model} " +
                "connector_id={ConnectorId}: {Error}", modelName, connectorId, ex.Message);
            return;
        }

        logger.LogWarning(
            "Odoo claim ownership lost before the mark — nothing was overwritten current_state={State} " +
            "model={Model} record={RecordId} connector_id={ConnectorId}",
            state, modelName, recordId, connectorId);
    }

    /// <summary>
    /// Releases a claim whose dispatch definitely never started, after the caller cancelled. Uses a FRESH
    /// bounded token — the caller's is already cancelled and an unbounded one could hang shutdown. A
    /// failure here is swallowed: the lease recovers the claim, and the caller's cancellation stays the
    /// primary outcome.
    /// </summary>
    private async Task ReleaseUnstartedClaimAsync(
        string organizationId, Guid connectorId, string key, Guid claimToken, string modelName)
    {
        using var cleanup = new CancellationTokenSource(CleanupBudget);
        try
        {
            await historyRepository.MarkDispatchFailedAsync(
                organizationId, connectorId, key, claimToken, cleanup.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Could not release an unstarted Odoo claim after cancellation; the lease will recover it " +
                "model={Model} connector_id={ConnectorId}: {Error}",
                modelName, connectorId, ex.GetType().Name);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static List<string> BuildTargetModels(OdooDiscoverySnapshot snapshot)
    {
        var models = new List<string>();
        foreach (var domain in snapshot.SyncPlan.Domains)
        {
            foreach (var m in domain.Models)
            {
                if (m.SyncEnabledRecommended && m.Accessible)
                    models.Add(m.Model);
            }
        }
        return models;
    }

    private static IReadOnlySet<string> GetAvailableFieldsForModel(
        OdooDiscoverySnapshot? snapshot, string modelName)
    {
        if (snapshot is null) return new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in snapshot.SyncPlan.Domains)
        {
            foreach (var m in domain.Models)
            {
                if (m.Model == modelName)
                    return new HashSet<string>(m.AvailableFields, StringComparer.Ordinal);
            }
        }
        return new HashSet<string>(StringComparer.Ordinal);
    }

    private static string ComputeIdempotencyKey(
        string organizationId, string connectorId,
        string modelName, string recordId, string eventType, string writeDate)
    {
        // Model name is included to prevent ID collisions across models
        var input = $"{organizationId}:{connectorId}:odoo:{modelName}:{recordId}:{eventType}:{writeDate}";
        var hash  = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>Result returned by OdooModelSyncOrchestrator.RunAsync.</summary>
public sealed record MultiModelSyncOutcome(
    int                              TotalFetched,
    int                              TotalDispatched,
    int                              TotalSkipped,
    int                              TotalFailed,
    IReadOnlyList<OdooModelSyncResult>   Models,
    IReadOnlyList<OdooSkippedModelResult> SkippedModels,
    IReadOnlyList<string>            Warnings,
    bool                             FallbackMode);
