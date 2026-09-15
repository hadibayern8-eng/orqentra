using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Events;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// THE Odoo source implementation of backfill — the THIRD and final production
/// <see cref="IConnectorOperationExecutor{TConfiguration, TRequest, TResult}"/>, after
/// <see cref="OdooDiscoveryExecutor"/> and <see cref="OdooSyncExecutor"/>.
///
/// IT DECIDES NOTHING ABOUT ELIGIBILITY. It is reached only after
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> has satisfied the generic
/// operational invariant and <see cref="ConnectorOperationOrchestrator{TConfiguration, TRequest, TResult}"/>
/// has proved this executor's <see cref="SourceSystem"/> against the PERSISTED one from that same
/// ownership row. It holds no configuration repository, no connector repository, no eligibility service,
/// no runtime-configuration builder and no source-specific execution resolver.
///
/// THIS IS THE SLICE THAT CLOSES THE LAST GAP, AND THE GAP WAS reset_sync_state. That mode used to
/// return from the service BEFORE the only eligibility call existed, so a connector awaiting secret
/// recovery, holding an unverified epoch, or storing an unsupported schema version could still have its
/// durable dedup state DELETED. Every mode now arrives here, which means every mode passed the gate —
/// the property is structural rather than a branch someone has to remember.
///
/// ELIGIBILITY DOES NOT IMPLY A NETWORK CALL. The reset branch receives the approved
/// <see cref="OdooRuntimeConfiguration"/> and legitimately never reads it: it touches Vault zero times,
/// the Odoo network zero times and ingest zero times. Being admitted is permission to act, not an
/// obligation to dial out.
///
/// NO <c>ConnectorRecord</c>, AND NO DISCOVERY REPOSITORY. The connector row's only live use in the old
/// service was echoing back the id the caller already supplied, and the discovery snapshot's only use
/// was a per-model field set — which now arrives frozen on <see cref="OdooBackfillPlan"/>, resolved once
/// before the audit so the audited plan and the executed plan cannot disagree.
///
/// IT WRITES NO CONNECTOR HEALTH AND NO SYNC RUN ROW. Backfill never did. It contacts Odoo, but
/// recording a source-reachability observation here would let a historical replay move a connector's
/// live health, and inventing sync-run rows would bury real sync history under recovery operations.
/// <see cref="IOdooSyncHistoryRepository"/> is used ONLY for dedup claim/mark and for the reset clear.
/// </summary>
public sealed class OdooBackfillExecutor(
    ISecretStore secretStore,
    IOdooApiClientFactory apiClientFactory,
    IOdooSyncHistoryRepository syncHistoryRepository,
    IEventRepository eventRepository,
    IHttpClientFactory httpClientFactory,
    IConfiguration appConfiguration,
    ILogger<OdooBackfillExecutor> logger)
    : IConnectorOperationExecutor<OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The canonical persisted identity, compared ORDINALLY against the persisted <c>source_system</c>
    /// by the orchestrator before this executor is ever invoked.
    /// </summary>
    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    public async Task<OdooBackfillResult> ExecuteAsync(
        ConnectorExecutionContext context,
        OdooRuntimeConfiguration configuration,
        OdooBackfillExecution request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(request);

        var organizationId = context.OrganizationId;
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException(
                "An Odoo backfill requires an explicit ConnectorId on the execution context. An "
                + "organization may own several Odoo connector instances, so the instance must never "
                + "be inferred from the organization alone.",
                nameof(context));

        var startedAt = DateTimeOffset.UtcNow;

        // ── THE CLOSED MODE SWITCH ────────────────────────────────────────────
        // Exhaustive, and it throws rather than defaulting. A new generic mode must be handled here
        // deliberately; silently falling through to "rebuild" would run an unbounded republish for a
        // request nobody wrote code for.
        return request.Mode switch
        {
            ConnectorBackfillMode.ResetSyncState =>
                await ResetSyncStateAsync(organizationId, connectorId, request, startedAt, ct),

            ConnectorBackfillMode.RebuildMissing or ConnectorBackfillMode.ForceRepublish =>
                await RebuildEventsAsync(
                    organizationId, connectorId, configuration, request, startedAt, ct),

            _ => throw new ArgumentOutOfRangeException(
                nameof(request), request.Mode,
                "Unrecognised generic backfill mode. Backfill can clear durable dedup state and "
                + "republish unbounded volume, so an unmapped mode must never fall through to a "
                + "default behaviour."),
        };
    }

    // ── reset_sync_state ──────────────────────────────────────────────────────

    /// <summary>
    /// Clears this connector's dedup and per-model sync state for the frozen target models.
    ///
    /// NOW GATED. Reaching this method at all is the behaviour change: the caller passed the same
    /// generic operational invariant every other operation passes. An ineligible connector is refused
    /// by the orchestrator and never arrives, so no durable row is deleted for a connector the platform
    /// would not let run.
    ///
    /// NO VAULT, NO NETWORK, NO INGEST — and the approved configuration is deliberately unused.
    /// </summary>
    private async Task<OdooBackfillResult> ResetSyncStateAsync(
        string organizationId, Guid connectorId,
        OdooBackfillExecution request,
        DateTimeOffset startedAt, CancellationToken ct)
    {
        var targetModels = request.Plan.Models;

        var cleared = request.DryRun
            ? 0
            : await syncHistoryRepository.ClearSyncStateForModelsAsync(
                organizationId, connectorId, targetModels, ct);

        logger.LogInformation(
            "Odoo backfill reset_sync_state org={OrgId} connector={ConnectorId} " +
            "models={Models} cleared={Cleared} dry_run={DryRun}",
            organizationId, connectorId, string.Join(",", targetModels), cleared, request.DryRun);

        // The per-model shape is unchanged, INCLUDING the odd choice of reporting the cleared count
        // under EventsRepublished. It is on the wire today and a cutover is the wrong place to
        // renumber a field operators may already be reading.
        var modelResults = targetModels.Select(m => new OdooBackfillModelResult
        {
            Model             = m,
            RecordsScanned    = 0,
            EventsMissing     = 0,
            EventsRepublished = request.DryRun ? 0 : cleared,
            EventsAlreadyPresent = 0,
            FailedRecords     = 0,
            Status            = request.DryRun ? "dry_run" : "cleared",
        }).ToList();

        return new OdooBackfillResult
        {
            Mode                      = OdooBackfillModes.ToWire(request.Mode),
            DryRun                    = request.DryRun,
            Models                    = modelResults,
            TotalRecordsScanned       = 0,
            TotalEventsMissing        = 0,
            TotalEventsRepublished    = request.DryRun ? 0 : cleared,
            TotalEventsAlreadyPresent = 0,
            TotalFailedRecords        = 0,
            Status                    = request.DryRun ? "dry_run" : "success",
            StartedAt                 = startedAt,
            CompletedAt               = DateTimeOffset.UtcNow,
            Warnings                  = request.Plan.Warnings.ToList(),
        };
    }

    // ── rebuild_missing_events / force_republish ──────────────────────────────

    private async Task<OdooBackfillResult> RebuildEventsAsync(
        string organizationId, Guid connectorId,
        OdooRuntimeConfiguration runtime,
        OdooBackfillExecution request,
        DateTimeOffset startedAt, CancellationToken ct)
    {
        var mode      = OdooBackfillModes.ToWire(request.Mode);
        var reference = runtime.CredentialReference;
        var hasKey    = await secretStore.HasSecretAsync(reference, "api_key", ct);

        if (!hasKey)
        {
            logger.LogWarning(
                "Odoo backfill attempted without credentials org={OrgId} connector={ConnectorId}",
                organizationId, connectorId);
            throw new InvalidOperationException(
                "Odoo connector is not configured with credentials. " +
                "Configure the connector with a real API key before running backfill.");
        }

        var apiKey   = (await secretStore.GetSecretAsync(reference, "api_key", ct))!;
        var config   = RuntimeAsLegacyMap(runtime);
        var url      = runtime.Url;
        var db       = runtime.Database;
        var username = runtime.Username;
        var connTz   = runtime.Timezone;
        var connFmt  = runtime.DateFormat;

        var (client, uid, resolveError) = await ResolveClientAndAuthAsync(
            config, url, db, username, apiKey, ct);

        if (resolveError is not null)
        {
            throw new InvalidOperationException(
                $"Could not authenticate with Odoo: {resolveError}");
        }

        var requestedFrom = request.From;
        var toDate        = request.To;

        var httpClient   = httpClientFactory.CreateClient("ingest");
        var ingestUrl    = IngestBaseUrl();
        var modelResults = new List<OdooBackfillModelResult>();

        var totalScanned     = 0;
        var totalMissing     = 0;
        var totalRepublished = 0;
        var totalPresent     = 0;
        var totalFailed      = 0;

        foreach (var modelName in request.Plan.Models)
        {
            if (!OdooAdapterRegistry.TryGet(modelName, out var adapter))
            {
                modelResults.Add(new OdooBackfillModelResult
                {
                    Model  = modelName,
                    Status = "skipped",
                    Error  = "No adapter registered for this model",
                });
                continue;
            }

            // Auto-detect the recovery window start from ClickHouse when no explicit override is given.
            // force_republish intentionally skips this so all records are re-fetched unconditionally.
            DateTimeOffset? fromDate       = requestedFrom;
            DateTimeOffset? detectedFrom   = null;
            if (fromDate is null && request.Mode != ConnectorBackfillMode.ForceRepublish)
            {
                detectedFrom = await eventRepository.GetLastEventTimeForModelAsync(
                    organizationId, connectorId.ToString(), modelName, ct);
                fromDate = detectedFrom;

                logger.LogDebug(
                    "Backfill auto-detected from={From} model={Model} org={OrgId}",
                    detectedFrom?.ToString("O") ?? "null", modelName, organizationId);
            }

            var modelResult = await RunModelBackfillAsync(
                organizationId, connectorId, adapter, request.Plan,
                client!, uid, apiKey, db,
                connTz, connFmt,
                fromDate, toDate,
                mode, request.DryRun,
                detectedFrom,
                ingestUrl, httpClient, ct);

            modelResults.Add(modelResult);
            totalScanned     += modelResult.RecordsScanned;
            totalMissing     += modelResult.EventsMissing;
            totalRepublished += modelResult.EventsRepublished;
            totalPresent     += modelResult.EventsAlreadyPresent;
            totalFailed      += modelResult.FailedRecords;
        }

        var overallStatus = totalFailed == 0 ? "success"
            : totalRepublished > 0 ? "partial_success"
            : "failed";

        logger.LogInformation(
            "Odoo backfill completed org={OrgId} connector={ConnectorId} mode={Mode} " +
            "scanned={Scanned} missing={Missing} republished={Republished} " +
            "present={Present} failed={Failed} dry_run={DryRun}",
            organizationId, connectorId, mode,
            totalScanned, totalMissing, totalRepublished, totalPresent, totalFailed,
            request.DryRun);

        return new OdooBackfillResult
        {
            Mode                      = mode,
            DryRun                    = request.DryRun,
            Models                    = modelResults,
            TotalRecordsScanned       = totalScanned,
            TotalEventsMissing        = totalMissing,
            TotalEventsRepublished    = totalRepublished,
            TotalEventsAlreadyPresent = totalPresent,
            TotalFailedRecords        = totalFailed,
            Status                    = request.DryRun ? "dry_run" : overallStatus,
            StartedAt                 = startedAt,
            CompletedAt               = DateTimeOffset.UtcNow,
            Warnings                  = request.Plan.Warnings.ToList(),
        };
    }

    /// <summary>
    /// One model's backfill. Moved verbatim from the service apart from taking the frozen
    /// <see cref="OdooBackfillPlan"/> instead of a discovery snapshot — the only thing the snapshot
    /// was ever consulted for was this model's available-field set.
    /// </summary>
    private async Task<OdooBackfillModelResult> RunModelBackfillAsync(
        string organizationId, Guid connectorId,
        IOdooModelSyncAdapter adapter, OdooBackfillPlan plan,
        IOdooApiClient client, int uid, string apiKey, string db,
        string? connTz, string? connFmt,
        DateTimeOffset? fromDate, DateTimeOffset? toDate,
        string mode, bool dryRun,
        DateTimeOffset? detectedFrom,
        string ingestUrl, HttpClient httpClient,
        CancellationToken ct)
    {
        var modelName = adapter.ModelName;

        // Build search domain: start from since=fromDate, then append to-filter manually.
        var domain = new List<object[]>(adapter.BuildSearchDomain(fromDate) ?? []);
        if (toDate.HasValue)
        {
            var toStr = toDate.Value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss");
            domain.Add(["write_date", "<=", toStr]);
        }

        var availableFields = plan.FieldsFor(modelName);
        var fieldList       = adapter.BuildFieldList(availableFields);

        OdooFetchRecordsResult fetchResult;
        try
        {
            fetchResult = await client.FetchRecordsAsync(
                db, uid, apiKey, modelName,
                domain.Count > 0 ? domain : null,
                fieldList, limit: 500, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Backfill fetch threw model={Model} connector={ConnectorId}: {Error}",
                modelName, connectorId, ex.Message);
            return new OdooBackfillModelResult
            {
                Model  = modelName, Status = "failed",
                Error  = ex.Message,
            };
        }

        if (!fetchResult.Success)
        {
            return new OdooBackfillModelResult
            {
                Model  = modelName, Status = "failed",
                Error  = fetchResult.Error,
            };
        }

        // For rebuild_missing_events: load set of already-present (recordId, eventType) from ClickHouse.
        IReadOnlySet<(string, string)> existingKeys = new HashSet<(string, string)>();
        if (mode == OdooBackfillModes.RebuildMissingEvents)
        {
            existingKeys = await eventRepository.GetExistingEventKeysForModelAsync(
                organizationId, connectorId.ToString(), modelName,
                fromDate, toDate, ct);
        }

        var scanned         = fetchResult.Records.Count;
        var missing         = 0;
        var republished     = 0;
        var present         = 0;
        var failed          = 0;
        string? firstError  = null;
        var failedIds       = new List<string>();

        foreach (var record in fetchResult.Records)
        {
            AdapterEvent? mapped;
            try
            {
                mapped = adapter.MapRecord(
                    record, connectorId.ToString(), organizationId, connTz, connFmt);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Backfill MapRecord threw model={Model} connector={ConnectorId}: {Error}",
                    modelName, connectorId, ex.Message);
                firstError ??= $"MapRecord error: {ex.Message}";
                failed++;
                continue;
            }

            if (mapped is null) { firstError ??= "Adapter returned null for a record"; failed++; continue; }

            // Idempotency key (same algorithm as normal sync).
            var iKey = ComputeIdempotencyKey(
                organizationId, connectorId.ToString(),
                modelName, mapped.RecordId, mapped.EventType, mapped.WriteDate);

            if (mode == OdooBackfillModes.RebuildMissingEvents)
            {
                var alreadyPresent = existingKeys.Contains((mapped.RecordId, mapped.EventType));
                if (alreadyPresent) { present++; continue; }
                missing++;
            }

            if (dryRun) { if (mode != OdooBackfillModes.RebuildMissingEvents) missing++; continue; }

            // Dispatch to ingest — DISPATCH-FIRST, deliberately without a prior claim: force_republish and
            // rebuild_missing_events exist to re-emit versions a claim already records as dispatched.
            try
            {
                var json    = JsonSerializer.Serialize(mapped.Payload, JsonOpts);
                using var c = new StringContent(json, Encoding.UTF8, "application/json");
                using var r = await httpClient.PostAsync($"{ingestUrl}/v1/events", c, ct);

                if (r.IsSuccessStatusCode)
                {
                    await RecordRepublishedAsync(organizationId, connectorId, modelName, mapped.RecordId, iKey, ct);
                    republished++;
                }
                else
                {
                    var body = await r.Content.ReadAsStringAsync(ct);
                    var bodySnippet = body.Length > 200 ? body[..200] : body;
                    var errMsg = $"Ingest rejected record {mapped.RecordId}: HTTP {(int)r.StatusCode} — {bodySnippet}";
                    logger.LogWarning(
                        "Backfill ingest rejected model={Model} record={RecordId}: HTTP {Status} body={Body}",
                        modelName, mapped.RecordId, (int)r.StatusCode, bodySnippet);
                    firstError ??= errMsg;
                    if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                    failed++;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var errMsg = $"Dispatch exception for record {mapped.RecordId}: {ex.Message}";
                logger.LogError(
                    "Backfill dispatch threw model={Model} record={RecordId}: {Error}",
                    modelName, mapped.RecordId, ex.Message);
                firstError ??= errMsg;
                if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                failed++;
            }
        }

        var status = failed == 0 ? "success"
            : republished > 0 ? "partial_success"
            : "failed";

        return new OdooBackfillModelResult
        {
            Model                = modelName,
            RecordsScanned       = scanned,
            EventsMissing        = missing + republished,
            EventsRepublished    = republished,
            EventsAlreadyPresent = present,
            FailedRecords        = failed,
            Status               = dryRun ? "dry_run" : status,
            Error                = failed > 0 ? firstError : null,
            FailedRecordIds      = failedIds.Count > 0 ? failedIds : null,
            DetectedFrom         = detectedFrom,
        };
    }

    /// <summary>
    /// CLAIM BOOKKEEPING AFTER A SUCCESSFUL REPUBLISH, OWNERSHIP-SAFE (O1a).
    ///
    /// The event has already reached ingest; this only lets later syncs recognise the version as
    /// dispatched. It acquires the claim with a FRESH token and marks it with exactly that token. If the
    /// record is already dispatched there is nothing to record. If another worker holds a live claim, that
    /// worker owns the outcome and nothing is touched — this republish was simply an extra copy
    /// (at-least-once). Backfill never marks a claim it does not own.
    /// </summary>
    private async Task RecordRepublishedAsync(
        string organizationId, Guid connectorId, string modelName, string recordId, string idempotencyKey,
        CancellationToken ct)
    {
        var claim = await syncHistoryRepository.AcquireSyncedRecordClaimAsync(
            organizationId, connectorId, modelName, recordId, idempotencyKey,
            Guid.NewGuid(), OdooClaimLease.Duration, ct);

        if (!claim.IsAcquired)
            return;

        var marked = await syncHistoryRepository.MarkDispatchedAsync(
            organizationId, connectorId, idempotencyKey, claim.ClaimToken!.Value, ct);

        if (!marked)
        {
            logger.LogWarning(
                "Backfill lost its claim before marking a republished record; nothing was overwritten " +
                "model={Model} connector={ConnectorId}", modelName, connectorId);
        }
    }

    // ── Auth resolution ───────────────────────────────────────────────────────

    private async Task<(IOdooApiClient? Client, int Uid, string? Error)>
        ResolveClientAndAuthAsync(
            Dictionary<string, string> config,
            string url, string db, string username, string apiKey,
            CancellationToken ct)
    {
        var detectedMode = config.GetValueOrDefault("detected_api_mode");
        var apiMode      = config.GetValueOrDefault("api_mode") ?? OdooApiMode.Auto;

        var modeToTry = !string.IsNullOrEmpty(detectedMode) ? detectedMode
            : apiMode != OdooApiMode.Auto ? apiMode
            : null;

        if (modeToTry is not null)
        {
            var c = apiClientFactory.Create(url, modeToTry);
            var a = await c.AuthenticateAsync(db, username, apiKey, ct);
            return a.Success ? (c, a.Uid, null) : (null, 0, a.Error ?? "Authentication failed");
        }

        var xmlC = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlA = await xmlC.AuthenticateAsync(db, username, apiKey, ct);
        if (xmlA.Success) return (xmlC, xmlA.Uid, null);

        var j2C = apiClientFactory.Create(url, OdooApiMode.Json2);
        var j2A = await j2C.AuthenticateAsync(db, username, apiKey, ct);
        if (j2A.Success) return (j2C, j2A.Uid, null);

        return (null, 0, $"Auth failed. XmlRpc: {xmlA.Error}. Json2: {j2A.Error}");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The resolved configuration in the flat shape <c>ResolveClientAndAuthAsync</c> still reads.
    /// <c>OdooSyncExecutor</c> holds its own copy of this projection; consolidating them is separate work.
    /// </summary>
    private static Dictionary<string, string> RuntimeAsLegacyMap(OdooRuntimeConfiguration runtime)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OdooExecutionConfigurationResolver.LegacyKeys.Url] = runtime.Url,
            [OdooExecutionConfigurationResolver.LegacyKeys.Database] = runtime.Database,
            [OdooExecutionConfigurationResolver.LegacyKeys.Username] = runtime.Username,
            [OdooExecutionConfigurationResolver.LegacyKeys.ApiMode] = runtime.ApiMode,
        };
        if (runtime.Timezone is { } tz)
            map[OdooExecutionConfigurationResolver.LegacyKeys.Timezone] = tz;
        if (runtime.DateFormat is { } df)
            map[OdooExecutionConfigurationResolver.LegacyKeys.DateFormat] = df;
        if (runtime.DetectedApiMode is { } dm)
            map[OdooExecutionConfigurationResolver.LegacyKeys.DetectedApiMode] = dm;
        if (runtime.DetectedOdooVersion is { } dv)
            map[OdooExecutionConfigurationResolver.LegacyKeys.DetectedOdooVersion] = dv;
        return map;
    }

    private static string ComputeIdempotencyKey(
        string organizationId, string connectorId,
        string modelName, string recordId, string eventType, string writeDate)
    {
        var input = $"{organizationId}:{connectorId}:odoo:{modelName}:{recordId}:{eventType}:{writeDate}";
        var hash  = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private string IngestBaseUrl() =>
        appConfiguration["Odoo:IngestUrl"]
        ?? appConfiguration["INGEST_BASE_URL"]
        ?? appConfiguration["IngestBaseUrl"]
        ?? "http://localhost:3001";
}
