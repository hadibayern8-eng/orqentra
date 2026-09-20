using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Connectors.Odoo.Outbound;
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
    ILogger<OdooBackfillExecutor> logger,
    TimeProvider? timeProvider = null,
    OdooScanLimits? scanLimits = null,
    OdooHttpDeadlines? httpDeadlines = null)
    : IConnectorOperationExecutor<OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly TimeProvider   _clock  = timeProvider ?? TimeProvider.System;
    private readonly OdooScanLimits _limits = scanLimits   ?? OdooScanLimits.Default;

    /// <summary>The transport bounds (Item 11, O2b). Injected so a test can drive millisecond deadlines.</summary>
    private readonly OdooHttpDeadlines _deadlines = httpDeadlines ?? OdooHttpDeadlines.Default;

    // O2c REMOVED THE RESPONSE-LIMIT DEPENDENCY ENTIRELY. This executor used to hold OdooResponseLimits for
    // exactly one purpose: the 64 KiB cap under which it read an unacknowledged dispatch's response body for
    // diagnostics. That body is Orqentra's own internal answer — O2b bounded its SIZE and left its CONTENT to
    // this slice — and putting it in a tenant-visible error made a connector failure an internal-topology
    // oracle. It is no longer read, so the cap is no longer needed, so the field is gone: "backfill cannot
    // surface an internal response body" is now a property of what this class HOLDS, not of how it behaves.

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
            // ITEM 11, O2c — THE CONFIRMED PATH INTO THE GLOBAL FILTER, CLOSED AT THIS END.
            //
            // GlobalExceptionFilter maps InvalidOperationException to 409 CONFLICT and returns ioe.Message
            // VERBATIM. This throw used to interpolate the resolve error, which was
            // "Cannot connect to Odoo at {url}. XML-RPC: {vendor} JSON-2: {vendor}" — so a backfill against an
            // unreachable instance published the tenant's Odoo URL and two vendor strings as an HTTP response
            // body.
            //
            // THE ROUTE AND THE STATUS DO NOT MOVE. It is still an InvalidOperationException and still answers
            // 409; O2c's contract is privacy, not a status change, and turning this into a success envelope to
            // sanitize it would be a contract change smuggled in under a privacy fix. What changed is that the
            // message is now a fixed catalog sentence, so the filter has nothing unsafe left to pass through.
            // The filter's own message pass-through is platform-wide and stays Item 12 debt.
            throw new InvalidOperationException(resolveError);
        }

        var requestedFrom = request.From;
        var toDate        = request.To;

        // ODOO OWNS ITS INGEST CLIENT (Item 11, O2b): infinite client timeout, explicit per-dispatch deadline.
        var httpClient   = httpClientFactory.CreateClient(OdooIngestClient.Name);
        var ingestUrl    = IngestBaseUrl();
        var modelResults = new List<OdooBackfillModelResult>();

        var totalScanned     = 0;
        var totalMissing     = 0;
        var totalRepublished = 0;
        var totalPresent     = 0;
        var totalFailed      = 0;
        var warnings         = request.Plan.Warnings.ToList();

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

            var (modelResult, modelWarnings) = await RunModelBackfillAsync(
                organizationId, connectorId, adapter, request.Plan,
                client!, uid, apiKey, db,
                connTz, connFmt,
                fromDate, toDate,
                mode, request.DryRun,
                detectedFrom,
                ingestUrl, httpClient, ct);

            modelResults.Add(modelResult);
            warnings.AddRange(modelWarnings);
            totalScanned     += modelResult.RecordsScanned;
            totalMissing     += modelResult.EventsMissing;
            totalRepublished += modelResult.EventsRepublished;
            totalPresent     += modelResult.EventsAlreadyPresent;
            totalFailed      += modelResult.FailedRecords;
        }

        // NEVER A SILENT SUCCESS (Item 11, O1b). A model that stopped at a ceiling, or that could not be read at
        // all, keeps the operation from reporting success even when it counted no failed record.
        var anyIncomplete = modelResults.Any(m => m.Status == "partial_success");
        var anyFailedModel = modelResults.Any(m => m.Status == "failed");
        var overallStatus = totalFailed == 0 && !anyIncomplete && !anyFailedModel ? "success"
            : totalRepublished > 0 || anyIncomplete ? "partial_success"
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
            Warnings                  = warnings,
        };
    }

    /// <summary>
    /// One model's backfill, PAGED (Item 11, O1b).
    ///
    /// The fixed 500-row read is gone. The model is read through <see cref="OdooWindowScanner"/> over one fixed
    /// source window: <c>write_date &gt;= floor(from)</c> (for incremental models — full-snapshot models keep
    /// ignoring <c>from</c>, exactly as their search domain always did) and <c>write_date &lt; floor(to) + 1s</c>,
    /// which keeps <c>to</c> inclusive at the second Odoo displays. The upper edge is probed from the source, never
    /// taken from the wall clock. A ceiling ends the model as partial_success with a warning, never as success.
    ///
    /// BACKFILL NEVER TOUCHES THE SYNC WATERMARK. It holds no model state and calls no state write; it only
    /// republishes and records claims dispatch-first.
    /// </summary>
    private async Task<(OdooBackfillModelResult Result, IReadOnlyList<string> Warnings)> RunModelBackfillAsync(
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
        var modelName   = adapter.ModelName;
        var budgetStart = _clock.GetUtcNow();
        var warnings    = new List<string>();

        OdooBackfillModelResult Failed(string? error) => new()
        {
            Model = modelName, Status = "failed", Error = error, DetectedFrom = detectedFrom,
        };

        // ── JSON-2 FAILS CLOSED ───────────────────────────────────────────────
        if (!OdooPagedExtraction.IsVerifiedFor(client.ApiMode))
            return (Failed(OdooPagedExtraction.UnverifiedModeReason), warnings);

        DateTime? lower = adapter.SupportsIncrementalSync && fromDate is { } from ? OdooSourceTime.Floor(from) : null;
        DateTime? upper = toDate is { } to ? OdooSourceTime.Floor(to).AddSeconds(1) : null;

        var fieldList = OdooPagedExtraction.WithScanFields(adapter.BuildFieldList(plan.FieldsFor(modelName)));
        var source    = new OdooScanSource(client, db, uid, apiKey, modelName, fieldList);

        // ── THE MODEL BUDGET, AS A TOKEN (Item 11, O2b) ───────────────────────
        // The scanner checks the budget BETWEEN pages, which cannot bound a page already in flight or a record
        // already being dispatched. The same budget is therefore also a token linked to the caller's: every
        // source read and every republish runs under min(category deadline, remaining budget).
        using var modelBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        modelBudget.CancelAfter(_limits.ModelTimeBudget);
        var sourceCt = modelBudget.Token;
        var budgetExhausted = false;

        OdooCutoffProbe probe;
        try
        {
            probe = await OdooWindowScanner.ProbeAsync(source, lower, upper, sourceCt);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // ORQENTRA'S OWN BUDGET, NOT AN ODOO FAULT, and nothing was read.
            warnings.Add(
                $"Model '{modelName}': backfill stopped at the time budget before it could read anything; " +
                "run it again or narrow the range.");
            return (Failed(BudgetExhaustedBeforeAnyRead), warnings);
        }

        if (!probe.Success)
        {
            logger.LogWarning(
                "Backfill cutoff probe failed model={Model} connector={ConnectorId} stop={Stop}",
                modelName, connectorId, probe.Failure);
            return (Failed(probe.Error), warnings);
        }

        var scanned         = 0;
        var missing         = 0;
        var republished     = 0;
        var present         = 0;
        var failed          = 0;
        string? firstError  = null;
        var failedIds       = new List<string>();

        OdooScanStop stop = OdooScanStop.Complete;
        string? scanError = null;

        if (probe.Cutoff is { } cutoff)
        {
            var scanner = new OdooWindowScanner(source, lower, cutoff, _limits, _clock, budgetStart);

            try
            {
            await foreach (var batch in scanner.ReadAsync(sourceCt))
            {
                // Map the page first: rebuild_missing_events needs the page's event-time span for its lookup.
                var mappedRows = new List<(AdapterEvent Event, string Json, DateTimeOffset? EventTime)>(batch.Rows.Count);
                foreach (var row in batch.Rows)
                {
                    scanned++;
                    AdapterEvent? mapped;
                    try
                    {
                        mapped = adapter.MapRecord(
                            row.Record, connectorId.ToString(), organizationId, connTz, connFmt);
                    }
                    catch (Exception)
                    {
                        // A mapper that throws quotes the VALUE it could not parse, which is tenant business
                        // data. The classification says everything an operator can act on.
                        logger.LogWarning(
                            "Backfill MapRecord threw model={Model} connector={ConnectorId} kind={Kind}",
                            modelName, connectorId, OdooFailureKind.MappingFailed);
                        firstError ??= OdooFailureMessages.MappingFailed;
                        failed++;
                        continue;
                    }

                    if (mapped is null) { firstError ??= OdooFailureMessages.MappingFailed; failed++; continue; }

                    var element = JsonSerializer.SerializeToElement(mapped.Payload, JsonOpts);
                    DateTimeOffset? eventTime =
                        element.ValueKind == JsonValueKind.Object
                        && element.TryGetProperty("event_time", out var et) && et.ValueKind == JsonValueKind.String
                        && DateTimeOffset.TryParse(et.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
                            ? parsed : null;
                    mappedRows.Add((mapped, element.GetRawText(), eventTime));
                }

                // For rebuild_missing_events: the already-present (recordId, eventType) set for THIS PAGE only, through
                // the existing ClickHouse lookup. Its window is the page's own event-time span, clipped to the
                // requested range, so no set for the whole range is ever held.
                IReadOnlySet<(string, string)> existingKeys = new HashSet<(string, string)>();
                if (mode == OdooBackfillModes.RebuildMissingEvents
                    && PageLookupWindow(mappedRows.Select(m => m.EventTime), fromDate, toDate) is { } window)
                {
                    existingKeys = await eventRepository.GetExistingEventKeysForModelAsync(
                        organizationId, connectorId.ToString(), modelName,
                        window.From, window.To, ct);
                }

                foreach (var (mapped, json, _) in mappedRows)
                {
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
                        using var c = new StringContent(json, Encoding.UTF8, "application/json");
                        using var q = new HttpRequestMessage(HttpMethod.Post, $"{ingestUrl}/v1/events")
                        {
                            Content = c,
                        };

                        // ONE DEADLINE for the whole dispatch, clamped by the model budget (Item 11, O2b).
                        //
                        // AND NO RESPONSE BODY AT ALL (Item 11, O2c). failureBodyMaxBytes is left at its default
                        // of 0, which makes SendIngestAsync return the status and nothing else: the body is never
                        // read, never decoded, never allocated. That is non-collection rather than redaction —
                        // there is no string to sanitize because no string is ever produced.
                        var r = await OdooTransport.SendIngestAsync(
                            httpClient, q, _deadlines.Ingest, OdooTransportMessages.IngestTimedOut,
                            sourceCt);

                        // r.Body is always null now; the using stays so the disposal discipline survives any
                        // future change that asks for a body again.
                        using (r.Body)
                        {
                            // EXACTLY 202, FOR THE SAME REASON AS SYNC (Item 11, O2b). Ingest answers 202 only
                            // after its Kafka send resolved, so that status — and only that status — says the
                            // event is enqueued. It matters more here than in sync: RecordRepublishedAsync
                            // writes a TERMINAL 'dispatched' row, the one state O1 never reclaims, so a 200
                            // from an intermediary would close a record whose delivery was never proven.
                            if (r.Status == HttpStatusCode.Accepted)
                            {
                                await RecordRepublishedAsync(organizationId, connectorId, modelName, mapped.RecordId, iKey, ct);
                                republished++;
                            }
                            else
                            {
                                // NOT ACKNOWLEDGED — which is not the same as refused. A 4xx may come from an
                                // intermediary rather than from the platform, and a 5xx may follow a send the
                                // broker actually persisted, so nothing is written either way: the record is
                                // counted as failed and stays republishable. The SENTENCE must not imply
                                // otherwise, which is why it says "did not acknowledge" and not "failed to
                                // send". The STATUS stays, as a structured integer in a protected log, because
                                // it is the input the exact-202 rule is decided from; it is not in the sentence
                                // and it names no internal service.
                                logger.LogWarning(
                                    "Backfill dispatch was not acknowledged model={Model} connector={ConnectorId} " +
                                    "status={Status} kind={Kind}",
                                    modelName, connectorId, (int)r.Status, OdooFailureKind.IngestNotAcknowledged);
                                firstError ??= OdooFailureMessages.IngestNotAcknowledged;
                                if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                                failed++;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested || sourceCt.IsCancellationRequested)
                    {
                        // The caller, or the model's own budget. Backfill dispatches without a prior claim, so an
                        // ambiguous republish leaves nothing to unwind: the record is simply not counted.
                        throw;
                    }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        // ALWAYS IngestNotAcknowledged, never a source classification. A socket error on THIS
                        // exchange is a platform-side fact; reporting "Odoo could not be reached" would send an
                        // operator to look at the wrong system entirely.
                        logger.LogError(
                            "Backfill dispatch threw model={Model} connector={ConnectorId} kind={Kind}",
                            modelName, connectorId, OdooFailureKind.IngestNotAcknowledged);
                        firstError ??= OdooFailureMessages.IngestNotAcknowledged;
                        if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                        failed++;
                    }
                }
            }

            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                budgetExhausted = true;
            }

            stop      = scanner.Stop;
            scanError = scanner.Error;

            // A BUDGET THAT ENDED AN EXCHANGE IN FLIGHT IS THE SAME STOP the scanner records between pages.
            if (budgetExhausted) stop = OdooScanStop.TimeBudget;
        }

        string status;
        string? error = failed > 0 ? firstError : null;
        switch (stop)
        {
            case OdooScanStop.CohortCeiling:
                status = "failed";
                error  = scanError;
                break;
            case OdooScanStop.SourceError or OdooScanStop.ProtocolError:
                status = republished > 0 ? "partial_success" : "failed";
                error  = scanError;
                break;
            case OdooScanStop.PageCeiling or OdooScanStop.TimeBudget:
                status = "partial_success";
                warnings.Add(
                    $"Model '{modelName}': backfill stopped at the " +
                    (stop == OdooScanStop.PageCeiling ? "page ceiling" : "time budget") +
                    " before the requested range was fully read; run it again or narrow the range to cover the rest.");
                break;
            default:
                status = failed == 0 ? "success" : republished > 0 ? "partial_success" : "failed";
                break;
        }

        var result = new OdooBackfillModelResult
        {
            Model                = modelName,
            RecordsScanned       = scanned,
            EventsMissing        = missing + republished,
            EventsRepublished    = republished,
            EventsAlreadyPresent = present,
            FailedRecords        = failed,
            Status               = dryRun ? "dry_run" : status,
            Error                = error,
            FailedRecordIds      = failedIds.Count > 0 ? failedIds : null,
            DetectedFrom         = detectedFrom,
        };
        return (result, warnings);
    }

    /// <summary>What a model reports when its time budget ended the very first read.</summary>
    private const string BudgetExhaustedBeforeAnyRead =
        "The backfill stopped at its time budget before it could read anything.";

    /// <summary>
    /// A BOUNDED REJECTION SNIPPET. The body already fitted under the 64 KiB diagnostic cap; only its first
    /// 200 characters are carried into a message, exactly as before, and invalid bytes are replaced rather
    /// than throwing.
    /// </summary>
    /// <summary>
    /// The ClickHouse lookup window for one page: the page's own event-time span, clipped to the requested range.
    /// The lookup compares whole days of event_time, so clipping is decided by day; the bounds passed are the exact
    /// span values, which the lookup truncates to their days. Null when the page mapped no event or the clipped
    /// window is empty — then nothing in the requested range can be present for this page.
    /// </summary>
    private static (DateTimeOffset From, DateTimeOffset To)? PageLookupWindow(
        IEnumerable<DateTimeOffset?> eventTimes, DateTimeOffset? requestedFrom, DateTimeOffset? requestedTo)
    {
        DateTimeOffset? min = null, max = null;
        foreach (var t in eventTimes)
        {
            if (t is not { } value) continue;
            if (min is null || value < min) min = value;
            if (max is null || value > max) max = value;
        }
        if (min is not { } lo || max is not { } hi) return null;

        var from = requestedFrom is { } rf && rf.UtcDateTime.Date > lo.UtcDateTime.Date ? rf : lo;
        var to   = requestedTo   is { } rt && rt.UtcDateTime.Date < hi.UtcDateTime.Date ? rt : hi;
        if (from.UtcDateTime.Date > to.UtcDateTime.Date) return null;

        return (from, to);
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
            return a.Success
                ? (c, a.Uid, null)
                : (null, 0, a.Error ?? OdooFailureMessages.AuthenticationRejected);
        }

        var xmlC = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlA = await xmlC.AuthenticateAsync(db, username, apiKey, ct);
        if (xmlA.Success) return (xmlC, xmlA.Uid, null);

        var j2C = apiClientFactory.Create(url, OdooApiMode.Json2);
        var j2A = await j2C.AuthenticateAsync(db, username, apiKey, ct);
        if (j2A.Success) return (j2C, j2A.Uid, null);

        // O2c: the SAME chooser the tester and the sync path use — one fixed sentence, never two
        // concatenated, and never a dialect label a tenant has no use for.
        return (null, 0, OdooConnectionTester.AuthFailureMessage(xmlA.Error, j2A.Error));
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
