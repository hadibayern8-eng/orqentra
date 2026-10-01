using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Orchestrates the multi-model sync loop.
/// Reads the tenant's latest discovery snapshot to determine which models to sync,
/// iterates each model with its adapter, and dispatches events to the ingest API.
/// Falls back to sale.order-only sync when no discovery exists.
///
/// PAGED, SOURCE-CURSORED EXTRACTION (Item 11, O1b). Each model reads one fixed source window —
/// <c>[watermark − 30 min, cutoff)</c>, or <c>[−∞, cutoff)</c> for a full current-state reconciliation —
/// through <see cref="OdooWindowScanner"/>. The cutoff is probed from the source; the watermark is the source's
/// raw <c>write_date</c> of the newest CLOSED second whose every row reached a terminal claim, written with the
/// O1a version compare-and-set. The wall clock never defines either boundary.
///
/// DELIVERY BELONGS TO THE SHARED BOUNDARY (Item 11, O3c). This orchestrator no longer owns an HTTP client, a
/// destination, a dispatch deadline or an acknowledgement rule: it hands one
/// <see cref="ConnectorRawEvent"/> to <see cref="IConnectorRawEventDispatcher"/> and decides only what that
/// verdict means for a CLAIM it already holds. An orchestrator that holds no HTTP client and no configuration
/// cannot resolve its own ingest address or open its own connection, so that separation is structural rather
/// than a convention.
/// </summary>
public sealed class OdooModelSyncOrchestrator(
    IOdooSyncHistoryRepository historyRepository,
    IOdooDiscoveryRepository   discoveryRepository,
    IConnectorRawEventDispatcher dispatcher,
    ILogger<OdooModelSyncOrchestrator> logger,
    TimeProvider?              timeProvider   = null,
    OdooScanLimits?            scanLimits     = null)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The inclusive overlap re-read below a trusted watermark. A reconciliation HEURISTIC: it absorbs ordinary
    /// delayed visibility and replays within the overlap, and the claims absorb the re-reads. It does not
    /// guarantee capture of a source transaction that becomes visible more than this far behind a watermark
    /// that was already written.
    /// </summary>
    public static readonly TimeSpan WatermarkOverlap = TimeSpan.FromMinutes(30);

    /// <summary>The model-state status a mid-run watermark advance records. Completion is recorded by the run.</summary>
    public const string WatermarkProgressStatus = "partial_success";

    private readonly TimeProvider   _clock  = timeProvider ?? TimeProvider.System;
    private readonly OdooScanLimits _limits = scanLimits   ?? OdooScanLimits.Default;

    // ── Entry point ───────────────────────────────────────────────────────────

    /// <summary>
    /// Runs discovery-driven multi-model sync for one connector.
    /// Returns per-model results and aggregate counters.
    /// Never throws for a model-level failure — those are captured in results. A caller cancellation propagates.
    ///
    /// <paramref name="provenance"/> is the provenance of the ONE sync operation this run serves. Every row this
    /// run dispatches carries it unchanged, so one operation keeps one request id; it is required so no caller
    /// can drop it silently, and a genuinely non-HTTP caller passes <see cref="ConnectorRequestProvenance.System"/>.
    /// </summary>
    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — freezes ONE run's plan from ONE read of the tenant's latest discovery snapshot.
    /// Read-only. Called by <c>OdooSyncExecutor.FreezePlanAsync</c> at admission, before coverage and before any
    /// Vault, vendor or run-row work. A repository failure THROWS (transient), never a coverage answer.
    /// </summary>
    public async Task<OdooSyncPlan> FreezePlanAsync(string organizationId, Guid connectorId, CancellationToken ct)
        => OdooSyncPlan.FromSnapshot(await discoveryRepository.GetLatestSnapshotAsync(organizationId, connectorId, ct));

    /// <summary>
    /// Freeze-then-run, for direct callers (the model-sync tests). PRODUCTION NEVER CALLS THIS: the sync executor
    /// runs the plan frozen at admission through <see cref="RunFrozenAsync"/>, so the snapshot is never re-read
    /// after coverage — a structural guard pins that no production file calls this overload.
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
        ConnectorRequestProvenance provenance,
        ConnectorEventTypeFence fence,
        CancellationToken ct)
        => await RunFrozenAsync(
            await FreezePlanAsync(organizationId, connectorId, ct),
            syncRunId, connectorId, organizationId, apiClient, uid, apiKey, db,
            connectorTimezone, dateFormat, provenance, fence, ct);

    /// <summary>
    /// Runs EXACTLY the frozen plan: its models, in its order, with its field sets. Reads no discovery snapshot.
    /// </summary>
    public async Task<MultiModelSyncOutcome> RunFrozenAsync(
        OdooSyncPlan plan,
        Guid syncRunId,
        Guid connectorId,
        string organizationId,
        IOdooApiClient apiClient,
        int uid,
        string apiKey,
        string db,
        string? connectorTimezone,
        string? dateFormat,
        ConnectorRequestProvenance provenance,
        ConnectorEventTypeFence fence,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(fence);

        // The models, the fallback flag and the plan's warnings are the FROZEN ones coverage was decided on.
        var targetModels = plan.TargetModels;
        List<string> warnings = [.. plan.Warnings];
        var fallbackMode = plan.FallbackMode;

        var modelResults   = new List<OdooModelSyncResult>();
        var skippedModels  = new List<OdooSkippedModelResult>();
        var syncRunModels  = new List<OdooSyncRunModel>();

        var totalFetched    = 0;
        var totalDispatched = 0;
        var totalSkipped    = 0;
        var totalFailed     = 0;
        var totalInFlight   = 0;
        var fenceSuperseded = false;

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

            // Tenant-safe: the model's available fields from THIS tenant's snapshot, as frozen in the plan
            var availableFields = plan.AvailableFieldsFor(modelName);

            var modelStarted = DateTimeOffset.UtcNow;
            var scan = await RunModelAsync(
                syncRunId, connectorId, organizationId,
                apiClient, uid, apiKey, db,
                adapter, availableFields,
                connectorTimezone, dateFormat, provenance, fence, ct);

            var modelRun = scan.Run;
            syncRunModels.Add(modelRun with { StartedAt = modelStarted, FinishedAt = DateTimeOffset.UtcNow });
            warnings.AddRange(scan.Warnings);

            totalFetched    += modelRun.RecordsFetched;
            totalDispatched += modelRun.EventsDispatched;
            totalSkipped    += modelRun.DuplicatesSkipped;
            totalInFlight   += scan.InFlight;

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

            // A "failed" model with 0 failed records means the fetch itself failed.
            // Count it as 1 failure so the top-level status is never "success" when a model failed.
            totalFailed += modelRun.Status == "failed" && modelRun.FailedRecords == 0
                ? 1 : modelRun.FailedRecords;

            // RUNTIME EVENT-TYPE H1c-F3 — INGEST REFUSED THIS RUN'S FENCE. The run's admitted declaration is
            // superseded, so no later model runs under it: the run stops here, and the next run is admitted under
            // the current generation.
            if (scan.FenceSuperseded)
            {
                fenceSuperseded = true;
                break;
            }
        }

        // Persist per-model run details
        try
        {
            await historyRepository.SaveModelRunsAsync(syncRunModels, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Failed to persist model run details connector_id={ConnectorId} kind={Kind}",
                connectorId, OdooFailure.FromException(ex).Kind);
        }

        return new MultiModelSyncOutcome(
            TotalFetched:    totalFetched,
            TotalDispatched: totalDispatched,
            TotalSkipped:    totalSkipped,
            TotalFailed:     totalFailed,
            Models:          modelResults,
            SkippedModels:   skippedModels,
            Warnings:        warnings,
            FallbackMode:    fallbackMode)
        {
            TotalInFlight = totalInFlight,
            FenceSuperseded = fenceSuperseded,
        };
    }

    // ── Per-model sync ────────────────────────────────────────────────────────

    private sealed record ModelScan(OdooSyncRunModel Run, IReadOnlyList<string> Warnings, int InFlight)
    {
        /// <summary>H1c-F3: ingest refused the run's fence while this model ran; the run must stop.</summary>
        public bool FenceSuperseded { get; init; }
    }

    private async Task<ModelScan> RunModelAsync(
        Guid syncRunId, Guid connectorId, string organizationId,
        IOdooApiClient apiClient, int uid, string apiKey, string db,
        IOdooModelSyncAdapter adapter, IReadOnlySet<string> availableFields,
        string? connectorTimezone, string? dateFormat,
        ConnectorRequestProvenance provenance,
        ConnectorEventTypeFence fence,
        CancellationToken ct)
    {
        var modelName   = adapter.ModelName;
        var started     = DateTimeOffset.UtcNow;
        var budgetStart = _clock.GetUtcNow();
        var warnings    = new List<string>();

        // ── STATE OWNERSHIP ───────────────────────────────────────────────────
        // The model-state generation this run owns: none until the state is read, then the observed absence or the
        // version read, then the version each successful compare-and-set returns — and none again, for good, once a
        // compare-and-set is lost or a write's outcome is unknown. The completion write uses exactly this.
        var ownership = OdooModelStateOwnership.Lost;

        ModelScan Finish(string status, int fetched, int dispatched, int duplicates, int failed, int inFlight,
            string? error, string? skippedReason = null)
            => new(new OdooSyncRunModel(
                    SyncRunId: syncRunId, OrganizationId: organizationId,
                    ConnectorId: connectorId, ModelName: modelName,
                    Status: status, RecordsFetched: fetched, EventsDispatched: dispatched,
                    DuplicatesSkipped: duplicates, FailedRecords: failed, SkippedReason: skippedReason,
                    StartedAt: started, FinishedAt: DateTimeOffset.UtcNow, Error: error,
                    StateOwnership: ownership),
                warnings, inFlight);

        // ── JSON-2 FAILS CLOSED ───────────────────────────────────────────────
        if (!OdooPagedExtraction.IsVerifiedFor(apiClient.ApiMode))
        {
            logger.LogWarning(
                "Odoo paged extraction refused for an unverified API mode model={Model} connector_id={ConnectorId}",
                modelName, connectorId);
            return Finish("failed", 0, 0, 0, 0, 0, OdooPagedExtraction.UnverifiedModeReason);
        }

        // ── THE SOURCE WATERMARK ──────────────────────────────────────────────
        // Only incremental models own a watermark. last_successful_sync_at is informational and is never read
        // as a cursor. A watermark that is absent, NULL or not in the approved shape means full current-state
        // reconciliation (H1): no write_date lower bound at all.
        var incremental = adapter.SupportsIncrementalSync;
        OdooModelSyncState? state = null;
        DateTime? watermark = null;
        try
        {
            state = await historyRepository.GetModelSyncStateAsync(organizationId, connectorId, modelName, ct);
            ownership = state is null
                ? OdooModelStateOwnership.Absent
                : OdooModelStateOwnership.AtVersion(state.Version, state.LastSeenWriteDate);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(
                "Could not read model sync state model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailure.FromException(ex).Kind);
            // A full-snapshot model needs no cursor to read its source, so it continues — owning no generation, it
            // writes no completion state. An incremental model cannot choose its window without the watermark.
            if (incremental)
                return Finish("failed", 0, 0, 0, 0, 0, "The model's sync state could not be read; the model was not synced.");
        }

        if (incremental)
        {
            if (state?.LastSeenWriteDate is not null)
            {
                if (OdooSourceTime.TryParseWatermark(state.LastSeenWriteDate, out var trusted))
                {
                    watermark = trusted;
                }
                else
                {
                    // The raw value is deliberately not logged or echoed.
                    logger.LogWarning(
                        "Stored Odoo source watermark is not in the approved format; reconciling from scratch " +
                        "model={Model} connector_id={ConnectorId}", modelName, connectorId);
                    warnings.Add(
                        $"Model '{modelName}': the stored source position was not in the expected format and was " +
                        "ignored; a full current-state reconciliation runs.");
                }
            }
        }

        var reconciling = incremental && watermark is null;
        DateTime? lower = watermark?.Add(-WatermarkOverlap);

        var source = new OdooScanSource(
            apiClient, db, uid, apiKey, modelName,
            OdooPagedExtraction.WithScanFields(adapter.BuildFieldList(availableFields)));

        // ── THE MODEL BUDGET, AS A TOKEN (Item 11, O2b) ───────────────────────
        //
        // O1 checks the 10-minute budget BETWEEN pages, which cannot bound work already in flight: one page of
        // 200 rows, each dispatching to ingest, used to be able to run far past it. The same budget is therefore
        // also a token, linked to the caller's: every source exchange and every ingest dispatch links its own
        // category deadline to it, so the effective bound is min(category deadline, remaining budget) and no
        // single exchange can outlive the model. Database work keeps the caller's token — a state write must not
        // be abandoned half-way merely because the source ran slowly.
        using var modelBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        modelBudget.CancelAfter(_limits.ModelTimeBudget);
        var sourceCt = modelBudget.Token;
        var budgetExhausted = false;

        // ── THE SOURCE-DERIVED CUTOFF ─────────────────────────────────────────
        OdooCutoffProbe probe;
        try
        {
            probe = await OdooWindowScanner.ProbeAsync(source, lower, upperExclusive: null, sourceCt);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The model budget expired during the probe: Orqentra ran out of its own time, which is not a
            // statement about Odoo. No progress was possible, so the model simply stops.
            warnings.Add(
                $"Model '{modelName}': the sync stopped at the time budget before it could read anything; it " +
                "resumes on the next sync.");
            return Finish("failed", 0, 0, 0, 0, 0, null);
        }

        if (!probe.Success)
        {
            // The probe's own closed stop reason is the log property; its Error is already one of the
            // fixed catalog sentences, and that sentence is what the model run persists.
            logger.LogWarning(
                "Odoo cutoff probe failed model={Model} connector_id={ConnectorId} stop={Stop}",
                modelName, connectorId, probe.Failure);
            return Finish("failed", 0, 0, 0, 0, 0, probe.Error);
        }

        // Nothing at or after the lower bound: a clean, zero-row window. No watermark is invented.
        if (probe.Cutoff is not { } cutoff)
            return Finish("success", 0, 0, 0, 0, 0, null);

        var scanner = new OdooWindowScanner(source, lower, cutoff, _limits, _clock, budgetStart);
        var prefix  = new OdooTerminalPrefix();

        long? version          = state?.Version;
        DateTime? persisted    = watermark;
        var watermarkAdvanced  = false;
        var casLost            = false;
        string? stateWriteError = null;

        var fetched    = 0;
        var dispatched = 0;
        var duplicates = 0;
        var failed     = 0;
        var inFlight   = 0;
        var fenceSuperseded = false;

        try
        {
        await foreach (var batch in scanner.ReadAsync(sourceCt))
        {
            foreach (var row in batch.Rows)
            {
                ct.ThrowIfCancellationRequested();
                fetched++;

                // The run's ONE frozen fence, for every row of every page: never re-read here.
                var outcome = await ProcessRowAsync(
                    connectorId, organizationId, adapter, row.Record,
                    connectorTimezone, dateFormat, provenance, fence, ct, sourceCt);

                switch (outcome)
                {
                    case RowOutcome.Dispatched:          dispatched++; break;
                    case RowOutcome.DispatchedUnconfirmed: dispatched++; break;
                    case RowOutcome.AlreadyDispatched:   duplicates++; break;
                    case RowOutcome.InFlight:            inFlight++;   break;
                    case RowOutcome.Failed:              failed++;     break;
                    case RowOutcome.FenceRejected:       failed++; fenceSuperseded = true; break;
                }

                prefix.Observe(row.Second, outcome is RowOutcome.Dispatched or RowOutcome.AlreadyDispatched);

                // H1c-F3 - the run is superseded: no later row is sent under this fence.
                if (fenceSuperseded) break;
            }

            // The page is abandoned with NO watermark write: the cursor stays where the last persisted terminal
            // prefix left it, so the refused record (and anything after it) is read again by the next run.
            if (fenceSuperseded) break;

            if (batch.ClosesThrough is { } closed)
                prefix.CloseThrough(closed);

            if (!incremental || prefix.ClosedTerminalThrough is not { } candidate
                || (persisted is { } p && candidate <= p))
                continue;

            // ── WATERMARK CAS (O1a primitives) ─────────────────────────────
            var write = new OdooModelStateWrite(
                LastSuccessfulSyncAt: state?.LastSuccessfulSyncAt,
                LastSeenWriteDate:    OdooSourceTime.ToSource(candidate),
                LastRunId:            syncRunId,
                Status:               WatermarkProgressStatus);
            long? written;
            try
            {
                // Absent when read: first writer only, never a fallback update.
                written = version is { } expected
                    ? await historyRepository.TryAdvanceModelSyncStateAsync(
                        organizationId, connectorId, modelName, expected, write, ct)
                    : await historyRepository.TryInsertModelSyncStateAsync(
                        organizationId, connectorId, modelName, write, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Could not write the Odoo source watermark model={Model} connector_id={ConnectorId} kind={Kind}",
                    modelName, connectorId, OdooFailureKind.StateWriteFailed);
                stateWriteError = OdooFailureMessages.StateWriteFailed;
                ownership = OdooModelStateOwnership.Lost;   // the write's outcome is unknown
                break;
            }

            if (written is null)
            {
                // Another sync or a reset moved this model's state. Stop; never retry blindly or overwrite.
                logger.LogWarning(
                    "Odoo source watermark lost its version check; stopping the model model={Model} " +
                    "connector_id={ConnectorId}", modelName, connectorId);
                ownership = OdooModelStateOwnership.Lost;   // for good: never reacquired during completion
                casLost = true;
                break;
            }

            version           = written;
            persisted         = candidate;
            watermarkAdvanced = true;
            ownership         = OdooModelStateOwnership.AtVersion(written.Value, OdooSourceTime.ToSource(candidate));
        }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // ORQENTRA'S OWN BUDGET, NOT AN ODOO FAULT. The model budget ended an exchange in flight, which is
            // exactly what O1 reports when the budget is caught between pages — same status, same warning, no
            // source-health failure, and the terminal prefix already persisted stands.
            budgetExhausted = true;
        }

        // ── STATUS (first matching rule) ──────────────────────────────────────
        var progress = dispatched > 0 || watermarkAdvanced;
        string status;
        string? error = null;
        string? skippedReason = null;

        if (fenceSuperseded)
        {
            // H1c-F3: a closed reason, never the generation; not a source failure and not a mapping fault.
            logger.LogWarning(
                "Odoo sync stopped: ingest refused the run's event-type fence model={Model} connector_id={ConnectorId}",
                modelName, connectorId);
            return Finish("failed", fetched, dispatched, duplicates, failed, inFlight,
                ConnectorEventTypeFenceMessages.Superseded) with { FenceSuperseded = true };
        }

        switch (scanner.Stop)
        {
            case OdooScanStop.CohortCeiling:
                status = "failed";
                error  = scanner.Error;
                break;
            case OdooScanStop.SourceError or OdooScanStop.ProtocolError:
                status = progress ? "partial_success" : "failed";
                error  = scanner.Error;
                break;
            default:
                if (stateWriteError is not null)
                {
                    status = progress ? "partial_success" : "failed";
                    error  = stateWriteError;
                }
                else if (casLost)
                {
                    status = progress ? "partial_success" : "skipped";
                    if (!progress) skippedReason = SkipReason.Contention;
                    warnings.Add(
                        $"Model '{modelName}': another sync or a reset changed this model's state; this run " +
                        "stopped the model without overwriting it.");
                }
                else if (scanner.Stop is OdooScanStop.PageCeiling or OdooScanStop.TimeBudget || budgetExhausted)
                {
                    status = "partial_success";
                    var limit = scanner.Stop == OdooScanStop.PageCeiling ? "page ceiling" : "time budget";
                    warnings.Add(reconciling
                        ? $"Model '{modelName}': current-state reconciliation is incomplete ({limit} reached); it " +
                          "resumes from the last recorded source position on the next sync."
                        : $"Model '{modelName}': the sync stopped at the {limit}; the remaining changes resume on " +
                          "the next sync.");
                }
                else if (scanner.Stop == OdooScanStop.Complete && !prefix.Broken)
                {
                    status = "success";
                }
                else if (progress)
                {
                    status = "partial_success";
                }
                else if (failed > 0)
                {
                    status = "failed";
                }
                else
                {
                    status = "skipped";
                    skippedReason = SkipReason.Contention;
                }
                break;
        }

        if (inFlight > 0)
            warnings.Add(
                $"Model '{modelName}': {inFlight} record(s) were being dispatched by another worker and were left " +
                "to it; the source position did not move past them.");
        else if (prefix.Broken && status != "failed")
            warnings.Add(
                $"Model '{modelName}': the source position is held at the first record that did not finish; later " +
                "records were still processed and will be replayed safely.");

        return Finish(status, fetched, dispatched, duplicates, failed, inFlight, error, skippedReason);
    }

    // ── One record (O1a ownership, unchanged) ─────────────────────────────────

    private enum RowOutcome
    {
        /// <summary>Dispatched and marked with this worker's token: terminal.</summary>
        Dispatched,
        /// <summary>Delivered, but this worker's mark did not land and the claim is not confirmed dispatched.</summary>
        DispatchedUnconfirmed,
        /// <summary>Already dispatched before this attempt: terminal.</summary>
        AlreadyDispatched,
        /// <summary>Owned by another live worker: not terminal.</summary>
        InFlight,
        /// <summary>Mapping, claim, dispatch or mark failure: not terminal.</summary>
        Failed,
        /// <summary>
        /// H1c-F3: ingest refused the run's event-type fence. Definitely not sent, so the claim was released; not
        /// terminal for the record, but terminal for the RUN - nothing more is sent under this fence.
        /// </summary>
        FenceRejected,
    }

    /// <summary>
    /// One record. <paramref name="ct"/> owns the claim and the marks — database work O1 must be able to finish
    /// — while <paramref name="dispatchCt"/> is the same token clamped by the model budget (Item 11, O2b), so a
    /// slow ingest cannot run past the model's own time.
    /// </summary>
    private async Task<RowOutcome> ProcessRowAsync(
        Guid connectorId, string organizationId,
        IOdooModelSyncAdapter adapter, IReadOnlyDictionary<string, object?> record,
        string? connectorTimezone, string? dateFormat,
        ConnectorRequestProvenance provenance,
        ConnectorEventTypeFence fence,
        CancellationToken ct, CancellationToken dispatchCt)
    {
        var modelName = adapter.ModelName;

        AdapterEvent? mapped;
        try
        {
            mapped = adapter.MapRecord(
                record, connectorId.ToString(), organizationId,
                connectorTimezone, dateFormat);
        }
        catch (Exception)
        {
            // THE ONE PLACE A SOURCE RECORD COULD HAVE REACHED A SINK. The adapter contract forbids throwing,
            // so this is defensive — but a mapper that DID throw would throw a framework exception whose text
            // quotes the value that failed to parse, which is tenant business data. The kind is enough.
            logger.LogWarning(
                "MapRecord threw model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailureKind.MappingFailed);
            return RowOutcome.Failed;
        }

        if (mapped is null)
            return RowOutcome.Failed;

        var key = ComputeIdempotencyKey(
            organizationId, connectorId.ToString(),
            modelName, mapped.RecordId, mapped.EventType, mapped.WriteDate);

        ct.ThrowIfCancellationRequested();

        // ── OWNERSHIP (O1a) ──────────────────────────────────────────────────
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
                "Claim failed model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailure.FromException(ex).Kind);
            return RowOutcome.Failed;
        }

        // Not acquired: already dispatched (terminal), or held by another live owner (not terminal).
        if (!claim.IsAcquired)
            return claim.Status == OdooClaimAcquisitionStatus.AlreadyDispatched
                ? RowOutcome.AlreadyDispatched
                : RowOutcome.InFlight;

        var claimToken = claim.ClaimToken!.Value;

        // ── THE RAW EVENT, DECOMPOSED FROM THE ENVELOPE THE ADAPTER ALREADY BUILT (Item 11, O3c) ──
        //
        // NOTHING HERE RE-AUTHORS AN EVENT. OdooModelAdapters.BuildBaseEvent already produces the COMPLETE
        // seven-field ingest envelope, and this orchestrator used to POST that document verbatim, so
        // convergence lifts its fields out rather than mapping them again. See TryDecompose for why
        // event_time and payload travel as TEXT and as a JsonObject.
        //
        // A SHAPE FAILURE HERE IS A MAPPING FAULT, AND IT IS PROVABLY NEVER SENT. It is reached before the
        // dispatcher is called at all, so the claim is released with the same fenced write an affirmative
        // non-delivery proof uses — the record retries on the very next run instead of waiting out a lease
        // for a dispatch that never happened.
        var envelope = JsonSerializer.SerializeToElement(mapped.Payload, JsonOpts);
        if (!TryDecompose(envelope, organizationId, connectorId, out var rawEvent))
        {
            logger.LogWarning(
                "Could not decompose a mapped event model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailureKind.MappingFailed);
            await MarkFailedOrReportLossAsync(
                organizationId, connectorId, key, claimToken, modelName, mapped.RecordId, ct);
            return RowOutcome.Failed;
        }

        // ── THE DISPATCH, THROUGH THE SHARED BOUNDARY ────────────────────────
        //
        // ONE CALL IS EXACTLY ONE HTTP ATTEMPT, and everything beneath it belongs to the dispatcher now: the
        // destination, the single 15-second deadline, the exact-202 rule, the delivery classification and the
        // zero-body-read discipline. dispatchCt is still the model budget's token, so the effective bound is
        // unchanged — min(dispatcher deadline, remaining model budget) — and a stalled ingest still cannot
        // hold one record, and with it one claim, open indefinitely.
        ConnectorDispatchResult dispatch;
        try
        {
            dispatch = await dispatcher.DispatchAsync(rawEvent, fence, provenance, dispatchCt);
        }
        catch (ConnectorDispatchCanceledException cancel)
        {
            // CANCELLED, AND THE BOUNDARY SAYS WHETHER ANYTHING WENT OUT (Item 11, O3a/O3c).
            //
            // THIS REPLACED A COARSE PRE-SEND CHECK. Before convergence this orchestrator tested both tokens
            // ITSELF immediately before calling the transport, because the Odoo transport could not tell it
            // where a cancellation landed relative to the send. That check could only ever approximate the
            // boundary — it ran before the call, so anything cancelled between the check and SendAsync being
            // entered was classified as ambiguous although nothing had been transmitted. The dispatcher makes
            // that same determination at the ONE point where it is knowable, and reports it here.
            //
            // The certainty is the whole authority and there is no Outcome to consult: a cancellation is not a
            // verdict about the event, so the exception carries none. DefinitelyNotSent means the send was
            // never entered, which is affirmative proof, and the claim is released with a fresh bounded
            // cleanup token — leaving it owned would make the next run wait out a 15-minute lease for a record
            // nobody ever tried to send. PossiblyDelivered means the send HAD been entered, so the claim stays
            // owned for lease recovery rather than being falsely released.
            //
            // EITHER WAY THE CANCELLATION PROPAGATES. It is never converted into a RowOutcome: a caller that
            // stopped us, or a model budget that expired, is classified by RunModelAsync exactly as before.
            if (cancel.Certainty == ConnectorDeliveryCertainty.DefinitelyNotSent)
                await ReleaseUnstartedClaimAsync(organizationId, connectorId, key, claimToken, modelName);

            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || dispatchCt.IsCancellationRequested)
        {
            // A cancellation that did not come from the dispatcher's own classification carries no proof, so
            // delivery is ambiguous: the claim is deliberately left claimed for lease recovery rather than
            // falsely marked failed, and the cancellation propagates for the caller to classify.
            throw;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // THE DISPATCHER ALREADY CLASSIFIES EVERY TRANSPORT FAILURE INTO A RESULT, so reaching here means
            // something outside that contract threw — the fail-closed event_time/payload validation, or a
            // fault this boundary does not model. Nothing was proven about delivery, so the conservative
            // reading is the only honest one: the claim stays OWNED and the lease decides when it is retried.
            // The exception object never reaches the log; only the kind does.
            logger.LogError(
                "Dispatch threw model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailure.FromException(ex).Kind);
            return RowOutcome.Failed;
        }

        // ── ACKNOWLEDGED IS THE CLOSED PAIR, AND NOTHING ELSE IS A VERDICT ───
        //
        // Success here writes a TERMINAL 'dispatched' row — the one state O1 never reclaims — so the authority
        // is Outcome AND Certainty together, never IsAccepted and never the outcome alone. Accepted is the
        // PRE-EXISTING ZERO value of its enum, so default(ConnectorDispatchResult) reads as an acceptance
        // carrying a null message; requiring Acknowledged alongside it means a value nothing decided can never
        // close a record. See IsAcknowledged.
        if (IsAcknowledged(dispatch))
        {
            bool marked;
            try
            {
                marked = await historyRepository.MarkDispatchedAsync(
                    organizationId, connectorId, key, claimToken, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // The mark itself failed (a database error). Counted as a failed record, exactly as before
                // O1a - but the claim is NOT marked failed on a guess: it stays owned and the lease recovers it.
                logger.LogError(
                    "Marking dispatched failed model={Model} connector_id={ConnectorId} kind={Kind}",
                    modelName, connectorId, OdooFailure.FromException(ex).Kind);
                return RowOutcome.Failed;
            }

            if (marked)
                return RowOutcome.Dispatched;

            // Ownership was lost before the mark. Terminal only if somebody else finished this version.
            var current = await ReportLostOwnershipAsync(
                organizationId, connectorId, key, modelName, mapped.RecordId, ct);
            return current == OdooClaimState.Dispatched
                ? RowOutcome.Dispatched
                : RowOutcome.DispatchedUnconfirmed;
        }

        // ── NOT ACKNOWLEDGED: RELEASE ONLY ON THE OTHER CLOSED PAIR ──────────
        //
        // Releasing a claim makes the record immediately re-dispatchable, and duplicate suppression downstream
        // is a one-hour Redis window rather than an exactly-once guarantee. So a release demands AFFIRMATIVE
        // PROOF of non-delivery, and the complete production-valid pair is what that proof looks like:
        // TransientFailed together with DefinitelyNotSent is the dispatcher's shape for "this attempt
        // transmitted nothing, and a later attempt may succeed" — reached from the transport classifier and,
        // since Item 12 S5a, from a transient failure to obtain an ingest service token BEFORE any request
        // existed. It is NOT the only DefinitelyNotSent shape: S5a's ProtocolFailedBeforeSend also carries
        // DefinitelyNotSent, but it blames the DEPLOYMENT, and this predicate reads BOTH fields, so it retains.
        //
        // CERTAINTY ALONE WOULD NOT DO. The public result type permits pairs no factory produces — most
        // dangerously Accepted + DefinitelyNotSent, and default(...) which is Accepted + PossiblyDelivered. A
        // predicate reading certainty by itself would treat a CONTRADICTORY value as proof of non-delivery and
        // release a live claim on it. Requiring both fields means every contradictory pair falls through to the
        // ambiguous branch below and RETAINS, which is the direction it is safe to be wrong in.
        // -- H1c-F3: THE RUN'S FENCE WAS REFUSED - DEFINITELY NOT SENT, AND THE RUN STOPS --
        //
        // The ingest contract refuses a superseded fence BEFORE any raw publish, so this is affirmative proof of
        // non-delivery: the claim is released with the same fenced write as the never-sent pair below, and the
        // record is re-dispatchable by the next run, under the current generation. It is never retried here - a
        // resend under the same frozen fence would be refused identically - and it is not a source failure.
        if (IsFenceRejected(dispatch))
        {
            logger.LogWarning(
                "Ingest refused the run's event-type fence model={Model} connector_id={ConnectorId}",
                modelName, connectorId);
            await MarkFailedOrReportLossAsync(
                organizationId, connectorId, key, claimToken, modelName, mapped.RecordId, ct);
            return RowOutcome.FenceRejected;
        }

        if (IsProvablyNeverSent(dispatch))
        {
            logger.LogWarning(
                "Dispatch provably never reached ingest model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailureKind.IngestNotAcknowledged);
            await MarkFailedOrReportLossAsync(
                organizationId, connectorId, key, claimToken, modelName, mapped.RecordId, ct);
            return RowOutcome.Failed;
        }

        // ── AMBIGUOUS: NOTHING IS WRITTEN, AND THE LEASE DECIDES ─────────────
        //
        // Everything else lands here — every non-202 the dispatcher classified, the dispatcher's own deadline,
        // every PossiblyDelivered, and every contradictory pair the public type permits but no factory
        // produces. A received answer cannot establish non-delivery: ingest has no try/catch around its
        // producer, and the address may traverse a gateway that synthesises a status, so a code proves only
        // that SOME endpoint answered. The record is COUNTED as failed because it is not confirmed, the row
        // keeps status = 'claimed' with this worker's token, and the 15-minute lease decides when it is retried.
        //
        // THE HTTP STATUS IS NO LONGER LOGGED HERE BECAUSE IT IS NO LONGER KNOWN HERE. The dispatcher owns the
        // transport and logs the status at its own boundary; duplicating it would be the only way this line
        // could leak transport detail. The dispatcher's Message, its outcome names and its certainty names are
        // deliberately never surfaced.
        logger.LogWarning(
            "Dispatch was not acknowledged model={Model} connector_id={ConnectorId} kind={Kind} — delivery is " +
            "ambiguous, so the claim is left for lease recovery",
            modelName, connectorId, OdooFailureKind.IngestNotAcknowledged);
        return RowOutcome.Failed;
    }

    /// <summary>
    /// ITEM 11, O3c — THE ONLY ACKNOWLEDGED-SUCCESS AUTHORITY, AS A CLOSED PAIR.
    ///
    /// <see cref="ConnectorDispatchResult.IsAccepted"/> and a bare <c>Outcome == Accepted</c> are both
    /// deliberately unused here. <see cref="ConnectorDispatchOutcome.Accepted"/> is the PRE-EXISTING ZERO value
    /// of its enum, so <c>default(ConnectorDispatchResult)</c> reads as an acceptance carrying a null message —
    /// and an acceptance in this orchestrator writes a TERMINAL <c>dispatched</c> row that O1's lease never
    /// reclaims. Requiring <see cref="ConnectorDeliveryCertainty.Acknowledged"/> alongside it means a value
    /// nothing decided cannot close a record.
    ///
    /// Duplicated deliberately rather than shared with Backfill: this slice does not reopen the just-closed
    /// O3b production path, and permanent tests on both sides — not a shared helper — are what keep them equal.
    /// </summary>
    private static bool IsAcknowledged(ConnectorDispatchResult dispatch)
        => dispatch.Outcome   == ConnectorDispatchOutcome.Accepted
        && dispatch.Certainty == ConnectorDeliveryCertainty.Acknowledged;

    /// <summary>
    /// ITEM 11, O3c — THE ONLY RESULT-BASED SAFE-RELEASE AUTHORITY, ALSO A CLOSED PAIR.
    ///
    /// WHAT RELEASING COSTS IF IT IS WRONG. A released claim is immediately re-dispatchable, and downstream
    /// duplicate suppression is a finite Redis window rather than an exactly-once guarantee. A false "never
    /// sent" therefore publishes an event the platform already holds, while a false "ambiguous" costs one
    /// lease of delay — so the bar is AFFIRMATIVE EVIDENCE, and anything short of it retains.
    ///
    /// WHY BOTH FIELDS. <see cref="ConnectorDeliveryCertainty.DefinitelyNotSent"/> reaches a result through two
    /// factories. <see cref="ConnectorDispatchResult.TransientFailed"/> carries it for the transport
    /// classifier's verdict and — since Item 12 S5a — for a transient failure to obtain an ingest service
    /// token, or the dispatch deadline expiring while one was being obtained, before any request existed.
    /// <see cref="ConnectorDispatchResult.ProtocolFailedBeforeSend"/> (S5a, frozen D5) carries it with
    /// <see cref="ConnectorDispatchOutcome.ProtocolFailed"/> for a DEPLOYMENT failure proven before the send;
    /// that pair deliberately RETAINS here, so the claim waits for its lease while the deployment is fixed.
    /// The release shape is therefore exactly TransientFailed + DefinitelyNotSent. The public record struct
    /// also PERMITS pairs nothing constructs — <c>Accepted + DefinitelyNotSent</c> most dangerously of all —
    /// and a predicate reading certainty alone would accept such a contradictory value as proof and release a
    /// live claim on it. Reading both fields makes every other pair fall through to the ambiguous branch,
    /// which retains: the safe direction.
    ///
    /// THE PROOF ITSELF IS THE DISPATCHER'S, AND IT IS NARROW. A failed name resolution, a connect attempt the
    /// operating system refused, or a request that was never built cannot have written an application byte.
    /// Our own deadline AFTER the send is emphatically NOT that — it fires because no RESPONSE arrived, and
    /// ingest answers 202 only after its publish resolves, so a slow answer is indistinguishable from a lost
    /// one and classifies as PossiblyDelivered.
    /// </summary>
    private static bool IsProvablyNeverSent(ConnectorDispatchResult dispatch)
        => dispatch.Outcome   == ConnectorDispatchOutcome.TransientFailed
        && dispatch.Certainty == ConnectorDeliveryCertainty.DefinitelyNotSent;

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 - THE FENCE-REFUSAL AUTHORITY, ALSO A CLOSED PAIR: FenceRejected together with
    /// DefinitelyNotSent, the only pair <see cref="ConnectorDispatchResult.FenceRejected"/> produces. A
    /// contradictory value falls through to the ambiguous branch and retains, the safe direction.
    /// </summary>
    private static bool IsFenceRejected(ConnectorDispatchResult dispatch)
        => dispatch.Outcome   == ConnectorDispatchOutcome.FenceRejected
        && dispatch.Certainty == ConnectorDeliveryCertainty.DefinitelyNotSent;

    /// <summary>
    /// ITEM 11, O3c — THE ADAPTER'S ENVELOPE, SPLIT INTO THE GENERIC CONTRACT WITHOUT REWRITING IT.
    ///
    /// WHY THIS IS A DECOMPOSITION AND NOT A MAPPING. <c>OdooModelAdapters.BuildBaseEvent</c> already produces
    /// the COMPLETE seven-field ingest envelope, and this orchestrator used to POST it verbatim. So nothing
    /// here authors an event: every value is lifted out of the envelope the adapter already built, and the two
    /// that carry ingest identity are lifted as TEXT rather than re-derived.
    ///
    /// <c>event_time</c> IS IDENTITY, NOT FORMATTING. orqentra-ingest hashes the string VERBATIM, and Odoo
    /// emits two spellings of the same instant — the <c>iso8601_with_timezone</c> branch renders a
    /// <see cref="DateTime"/> and ends in <c>Z</c>, every other branch and both fallbacks render a
    /// <see cref="DateTimeOffset"/> and end in <c>+00:00</c>. Which appears depends on which parser branch ran,
    /// not on the instant, so re-formatting the typed value would silently re-identify events. The original
    /// text therefore travels as <c>EventTimeWire</c>, where O3a proves it bounded, exactly ISO-8601,
    /// explicitly UTC and the SAME INSTANT as <c>EventTime</c> before it is emitted.
    ///
    /// <c>payload</c> IS IDENTITY TOO, AND ORDER IS PART OF IT. Ingest hashes <c>JSON.stringify(payload)</c> of
    /// the PARSED object, so property order and explicit nulls are load-bearing bytes.
    /// <see cref="JsonObject.Create(JsonElement, JsonNodeOptions?)"/> keeps the document's own order and each
    /// value's raw representation, so no number is reformatted and no null is dropped.
    ///
    /// Returns false when the envelope is not the shape this connector guarantees, which is a MAPPING fault and
    /// is classified as one by the caller — never a delivery outcome, because nothing was sent.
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

        // ROUNDTRIP, NOT ASSUME-UNIVERSAL. The typed instant must agree with the preserved text to the TICK or
        // O3a refuses the pair, so it is parsed from that exact text rather than re-derived from anything else.
        // A value the adapter's own normalizer could not have produced fails closed here.
        if (!DateTimeOffset.TryParse(
                wire, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var instant))
        {
            return false;
        }

        rawEvent = new ConnectorRawEvent
        {
            // TRUSTED EXECUTION STATE, NOT THE ENVELOPE, for the two identity fields the platform owns. The
            // caller already proved this connector instance's ownership before this orchestrator ran, so the
            // exact instance id is authoritative here; re-reading them from the mapped document would make a
            // mapper bug a tenant-isolation bug, and re-resolving by source_system would lose the instance
            // entirely for an organization that owns several Odoo connectors.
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
                "Marking failed did not complete model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailure.FromException(ex).Kind);
            return;
        }

        if (!marked)
            await ReportLostOwnershipAsync(organizationId, connectorId, key, modelName, recordId, ct);
    }

    /// <summary>
    /// A fenced mark affected zero rows: this worker no longer owns the claim. It re-reads the row only to
    /// say WHY, and never writes. Dispatched means somebody finished it; anything else means it is not
    /// this worker's and not finished. Duplicate delivery is possible and acceptable; a stale overwrite is
    /// not, and cannot happen. An unreadable state is reported as <see cref="OdooClaimState.Absent"/>, which
    /// is never terminal.
    /// </summary>
    private async Task<OdooClaimState> ReportLostOwnershipAsync(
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
                "connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailure.FromException(ex).Kind);
            return OdooClaimState.Absent;
        }

        logger.LogWarning(
            "Odoo claim ownership lost before the mark — nothing was overwritten current_state={State} " +
            "model={Model} connector_id={ConnectorId}",
            state, modelName, connectorId);
        return state;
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
                "model={Model} connector_id={ConnectorId} kind={Kind}",
                modelName, connectorId, OdooFailure.FromException(ex).Kind);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────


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
    bool                             FallbackMode)
{
    /// <summary>
    /// Records held by another live worker. Not terminal, so NOT counted as duplicates — and not a public field;
    /// it surfaces only through warnings.
    /// </summary>
    public int TotalInFlight { get; init; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 - ingest refused this run's event-type fence, and the run stopped. The run fails
    /// with the closed superseded reason; it is not a source failure and writes no connector health.
    /// </summary>
    public bool FenceSuperseded { get; init; }

    /// <summary>
    /// THE RUN STATUS (Item 11, O1b). Models skipped for having no adapter are not enabled and do not count.
    /// success only if every enabled model succeeded; skipped when every enabled model was skipped for
    /// contention; failed when every non-skipped model failed and nothing was dispatched; partial_success
    /// otherwise. A run with no enabled model at all has nothing left undone and is success.
    /// </summary>
    public string DecideRunStatus()
    {
        // H1c-F3: a superseded run is aborted, whatever it achieved before the refusal.
        if (FenceSuperseded) return "failed";

        var statuses = Models.Select(m => m.Status)
            .Concat(SkippedModels.Where(s => s.Reason == SkipReason.Contention).Select(_ => "skipped"))
            .ToList();

        if (statuses.Count == 0 || statuses.All(s => s == "success")) return "success";
        if (statuses.All(s => s == "skipped")) return "skipped";

        var attempted = statuses.Where(s => s != "skipped").ToList();
        if (attempted.All(s => s == "failed") && TotalDispatched == 0) return "failed";
        return "partial_success";
    }
}
