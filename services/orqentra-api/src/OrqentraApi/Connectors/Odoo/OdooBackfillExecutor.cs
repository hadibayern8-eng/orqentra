using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Connectors.Framework.EventTypeFence;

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
    IConnectorRawEventDispatcher dispatcher,
    ILogger<OdooBackfillExecutor> logger,
    TimeProvider? timeProvider = null,
    OdooScanLimits? scanLimits = null)
    : IConnectorOperationExecutor<OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly TimeProvider   _clock  = timeProvider ?? TimeProvider.System;
    private readonly OdooScanLimits _limits = scanLimits   ?? OdooScanLimits.Default;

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

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — the backfill plan was ALREADY frozen before admission
    /// (<c>OdooBackfillService.ResolveBackfillPlanAsync</c>: explicit <c>entities</c> honoured as requested, D-H1-4, or
    /// the discovery rule with its <c>sale.order</c> fallback). Rebuild / force-republish, dry run included, emit
    /// from exactly <c>request.Plan.Models</c>, so that list is coverage-checked — never filtered through discovery.
    ///
    /// <c>reset_sync_state</c> is NON-EMITTING: it only clears this connector's dedup / sync state for the planned
    /// models (no Vault, no Odoo call, no dispatch), so coverage does not apply to it.
    /// </summary>
    public Task<ConnectorRunPlan<OdooBackfillExecution>> FreezePlanAsync(
        ConnectorExecutionContext context,
        OdooRuntimeConfiguration configuration,
        OdooBackfillExecution request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(request.Mode == ConnectorBackfillMode.ResetSyncState
            ? ConnectorRunPlan<OdooBackfillExecution>.NonEmitting(request)
            : ConnectorRunPlan<OdooBackfillExecution>.Emitting(
                request, OdooProducibleEventTypes.ForFrozenPlan(request.Plan.Models).Producible));
    }

    public async Task<OdooBackfillResult> ExecuteAsync(
        ConnectorExecutionContext context,
        OdooRuntimeConfiguration configuration,
        OdooBackfillExecution request,
        ConnectorEventTypeFence fence,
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

            // reset_sync_state never sees the fence: it dispatches nothing, so it has nothing to send it with.
            ConnectorBackfillMode.RebuildMissing or ConnectorBackfillMode.ForceRepublish =>
                await RebuildEventsAsync(
                    organizationId, connectorId, configuration, request, startedAt, context.Provenance, fence, ct),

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
        DateTimeOffset startedAt,
        ConnectorRequestProvenance provenance,
        ConnectorEventTypeFence fence,
        CancellationToken ct)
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

        // ITEM 11, O3b — BACKFILL NO LONGER OWNS A TRANSPORT. The generic dispatcher owns the destination,
        // the deadline, the exact-202 rule and the delivery classification; this executor owns only what
        // happens to a RECORD afterwards. There is no ingest client and no ingest URL to resolve here.
        var modelResults = new List<OdooBackfillModelResult>();

        var totalScanned     = 0;
        var totalMissing     = 0;
        var totalRepublished = 0;
        var totalPresent     = 0;
        var totalFailed      = 0;
        var warnings         = request.Plan.Warnings.ToList();
        var fenceSuperseded  = false;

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

            var (modelResult, modelWarnings, modelFenceSuperseded) = await RunModelBackfillAsync(
                organizationId, connectorId, adapter, request.Plan,
                client!, uid, apiKey, db,
                connTz, connFmt,
                fromDate, toDate,
                mode, request.DryRun,
                detectedFrom, provenance, fence, ct);

            modelResults.Add(modelResult);
            warnings.AddRange(modelWarnings);
            totalScanned     += modelResult.RecordsScanned;
            totalMissing     += modelResult.EventsMissing;
            totalRepublished += modelResult.EventsRepublished;
            totalPresent     += modelResult.EventsAlreadyPresent;
            totalFailed      += modelResult.FailedRecords;

            // RUNTIME EVENT-TYPE H1c-F3 - ingest refused this backfill's fence: the declaration it was admitted
            // against is superseded, so no later model is republished under it. A NEW backfill is admitted under the
            // current generation; nothing here was written, so every unsent record stays republishable.
            if (modelFenceSuperseded)
            {
                fenceSuperseded = true;
                break;
            }
        }

        // NEVER A SILENT SUCCESS (Item 11, O1b). A model that stopped at a ceiling, or that could not be read at
        // all, keeps the operation from reporting success even when it counted no failed record.
        var anyIncomplete = modelResults.Any(m => m.Status == "partial_success");
        var anyFailedModel = modelResults.Any(m => m.Status == "failed");
        var overallStatus = fenceSuperseded ? "failed"
            : totalFailed == 0 && !anyIncomplete && !anyFailedModel ? "success"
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
    private async Task<(OdooBackfillModelResult Result, IReadOnlyList<string> Warnings, bool FenceSuperseded)> RunModelBackfillAsync(
        string organizationId, Guid connectorId,
        IOdooModelSyncAdapter adapter, OdooBackfillPlan plan,
        IOdooApiClient client, int uid, string apiKey, string db,
        string? connTz, string? connFmt,
        DateTimeOffset? fromDate, DateTimeOffset? toDate,
        string mode, bool dryRun,
        DateTimeOffset? detectedFrom,
        ConnectorRequestProvenance provenance,
        ConnectorEventTypeFence fence,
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
            return (Failed(OdooPagedExtraction.UnverifiedModeReason), warnings, false);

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
            return (Failed(BudgetExhaustedBeforeAnyRead), warnings, false);
        }

        if (!probe.Success)
        {
            logger.LogWarning(
                "Backfill cutoff probe failed model={Model} connector={ConnectorId} stop={Stop}",
                modelName, connectorId, probe.Failure);
            return (Failed(probe.Error), warnings, false);
        }

        var scanned         = 0;
        var missing         = 0;
        var republished     = 0;
        var present         = 0;
        var failed          = 0;
        string? firstError  = null;
        var failedIds       = new List<string>();
        var fenceSuperseded = false;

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
                var mappedRows = new List<(AdapterEvent Event, ConnectorRawEvent RawEvent, DateTimeOffset? EventTime)>(batch.Rows.Count);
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

                    // ITEM 11, O3b. The adapter already produced the COMPLETE ingest envelope, which this
                    // executor used to POST verbatim. Convergence decomposes that same envelope into the
                    // generic contract WITHOUT re-authoring any of it - see TryDecompose.
                    if (!TryDecompose(element, organizationId, connectorId, out var rawEvent))
                    {
                        // The mapper produced something that is not the envelope shape this connector
                        // guarantees. That is a MAPPING fault, classified exactly as a null map is, and it
                        // is reached before anything is dispatched.
                        logger.LogWarning(
                            "Backfill could not decompose a mapped event model={Model} connector={ConnectorId} kind={Kind}",
                            modelName, connectorId, OdooFailureKind.MappingFailed);
                        firstError ??= OdooFailureMessages.MappingFailed;
                        failed++;
                        continue;
                    }

                    mappedRows.Add((mapped, rawEvent, eventTime));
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

                foreach (var (mapped, rawEvent, _) in mappedRows)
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
                        // ONE DISPATCH, AND THE FRAMEWORK OWNS EVERYTHING BELOW IT (Item 11, O3b). The
                        // destination, the single 15-second deadline, the exact-202 rule, the delivery
                        // classification and the zero-body-read discipline all live in the shared dispatcher
                        // now. The model budget still bounds this call, so the effective bound is unchanged:
                        // whichever of the two ends first ends the dispatch.
                        // The ONE backfill operation's provenance: every row it re-emits carries the same request id.
                        // H1c-F3: the backfill's ONE frozen fence, for every record of every page.
                        var dispatch = await dispatcher.DispatchAsync(rawEvent, fence, provenance, sourceCt);

                        // THE SUCCESS AUTHORITY IS THE CLOSED PAIR, NEVER THE OUTCOME ALONE. Accepted is the
                        // PRE-EXISTING ZERO value of its enum, so default(ConnectorDispatchResult) reads as an
                        // acceptance carrying a null message — and acceptance here writes a TERMINAL
                        // 'dispatched' row, the one state O1 never reclaims. Requiring Acknowledged alongside
                        // it means a value nothing decided cannot close a record. See IsAcknowledged.
                        if (IsAcknowledged(dispatch))
                        {
                            await RecordRepublishedAsync(organizationId, connectorId, modelName, mapped.RecordId, iKey, ct);
                            republished++;
                        }
                        else if (IsFenceRejected(dispatch))
                        {
                            // RUNTIME EVENT-TYPE H1c-F3 - THE BACKFILL IS SUPERSEDED. Ingest refused its fence before
                            // publishing anything; nothing is written (backfill holds no claim) and nothing is resent
                            // under this fence. The backfill stops here; a new one obtains the current generation.
                            logger.LogWarning(
                                "Backfill stopped: ingest refused the run's event-type fence model={Model} connector={ConnectorId}",
                                modelName, connectorId);
                            firstError = ConnectorEventTypeFenceMessages.Superseded;
                            if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                            failed++;
                            fenceSuperseded = true;
                            break;
                        }
                        else
                        {
                            // NOT ACKNOWLEDGED — which is not the same as refused, and the dispatcher's closed
                            // vocabulary is deliberately NOT consulted here. PermanentRejected, ProtocolFailed
                            // and TransientFailed are statements about the BOUNDARY; they are not instructions
                            // about this record, and neither is delivery certainty: Backfill holds no prior
                            // claim, so there is nothing to release on DefinitelyNotSent and nothing to retain
                            // on PossiblyDelivered. Everything that is not an acknowledgement is simply not one,
                            // nothing is written, and the record stays republishable.
                            //
                            // The STATUS is no longer logged here because it is no longer known here: the
                            // dispatcher logs it at its own boundary, and duplicating that with a second
                            // warning would be the only way this line could leak transport detail.
                            logger.LogWarning(
                                "Backfill dispatch was not acknowledged model={Model} connector={ConnectorId} kind={Kind}",
                                modelName, connectorId, OdooFailureKind.IngestNotAcknowledged);
                            firstError ??= OdooFailureMessages.IngestNotAcknowledged;
                            if (failedIds.Count < 10) failedIds.Add(mapped.RecordId);
                            failed++;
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

                // H1c-F3: no further page is read or republished under a refused fence.
                if (fenceSuperseded) break;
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
        switch (fenceSuperseded ? OdooScanStop.Complete : stop)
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
                status = fenceSuperseded ? "failed"
                    : failed == 0 ? "success" : republished > 0 ? "partial_success" : "failed";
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
        return (result, warnings, fenceSuperseded);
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

    /// <summary>
    /// ITEM 11, O3b — THE ONLY THING THAT COUNTS AS A DELIVERY.
    ///
    /// BOTH HALVES ARE REQUIRED, AND THE SECOND IS THE LOAD-BEARING ONE.
    /// <see cref="ConnectorDispatchOutcome.Accepted"/> is that enum's PRE-EXISTING ZERO value, so a
    /// zero-initialized <see cref="ConnectorDispatchResult"/> reads as an acceptance with a null message.
    /// Backfill turns an acceptance into <c>RecordRepublishedAsync</c>, which writes a TERMINAL dispatched
    /// row — the one state O1 never reclaims — so reading <c>IsAccepted</c> alone would let a value nobody
    /// decided close a record forever. <see cref="ConnectorDeliveryCertainty.Acknowledged"/> is reachable
    /// only through the dispatcher's <c>Accepted()</c> factory, which is reachable only from an exact 202.
    ///
    /// ONE DECISION, IN ONE PLACE. The dispatcher's failure vocabulary is deliberately never switched on:
    /// what a boundary DECIDED is not an instruction about what happens to a record.
    /// </summary>
    private static bool IsAcknowledged(ConnectorDispatchResult dispatch)
        => dispatch.Outcome    == ConnectorDispatchOutcome.Accepted
        && dispatch.Certainty  == ConnectorDeliveryCertainty.Acknowledged;

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 - the fence refusal, as the closed pair FenceRejected + DefinitelyNotSent (the only
    /// pair the dispatcher's factory produces). It is the ONE dispatcher verdict backfill acts on besides
    /// acknowledgement, because it is an instruction about the RUN, not about the record: stop, resend nothing.
    /// </summary>
    private static bool IsFenceRejected(ConnectorDispatchResult dispatch)
        => dispatch.Outcome    == ConnectorDispatchOutcome.FenceRejected
        && dispatch.Certainty  == ConnectorDeliveryCertainty.DefinitelyNotSent;

    /// <summary>
    /// ITEM 11, O3b — THE ADAPTER'S ENVELOPE, SPLIT INTO THE GENERIC CONTRACT WITHOUT REWRITING IT.
    ///
    /// WHY THIS IS A DECOMPOSITION AND NOT A MAPPING. <c>OdooModelAdapters.BuildBaseEvent</c> already
    /// produces the COMPLETE seven-field ingest envelope, and this executor used to POST it verbatim. So
    /// nothing here authors an event: every value is lifted out of the envelope the adapter already built,
    /// and the two that carry ingest identity are lifted as TEXT rather than re-derived.
    ///
    /// <c>event_time</c> IS IDENTITY, NOT FORMATTING. orqentra-ingest hashes the string VERBATIM, and Odoo
    /// emits two spellings of the same instant — the <c>iso8601_with_timezone</c> branch renders a
    /// <see cref="DateTime"/> and ends in <c>Z</c>, every other branch and both fallbacks render a
    /// <see cref="DateTimeOffset"/> and end in <c>+00:00</c>. Which appears depends on which parser branch
    /// ran, not on the instant, so re-formatting the typed value would silently re-identify events. The
    /// original text therefore travels as <c>EventTimeWire</c>, where O3a proves it bounded, exactly
    /// ISO-8601, explicitly UTC and the SAME INSTANT as <c>EventTime</c> before it is emitted.
    ///
    /// <c>payload</c> IS IDENTITY TOO, AND ORDER IS PART OF IT. Ingest hashes
    /// <c>JSON.stringify(payload)</c> of the PARSED object, so property order and explicit nulls are
    /// load-bearing bytes. <see cref="JsonObject.Create(JsonElement, JsonNodeOptions?)"/> keeps the
    /// document's own order and each value's raw representation, so no number is reformatted and no null
    /// is dropped. Rebuilding those sixteen properties by hand would put that guarantee in a place someone
    /// could later reorder without noticing.
    ///
    /// Returns false when the envelope is not the shape this connector guarantees, which is a MAPPING
    /// fault and is classified as one by the caller — never a delivery outcome, because nothing was sent.
    /// </summary>
    private static bool TryDecompose(
        JsonElement envelope, string organizationId, Guid connectorId, out ConnectorRawEvent rawEvent)
    {
        rawEvent = null!;

        if (envelope.ValueKind != JsonValueKind.Object) return false;

        if (!envelope.TryGetProperty("event_time", out var eventTimeEl)
            || eventTimeEl.ValueKind != JsonValueKind.String) return false;
        if (!envelope.TryGetProperty("source_category", out var categoryEl)
            || categoryEl.ValueKind != JsonValueKind.String) return false;
        if (!envelope.TryGetProperty("source_system", out var systemEl)
            || systemEl.ValueKind != JsonValueKind.String) return false;
        if (!envelope.TryGetProperty("source_raw", out var sourceRawEl)
            || sourceRawEl.ValueKind != JsonValueKind.String) return false;
        if (!envelope.TryGetProperty("payload", out var payloadEl)
            || payloadEl.ValueKind != JsonValueKind.Object) return false;

        var wire = eventTimeEl.GetString()!;

        // ROUNDTRIP, NOT ASSUME-UNIVERSAL. The typed instant must agree with the preserved text to the
        // TICK or O3a refuses the pair, so it is parsed from that exact text rather than re-derived from
        // anything else. A value the adapter's own normalizer could not have produced fails closed here.
        if (!DateTimeOffset.TryParse(
                wire, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var instant))
        {
            return false;
        }

        rawEvent = new ConnectorRawEvent
        {
            // TRUSTED EXECUTION STATE, NOT THE ENVELOPE, for the two identity fields the platform owns.
            // The orchestrator already proved this connector's ownership row before this executor ran, so
            // the exact instance id is authoritative here; re-reading them from the mapped document would
            // make a mapper bug a tenant-isolation bug.
            OrganizationId = organizationId,
            ConnectorId    = connectorId,
            EventTime      = instant,
            EventTimeWire  = wire,
            SourceCategory = categoryEl.GetString()!,
            SourceSystem   = systemEl.GetString()!,
            SourceRaw      = sourceRawEl.GetString()!,
            Payload        = JsonObject.Create(payloadEl)!,
        };

        return true;
    }
}
