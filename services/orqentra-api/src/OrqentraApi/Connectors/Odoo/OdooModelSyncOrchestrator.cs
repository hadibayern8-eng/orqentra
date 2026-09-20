using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Connectors.Odoo.Outbound;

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
/// </summary>
public sealed class OdooModelSyncOrchestrator(
    IOdooSyncHistoryRepository historyRepository,
    IOdooDiscoveryRepository   discoveryRepository,
    IHttpClientFactory         httpClientFactory,
    IConfiguration             configuration,
    ILogger<OdooModelSyncOrchestrator> logger,
    TimeProvider?              timeProvider   = null,
    OdooScanLimits?            scanLimits     = null,
    OdooHttpDeadlines?         httpDeadlines  = null,
    OdooResponseLimits?        responseLimits = null)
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

    /// <summary>The transport bounds (Item 11, O2b). Injected so a test can drive millisecond deadlines.</summary>
    private readonly OdooHttpDeadlines  _deadlines  = httpDeadlines  ?? OdooHttpDeadlines.Default;
    private readonly OdooResponseLimits _bodyLimits = responseLimits ?? OdooResponseLimits.Default;

    // ── Entry point ───────────────────────────────────────────────────────────

    /// <summary>
    /// Runs discovery-driven multi-model sync for one connector.
    /// Returns per-model results and aggregate counters.
    /// Never throws for a model-level failure — those are captured in results. A caller cancellation propagates.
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
        // ODOO OWNS ITS INGEST CLIENT (Item 11, O2b): an infinite client timeout, because every dispatch
        // carries its own explicit deadline. The shared "connector-ingest" client keeps the 15-second timeout
        // Business Central depends on and is deliberately left alone.
        var httpClient     = httpClientFactory.CreateClient(OdooIngestClient.Name);

        var totalFetched    = 0;
        var totalDispatched = 0;
        var totalSkipped    = 0;
        var totalFailed     = 0;
        var totalInFlight   = 0;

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
            var scan = await RunModelAsync(
                syncRunId, connectorId, organizationId,
                apiClient, uid, apiKey, db,
                adapter, availableFields,
                connectorTimezone, dateFormat,
                ingestBaseUrl, httpClient, ct);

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
        };
    }

    // ── Per-model sync ────────────────────────────────────────────────────────

    private sealed record ModelScan(OdooSyncRunModel Run, IReadOnlyList<string> Warnings, int InFlight);

    private async Task<ModelScan> RunModelAsync(
        Guid syncRunId, Guid connectorId, string organizationId,
        IOdooApiClient apiClient, int uid, string apiKey, string db,
        IOdooModelSyncAdapter adapter, IReadOnlySet<string> availableFields,
        string? connectorTimezone, string? dateFormat,
        string ingestBaseUrl, HttpClient httpClient,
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

        try
        {
        await foreach (var batch in scanner.ReadAsync(sourceCt))
        {
            foreach (var row in batch.Rows)
            {
                ct.ThrowIfCancellationRequested();
                fetched++;

                var outcome = await ProcessRowAsync(
                    connectorId, organizationId, adapter, row.Record,
                    connectorTimezone, dateFormat, ingestBaseUrl, httpClient, ct, sourceCt);

                switch (outcome)
                {
                    case RowOutcome.Dispatched:          dispatched++; break;
                    case RowOutcome.DispatchedUnconfirmed: dispatched++; break;
                    case RowOutcome.AlreadyDispatched:   duplicates++; break;
                    case RowOutcome.InFlight:            inFlight++;   break;
                    case RowOutcome.Failed:              failed++;     break;
                }

                prefix.Observe(row.Second, outcome is RowOutcome.Dispatched or RowOutcome.AlreadyDispatched);
            }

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
        string ingestBaseUrl, HttpClient httpClient,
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

        // ENDED BEFORE THE DISPATCH STARTED: the caller went away, or the model budget ran out, BEFORE a
        // single byte could be sent. Nothing was delivered and we know it, so the owned claim is released with
        // a fresh bounded cleanup token — leaving it owned would make the next run wait out a 15-minute lease
        // for a record nobody ever tried to send.
        if (ct.IsCancellationRequested || dispatchCt.IsCancellationRequested)
        {
            await ReleaseUnstartedClaimAsync(organizationId, connectorId, key, claimToken, modelName);
            ct.ThrowIfCancellationRequested();
            dispatchCt.ThrowIfCancellationRequested();
        }

        // -- THE DISPATCH, BOUNDED (Item 11, O2b) -----------------------------
        // ONE deadline covers DNS, connect, TLS, the request body and the response headers, and it starts
        // BEFORE the send. The token is the model budget's, so the effective bound is whichever of the two ends
        // first: a stalled ingest can no longer hold one record - and with it one claim - open indefinitely.
        OdooExchangeOutcome dispatch;
        try
        {
            var json = JsonSerializer.Serialize(mapped.Payload, JsonOpts);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{ingestBaseUrl}/v1/events")
            {
                Content = content,
            };

            dispatch = await OdooTransport.SendIngestAsync(
                httpClient, request, _deadlines.Ingest, OdooTransportMessages.IngestTimedOut, dispatchCt);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || dispatchCt.IsCancellationRequested)
        {
            // CANCELLED DURING THE DISPATCH - by the caller, or by the model's own time budget. Delivery is
            // ambiguous either way, so the claim is deliberately left claimed for lease recovery rather than
            // falsely marked failed, and the cancellation propagates for the caller to classify.
            throw;
        }
        catch (Exception ex)
        {
            // TWO VERY DIFFERENT FAILURES ARRIVE HERE, AND THEY MUST NOT SHARE AN OUTCOME.
            //
            // A FAILED NAME RESOLUTION, or a connect attempt the operating system itself refused, proves no
            // request byte was written. Delivery is IMPOSSIBLE, we know it, and the claim is marked failed so
            // the very next run retries it. That is also the common shape of "ingest is down", where making
            // every record wait out a 15-minute lease would stall the connector. See ProvablyNeverSent: the
            // proof is narrow on purpose, and anything it does not recognise stays ambiguous.
            //
            // OUR OWN 15-SECOND DEADLINE IS NOT THAT. It fires because no RESPONSE arrived in time, which says
            // nothing about whether the request was transmitted and accepted: ingest answers 202 after it has
            // enqueued, and a slow answer is indistinguishable from a lost one. Marking such a record failed
            // would record a fact we do not have AND make it immediately re-dispatchable — and duplicate
            // suppression downstream is a one-hour Redis window, not an exactly-once guarantee. So the claim
            // stays OWNED for lease recovery, exactly as for a cancellation mid-dispatch (O1a: a fenced claim
            // is never marked on a guess). The record is still COUNTED as failed, because it is not confirmed.
            // The DELIVERY classification is the operational fact here and it is unchanged. What is gone is
            // the exception's own text and the record id: a record identifier belongs in an event payload and
            // an idempotency preimage, not in an ordinary log line.
            // The kind is ALWAYS IngestNotAcknowledged on this path, never a source classification: a socket
            // error on the dispatch exchange is a platform-side fact, and calling it "Odoo unreachable" would
            // send an operator to the wrong system. The DELIVERY property carries the O2b proof separately.
            logger.LogError(
                "Dispatch threw model={Model} connector_id={ConnectorId} delivery={Delivery} kind={Kind}",
                modelName, connectorId,
                ProvablyNeverSent(ex) ? "impossible" : "ambiguous",
                OdooFailureKind.IngestNotAcknowledged);

            if (ProvablyNeverSent(ex))
                await MarkFailedOrReportLossAsync(organizationId, connectorId, key, claimToken, modelName, mapped.RecordId, ct);

            return RowOutcome.Failed;
        }

        // ── ACCEPTANCE IS EXACTLY 202, AND NOTHING ELSE IS A VERDICT ─────────
        //
        // The ingest endpoint answers 202 Accepted only AFTER its Kafka producer send has resolved, so that one
        // status is a positive acknowledgement that the raw event was enqueued. It is the only status this
        // connector may turn into a dispatched claim. A successful ingest body is never read: acceptance is the
        // status, and a body not read is one fewer unbounded stream.
        //
        // EVERY OTHER STATUS IS AMBIGUOUS — including the other 2xx codes, and including 4xx.
        //
        // It is tempting to read a 4xx as "rejected before anything was enqueued" and a 5xx as "the send
        // failed", and both readings are unsound here. The address is operator configuration and may traverse a
        // gateway that synthesises or rewrites a status, so a received code proves only that SOME HTTP endpoint
        // answered — not what the ingest service did. And ingest has no try/catch around its producer: a
        // rejected send surfaces as a 500 without proving the broker did not persist the batch, because a
        // request timeout can follow a successful write. Neither direction is evidence.
        //
        // So a non-202 writes NOTHING to the claim row. The record is counted as failed, the row keeps
        // status = 'claimed' with this worker's token, and the 15-minute lease decides when it is retried. That
        // is the same rule as for a timeout or a post-send reset: only affirmative proof of non-delivery
        // (ProvablyNeverSent) releases a claim.
        if (dispatch.Status != HttpStatusCode.Accepted)
        {
            // O2c: the STATUS stays, as a structured integer in a protected log, because it is the input the
            // exact-202 rule is decided from. The internal service that answered is not named, here or
            // anywhere a tenant can read.
            logger.LogWarning(
                "Dispatch was not acknowledged model={Model} connector_id={ConnectorId} status={Status} " +
                "kind={Kind} — delivery is ambiguous, so the claim is left for lease recovery",
                modelName, connectorId, (int)dispatch.Status, OdooFailureKind.IngestNotAcknowledged);
            return RowOutcome.Failed;
        }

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
        var current = await ReportLostOwnershipAsync(organizationId, connectorId, key, modelName, mapped.RecordId, ct);
        return current == OdooClaimState.Dispatched ? RowOutcome.Dispatched : RowOutcome.DispatchedUnconfirmed;
    }

    /// <summary>
    /// DID THIS DISPATCH PROVABLY NEVER REACH THE NETWORK?
    ///
    /// The bar is AFFIRMATIVE EVIDENCE that HTTP delivery was impossible, not an absence of evidence that it
    /// happened. Only that lets a record be marked failed and retried at once; everything else keeps its claim
    /// and waits for the lease, because a false "never sent" can duplicate an event that ingest already
    /// enqueued, while a false "ambiguous" only costs a delay.
    ///
    /// TWO PROOFS, AND NOTHING ELSE.
    ///
    /// 1. <see cref="HttpRequestError.NameResolutionError"/> — the name never resolved, so no destination
    ///    socket existed and no byte can have been written.
    ///
    /// 2. <see cref="HttpRequestError.ConnectionError"/> **together with a DIRECT
    ///    <see cref="SocketException"/>** whose code cannot occur once a connection exists. The enum alone is
    ///    NOT the proof: .NET documents it as a transport-level failure, which is broad enough to cover states
    ///    this code cannot distinguish, and a mapping that is true of one runtime is not a contract. The DIRECT
    ///    inner matters as much as the code — a connect failure surfaces the socket error itself, whereas a
    ///    connection lost AFTER the request was written arrives wrapped
    ///    (<c>ConnectionError → IOException → SocketException</c>), and that shape stays ambiguous no matter
    ///    which socket code is buried inside it.
    ///
    /// DELIBERATELY NOT PROOFS. <see cref="HttpRequestError.SecureConnectionError"/>: a TLS fault is usually a
    /// handshake, but nothing in the API guarantees it cannot arise once the stream is in use, and "usually"
    /// is not evidence. <see cref="HttpRequestError.ProxyTunnelError"/>: unreachable anyway, both Odoo clients
    /// set <c>UseProxy = false</c>, so a rule for it would be untested theory. Our own deadline, a protocol
    /// fault, an unknown error, and any future <see cref="HttpRequestError"/> value: ambiguous by default.
    /// </summary>
    private static bool ProvablyNeverSent(Exception ex) =>
        ex is not OdooTransportException
        && ex is HttpRequestException http
        && http.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => true,
            HttpRequestError.ConnectionError     => IsConnectAttemptFailure(http.InnerException),
            _                                    => false,
        };

    /// <summary>
    /// A socket error that CANNOT OCCUR ONCE A CONNECTION EXISTS, carried directly rather than wrapped. Two
    /// codes qualify, and each is argued from the protocol rather than from what a runtime happened to return:
    ///
    ///   * <see cref="SocketError.ConnectionRefused"/> — the peer's stack answered our SYN with a RST. The
    ///     connection never reached ESTABLISHED, so no application byte was ever handed to it. A reset of an
    ///     ESTABLISHED connection is a different code (<c>ConnectionReset</c>), which is not on this list.
    ///
    ///   * <see cref="SocketError.AddressNotAvailable"/> — the LOCAL endpoint could not be assigned (an
    ///     address that is not ours, or ephemeral ports exhausted). That fails at bind/connect, before any
    ///     destination is contacted at all.
    ///
    /// DELIBERATELY REMOVED after review: <c>HostUnreachable</c> and <c>NetworkUnreachable</c>. They are ICMP
    /// derived, and the socket API permits them on a SEND over an already-connected socket — a route that
    /// disappears mid-connection reports exactly these. They are therefore not proof on their own, and keeping
    /// them would mean trusting the wrapper shape to rule out the post-send case, which is the very
    /// runtime-dependent reasoning this predicate exists to avoid. The cost of removing them is a delay: those
    /// records wait one lease instead of retrying at once, which is the right direction to be wrong in.
    ///
    /// Anything else — <c>ConnectionReset</c>, <c>ConnectionAborted</c>, <c>Shutdown</c>,
    /// <c>OperationAborted</c>, <c>TimedOut</c>, or a code this list does not name — is ambiguous.
    /// </summary>
    private static bool IsConnectAttemptFailure(Exception? directInner) =>
        directInner is SocketException socket
        && socket.SocketErrorCode is SocketError.ConnectionRefused
                                  or SocketError.AddressNotAvailable;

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
    bool                             FallbackMode)
{
    /// <summary>
    /// Records held by another live worker. Not terminal, so NOT counted as duplicates — and not a public field;
    /// it surfaces only through warnings.
    /// </summary>
    public int TotalInFlight { get; init; }

    /// <summary>
    /// THE RUN STATUS (Item 11, O1b). Models skipped for having no adapter are not enabled and do not count.
    /// success only if every enabled model succeeded; skipped when every enabled model was skipped for
    /// contention; failed when every non-skipped model failed and nothing was dispatched; partial_success
    /// otherwise. A run with no enabled model at all has nothing left undone and is success.
    /// </summary>
    public string DecideRunStatus()
    {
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
