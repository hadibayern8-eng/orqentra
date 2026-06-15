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
        catch (Exception ex)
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
            catch (Exception ex)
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
        catch (Exception ex)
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

            bool claimed;
            try
            {
                claimed = await historyRepository.TryClaimSyncedRecordAsync(
                    organizationId, connectorId, modelName, mapped.RecordId, key, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Claim failed model={Model} record={RecordId}: {Error}",
                    modelName, mapped.RecordId, ex.Message);
                failedRecs++;
                continue;
            }

            if (!claimed)
            {
                dupSkipped++;
                continue;
            }

            try
            {
                var json = JsonSerializer.Serialize(mapped.Payload, JsonOpts);
                using var content  = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await httpClient.PostAsync(
                    $"{ingestBaseUrl}/v1/events", content, ct);

                if (response.IsSuccessStatusCode)
                {
                    await historyRepository.MarkDispatchedAsync(organizationId, key, ct);
                    dispatched++;
                }
                else
                {
                    await historyRepository.MarkDispatchFailedAsync(organizationId, key, ct);
                    failedRecs++;
                    logger.LogWarning(
                        "Ingest rejected model={Model} record={RecordId}: HTTP {Status}",
                        modelName, mapped.RecordId, (int)response.StatusCode);
                }
            }
            catch (Exception ex)
            {
                await historyRepository.MarkDispatchFailedAsync(organizationId, key, ct);
                failedRecs++;
                logger.LogError(
                    "Dispatch threw model={Model} record={RecordId}: {Error}",
                    modelName, mapped.RecordId, ex.Message);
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
