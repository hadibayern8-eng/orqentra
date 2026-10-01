using System.Collections.Concurrent;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// THE Odoo source implementation of ordinary sync — the second production
/// <see cref="IConnectorOperationExecutor{TConfiguration, TRequest, TResult}"/>, after
/// <see cref="OdooDiscoveryExecutor"/>.
///
/// IT DECIDES NOTHING ABOUT ELIGIBILITY. It is reached only after
/// <see cref="IConnectorExecutionEligibilityService{TConfiguration}"/> has satisfied the generic
/// operational invariant — no pending secret mutation, a verified latch, verified == current
/// revision, and a schema version the provider still supports — and after
/// <see cref="ConnectorOperationOrchestrator{TConfiguration, TRequest, TResult}"/> has proved this
/// executor's <see cref="SourceSystem"/> against the PERSISTED one from that same ownership row. It
/// receives an already-approved <see cref="OdooRuntimeConfiguration"/>, holds no configuration
/// repository, no eligibility service, no runtime-configuration builder and no source-specific
/// execution resolver, so it cannot re-open the decision, cannot perform a second ownership read,
/// and has nothing to run an unadmitted connector WITH.
///
/// NO <c>ConnectorRecord</c>, AND THAT IS WHY THE READ COULD GO. Sync used to load the connector row
/// for two reasons: to obtain a record for the whole-row health write, and to re-assert the source
/// system from a second row version. The health correction replaced the first with
/// <see cref="IConnectorHealthWriter"/>, addressed by (organization, connector); the generic gate
/// already provides the second, from ONE row. Admitting the record here would also carry
/// <c>ues_mapping</c> — including the frozen legacy snapshot — into source execution, which is the
/// second path into persistence state the generic boundary exists to close.
///
/// THE OVERLAP LOCK LIVES HERE, AND IS TAKEN BEFORE VAULT. Ordering it after admission and before
/// the credential read is a deliberate strengthening: previously the secret presence check ran
/// BEFORE the lock, so a tick that lost the race had already spent a Vault round trip for work it
/// was about to abandon. A skipped-overlap sync now touches Vault 0 times, writes no history row and
/// records no health.
///
/// THE LOCK IS static AND THE EXECUTOR IS scoped. That pairing is intentional: the guard must span
/// every request and every scheduler tick in this process, which a scoped field cannot do, while a
/// singleton executor would capture scoped dependencies — a repository, a secret store — for the
/// lifetime of the application. Cross-instance correctness is NOT this lock's job and never was:
/// that belongs to the atomic per-record claim in <c>TryClaimSyncedRecordAsync</c>.
///
/// START-TIME ADMISSION, DELIBERATELY. The configuration may move to revision N+1 while this runs.
/// The run continues on the approved revision N, because the events it already produced are real
/// observations of the source and cannot be unmade by a later edit. The runtime hint fences itself
/// against the epoch it was detected for, health records a current observation rather than a
/// revision, and the NEXT operation sees N+1 and is refused if nobody has verified it. There is no
/// post-execution eligibility reread and no verification-style compare-and-set here.
/// </summary>
public sealed class OdooSyncExecutor(
    ISecretStore secretStore,
    IOdooApiClientFactory apiClientFactory,
    IOdooSyncHistoryRepository historyRepository,
    OdooModelSyncOrchestrator modelSync,
    IEventRepository eventRepository,
    IOdooRuntimeHintStore runtimeHints,
    IConnectorHealthWriter health,
    ILogger<OdooSyncExecutor> logger)
    : IConnectorOperationExecutor<OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>
{
    /// <summary>
    /// The canonical persisted identity, compared ORDINALLY against the persisted
    /// <c>source_system</c> by the orchestrator before this executor is ever invoked.
    /// </summary>
    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    /// <summary>Surfaced when a CONFIGURED connector's required secret is absent.</summary>
    private const string MissingCredentialMessage = OdooConnectionTester.MissingCredentialMessage;

    /// <summary>
    /// Every real sync is recorded as "real" mode. The value is a HISTORY label, not a mode switch:
    /// the mock branch it used to select is unreachable dead code left in
    /// <c>OdooConnectorService</c> and deliberately not migrated here.
    /// </summary>
    private const string RealSyncMode = "real";

    // ── The process-wide per-connector overlap guard ───────────────────────────
    // Keyed on connector id, so two Odoo instances in one organization never block each other — the
    // defect the whole instance-addressing phase exists to remove. Both HTTP entry points and the
    // scheduler reach this same dictionary because it is static and they all route through this one
    // executor.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> SyncLocks = new();

    private static SemaphoreSlim GetOrCreateSyncLock(Guid connectorId) =>
        SyncLocks.GetOrAdd(connectorId, _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — freezes this run's model set from ONE discovery-snapshot read (the unchanged snapshot
    /// policy, see <see cref="OdooSyncPlan"/>) and declares what it can emit: the union of the planned models'
    /// adapter vocabularies. Read-only — no Vault, no Odoo call, no history row, no lock. A snapshot read failure
    /// throws (transient), never a coverage answer.
    /// </summary>
    public async Task<ConnectorRunPlan<OdooSyncExecution>> FreezePlanAsync(
        ConnectorExecutionContext context,
        OdooRuntimeConfiguration configuration,
        OdooSyncExecution request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException("An Odoo sync requires an explicit ConnectorId.", nameof(context));

        var plan = await modelSync.FreezePlanAsync(context.OrganizationId, connectorId, ct);
        var producible = OdooProducibleEventTypes.ForFrozenPlan(plan.TargetModels).Producible;
        return ConnectorRunPlan<OdooSyncExecution>.Emitting(request with { Plan = plan }, producible);
    }

    public async Task<OdooSyncResult> ExecuteAsync(
        ConnectorExecutionContext context,
        OdooRuntimeConfiguration configuration,
        OdooSyncExecution request,
        ConnectorEventTypeFence fence,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(request);

        // H1b: only a plan frozen (and coverage-checked) at admission may run. Never re-derived here.
        var frozenPlan = request.Plan
            ?? throw new InvalidOperationException(
                "An Odoo sync can only execute the plan frozen at admission; none was supplied.");

        var organizationId = context.OrganizationId;
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException(
                "An Odoo sync requires an explicit ConnectorId on the execution context. An "
                + "organization may own several Odoo connector instances, so the instance must never "
                + "be inferred from the organization alone.",
                nameof(context));

        // ── THE OVERLAP GUARD, BEFORE ANY SIDE EFFECT ─────────────────────────
        // Wait(0): never queue. A scheduler firing on a fixed interval must skip a tick, not build a
        // backlog of syncs that each dispatch the same records later.
        var syncLock = GetOrCreateSyncLock(connectorId);
        if (!await syncLock.WaitAsync(TimeSpan.Zero, ct))
        {
            // Losing the race costs NOTHING now: no Vault call, no history row, no health write, no
            // network. The wire answer is byte-identical to what the pre-cutover service returned.
            logger.LogInformation(
                "Sync skipped — already in progress connector_id={ConnectorId} org={OrgId}",
                connectorId, organizationId);
            return new OdooSyncResult(
                SyncRunId:        Guid.NewGuid(),
                EventsDispatched: 0, SyncMode: RealSyncMode,
                Status:           "skipped", CompletedAt: DateTimeOffset.UtcNow,
                Error:            "Sync already in progress for this connector");
        }

        try
        {
            return await RunAsync(organizationId, connectorId, configuration, request.Request, frozenPlan, context.Provenance, fence, ct);
        }
        finally
        {
            syncLock.Release();
        }
    }

    // ── The run, inside the lock ──────────────────────────────────────────────

    private async Task<OdooSyncResult> RunAsync(
        string organizationId,
        Guid connectorId,
        OdooRuntimeConfiguration runtime,
        ConnectorSyncRequest request,
        OdooSyncPlan plan,
        ConnectorRequestProvenance provenance,
        ConnectorEventTypeFence fence,
        CancellationToken ct)
    {
        var config    = RuntimeAsLegacyMap(runtime);
        var reference = runtime.CredentialReference;

        // VAULT, INSIDE THE LOCK. A configured connector whose secret is missing must FAIL. It must
        // never silently degrade into a mock sync, because that would fabricate events into the real
        // pipeline (Kafka -> ClickHouse).
        //
        // ORDERING PRESERVED WHERE IT MATTERS: this presence check still happens BEFORE StartRunAsync,
        // so a Vault INFRASTRUCTURE outage throws out of here with no history row created — exactly
        // as before the cutover. What changed is only that the lock now precedes it.
        var credentialMissing = !await secretStore.HasSecretAsync(reference, "api_key", ct);

        // The closed trigger becomes a persisted label HERE, at the persistence boundary, and nowhere
        // else. No caller supplies this string.
        var syncRunId = await historyRepository.StartRunAsync(
            connectorId, organizationId, RealSyncMode, TriggerLabel(request.Trigger), ct);

        // ── CONTROLLED FINALIZATION (O1a) ─────────────────────────────────────
        // From here on the run row exists, so every controlled exit must leave it terminal. Normal and
        // partial exits already write their own status; an exception or a caller cancellation gets a
        // best-effort `failed` completion and then propagates unchanged. A hard process crash can still
        // strand the row as `running` — that recovery is generic debt, not this method's.
        var finished = false;
        try
        {
            // ── Configured connector whose credential is missing: fail closed ─────
            // No Odoo call, nothing dispatched to ingest. The run record is finished as "failed" so sync
            // history reflects the credential failure instead of a mock success.
            if (credentialMissing)
            {
                logger.LogError(
                    "Odoo sync aborted — credential missing connector_id={ConnectorId} org={OrgId} run_id={RunId}",
                    connectorId, organizationId, syncRunId);
                // A CONFIGURATION FAULT. Failed immediately, because a connector whose expected secret is
                // absent is definitively unusable — but the source reachability streak is untouched,
                // because nothing was dialled and a missing credential is not a flaky network.
                await health.RecordConfigurationFaultAsync(
                    organizationId, connectorId, MissingCredentialMessage, ct);
                await historyRepository.FinishRunAsync(
                    syncRunId, organizationId, "failed", 0, 0, 0, 0, MissingCredentialMessage, ct);
                finished = true;
                return new OdooSyncResult(
                    SyncRunId:        syncRunId,
                    EventsDispatched: 0,
                    SyncMode:         RealSyncMode,
                    Status:           "failed",
                    CompletedAt:      DateTimeOffset.UtcNow,
                    Error:            MissingCredentialMessage);
            }

            // ── Real mode: discovery-driven multi-model sync ──────────────────────
            var apiKey   = (await secretStore.GetSecretAsync(reference, "api_key", ct))!;
            var url      = config["url"];
            var db       = config["database"];
            var username = config["username"];

            var (client, uid, resolveError) = await ResolveClientAndAuthAsync(
                connectorId, organizationId, runtime, config, url, db, username, apiKey, ct);

            if (resolveError is not null)
            {
                // O2c: resolveError is now one of the fixed catalog sentences, but a log template with an
                // error placeholder is the shape a raw value gets appended to next. The run row below still
                // persists the sentence; the log carries the fact and the ids.
                logger.LogError(
                    "Odoo API resolution failed connector_id={ConnectorId} org={OrgId}",
                    connectorId, organizationId);
                // THE SOURCE DID NOT ANSWER. This feeds the reachability streak, so one refused sync
                // leaves the connector healthy and it degrades only once the failures persist.
                await health.RecordSourceUnreachableAsync(
                    organizationId, connectorId, resolveError, ct);
                await historyRepository.FinishRunAsync(
                    syncRunId, organizationId, "failed", 0, 0, 0, 0, resolveError, ct);
                finished = true;
                return new OdooSyncResult(
                    SyncRunId: syncRunId, EventsDispatched: 0, SyncMode: RealSyncMode,
                    Status: "failed", CompletedAt: DateTimeOffset.UtcNow, Error: resolveError);
            }

            // THE SOURCE ANSWERED AND AUTHENTICATED. Recorded here, before the model loop, because that
            // is the moment it became true: reachability is a property of the connection, not of how many
            // records happened to have changed upstream. It resets the streak and clears the current
            // error; it deliberately does NOT advance last_successful_sync_at, which belongs to a
            // completed cycle.
            await health.RecordSourceReachableAsync(organizationId, connectorId, ct);

            var connTz    = config.GetValueOrDefault("connector_timezone");
            var connDtFmt = config.GetValueOrDefault("date_format");

            // ITEM 11, O3c. No ingest address is resolved here any more: the destination belongs to the
            // generic dispatcher, which reads the platform's own validated Connectors:IngestBaseUrl. This
            // executor holds no IConfiguration at all, so it cannot resolve one even by accident.
            // THE OPERATION'S PROVENANCE, UNCHANGED: every row this run dispatches carries this one request id.
            var outcome = await modelSync.RunFrozenAsync(
                plan, syncRunId, connectorId, organizationId,
                client!, uid, apiKey, db,
                connTz, connDtFmt, provenance, fence, ct);

            // Stale dispatch detection: if every record was skipped as a duplicate and nothing
            // was dispatched, check whether ClickHouse actually has any events. If not, the
            // odoo_synced_records table is stale (prior run claimed records but pipeline dropped them).
            var staleWarnings = new List<string>(outcome.Warnings ?? []);
            if (outcome.TotalSkipped > 0 && outcome.TotalDispatched == 0 && outcome.TotalFailed == 0)
            {
                try
                {
                    var chCount = await eventRepository.CountByConnectorAsync(
                        organizationId, connectorId.ToString(), ct);
                    if (chCount == 0)
                    {
                        staleWarnings.Add(
                            $"{outcome.TotalSkipped} record(s) are marked as dispatched in sync history " +
                            "but no events are stored in ClickHouse for this connector. " +
                            "The pipeline may have dropped events from a prior run. " +
                            "Use Rebuild Missing Events to recover.");
                        logger.LogWarning(
                            "Stale dispatch detected: connector={ConnectorId} org={OrgId} skipped={Skipped} ch_count=0",
                            connectorId, organizationId, outcome.TotalSkipped);
                    }
                }
                catch (Exception ex)
                {
                    // O2c: the classification, never the exception's own words. This probe reads an internal
                    // store, and its exception text names Orqentra's own dependencies to every log reader.
                    logger.LogWarning(
                        "Stale dispatch check failed connector={ConnectorId} kind={Kind}",
                        connectorId, OdooFailure.FromException(ex).Kind);
                }
            }

            // ── THE RUN STATUS (Item 11, O1b) ─────────────────────────────────────────────────────
            // Derived from the per-model statuses, not from a failed-record count: a model can now end
            // incomplete with zero failed records (a page or time ceiling, a record another worker holds,
            // a state change by another sync), and none of those is a clean cycle.
            var multiStatus = outcome.DecideRunStatus();

            // ── A CLEAN CYCLE OWNS last_successful_sync_at, AND EVENT VOLUME DOES NOT ─────────────
            // Reached the source, ran the model loop, and every enabled model read its whole window with
            // every record terminal. That is a clean sync even when zero upstream records changed, every
            // fetched record was a duplicate and zero events were dispatched.
            //
            // Status and the failure streak are NOT touched here: the reachability observation above
            // already recorded that the source answered. A partial, failed or skipped run records NO
            // connector health at all — a record that failed to reach ingest, claim contention and a state
            // compare-and-set loss are not source failures, and blaming the source for them would be wrong.
            // Those outcomes are in odoo_sync_runs, where sync history belongs.
            if (multiStatus == "success")
            {
                await health.RecordSuccessfulSyncAsync(organizationId, connectorId, ct);
            }

            logger.LogInformation(
                "Odoo multi-model sync completed connector_id={ConnectorId} mode={Mode} " +
                "run_id={RunId} models={Models} fetched={Fetched} dispatched={Dispatched} " +
                "skipped={Skipped} failed={Failed} fallback={Fallback}",
                connectorId, RealSyncMode, syncRunId,
                outcome.Models.Count, outcome.TotalFetched,
                outcome.TotalDispatched, outcome.TotalSkipped, outcome.TotalFailed,
                outcome.FallbackMode);

            // H1c-F3: a run whose frozen fence ingest refused records the closed superseded reason (never the
            // generation) and nothing else; it wrote no health above, because it is not a source failure.
            await historyRepository.FinishRunAsync(
                syncRunId, organizationId, multiStatus,
                outcome.TotalFetched, outcome.TotalDispatched,
                outcome.TotalSkipped, outcome.TotalFailed,
                outcome.FenceSuperseded ? ConnectorEventTypeFenceMessages.Superseded : null, ct);
            finished = true;

            return new OdooSyncResult(
                SyncRunId:         syncRunId,
                EventsDispatched:  outcome.TotalDispatched,
                SyncMode:          RealSyncMode,
                Status:            multiStatus,
                CompletedAt:       DateTimeOffset.UtcNow,
                RecordsFetched:    outcome.TotalFetched,
                DuplicatesSkipped: outcome.TotalSkipped,
                FailedRecords:     outcome.TotalFailed,
                Models:            outcome.Models.Count > 0 ? outcome.Models : null,
                SkippedModels:     outcome.SkippedModels.Count > 0 ? outcome.SkippedModels : null,
                Warnings:          staleWarnings.Count > 0 ? staleWarnings : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!finished)
                await FinalizeAbandonedRunAsync(syncRunId, organizationId, CancelledRunMessage);
            throw;
        }
        catch (Exception) when (!finished)
        {
            await FinalizeAbandonedRunAsync(syncRunId, organizationId, FailedRunMessage);
            throw;
        }
    }

    // ── Abandoned-run finalization ────────────────────────────────────────────

    /// <summary>The persisted reason for a run the caller cancelled. There is no `cancelled` status.</summary>
    public const string CancelledRunMessage = "cancelled";

    /// <summary>
    /// The persisted reason for a run an unexpected exception ended. Deliberately generic: an exception
    /// message may carry a URL, a vendor string or a driver detail, and none of those belong in history.
    /// </summary>
    public const string FailedRunMessage = "Sync failed unexpectedly before completing.";

    /// <summary>How long abandoned-run finalization may take once the run is already unwinding.</summary>
    private static readonly TimeSpan CleanupBudget = TimeSpan.FromSeconds(10);

    /// <summary>
    /// BEST-EFFORT, BOUNDED, AND NEVER THE PRIMARY OUTCOME. Uses a FRESH 10-second token: the caller's may
    /// already be cancelled, and an unbounded one could hang shutdown. A failure here is logged and
    /// swallowed so the original exception or cancellation is what the caller sees. It writes history
    /// only — never health — so a cancellation is not recorded as a source failure.
    /// </summary>
    private async Task FinalizeAbandonedRunAsync(Guid syncRunId, string organizationId, string reason)
    {
        using var cleanup = new CancellationTokenSource(CleanupBudget);
        try
        {
            await historyRepository.FinishRunAsync(
                syncRunId, organizationId, "failed", 0, 0, 0, 0, reason, cleanup.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Could not finalize an abandoned Odoo sync run; it may remain 'running' run_id={RunId} kind={Kind}",
                syncRunId, OdooFailure.FromException(ex).Kind);
        }
    }


    // ── Client resolution ─────────────────────────────────────────────────────

    /// <summary>
    /// Unchanged from the pre-cutover service except that it takes a connector ID rather than a
    /// <c>ConnectorRecord</c> — the record was only ever used to reach <c>ConnectorId</c> for the
    /// runtime-hint write.
    /// </summary>
    private async Task<(IOdooApiClient? Client, int Uid, string? Error)>
        ResolveClientAndAuthAsync(
            Guid connectorId, string organizationId, OdooRuntimeConfiguration runtime,
            Dictionary<string, string> config,
            string url, string db, string username, string apiKey,
            CancellationToken ct)
    {
        var apiMode      = config.GetValueOrDefault("api_mode")      ?? OdooApiMode.Auto;
        var detectedMode = config.GetValueOrDefault("detected_api_mode");

        var modeToUse = !string.IsNullOrEmpty(detectedMode) ? detectedMode
            : apiMode != OdooApiMode.Auto ? apiMode
            : null;

        if (modeToUse is not null)
        {
            var client = apiClientFactory.Create(url, modeToUse);
            var auth   = await client.AuthenticateAsync(db, username, apiKey, ct);
            if (auth.Success) return (client, auth.Uid, null);
            return (null, 0, auth.Error ?? "Authentication failed");
        }

        var xmlClient = apiClientFactory.Create(url, OdooApiMode.XmlRpc);
        var xmlAuth   = await xmlClient.AuthenticateAsync(db, username, apiKey, ct);
        if (xmlAuth.Success)
        {
            await SaveDetectedApiModeAsync(
                connectorId, organizationId, runtime, OdooApiMode.XmlRpc, xmlAuth.OdooVersion, ct);
            return (xmlClient, xmlAuth.Uid, null);
        }

        var j2Client = apiClientFactory.Create(url, OdooApiMode.Json2);
        var j2Auth   = await j2Client.AuthenticateAsync(db, username, apiKey, ct);
        if (j2Auth.Success)
        {
            await SaveDetectedApiModeAsync(
                connectorId, organizationId, runtime, OdooApiMode.Json2, j2Auth.OdooVersion, ct);
            return (j2Client, j2Auth.Uid, null);
        }

        // O2c: the SAME fixed sentence the tester reports for the same fact, and no URL. This value reaches
        // connectors.last_error AND odoo_sync_runs.error_message AND the sync result, so it was the single
        // widest-reaching leak in the connector.
        return (null, 0, OdooConnectionTester.AuthFailureMessage(xmlAuth.Error, j2Auth.Error));
    }

    /// <summary>
    /// Delegates to the ONE copy of the hint rules, shared with the connection tester.
    ///
    /// CAS-BOUND TO THE EPOCH IT WAS DETECTED FOR. If the configuration moves from N to N+1 while
    /// this sync is running, a hint detected for N is DISCARDED rather than stamped onto N+1 —
    /// revision N may have pointed at an entirely different endpoint. Returning false is the ordinary
    /// "this hint is stale" answer and never fails the sync. The health write that follows cannot
    /// erase a hint that did apply: both are column-scoped, which the health correction proved.
    /// </summary>
    private Task SaveDetectedApiModeAsync(
        Guid connectorId, string organizationId, OdooRuntimeConfiguration runtime,
        string apiMode, string? odooVersion, CancellationToken ct)
        => runtimeHints.SaveDetectedAsync(
            organizationId, connectorId, runtime, apiMode, odooVersion, ct);

    // ── Projections ───────────────────────────────────────────────────────────

    /// <summary>
    /// The CLOSED trigger becomes its persisted history label here and nowhere else. An exhaustive
    /// switch rather than a default, so a future trigger value is a compile-time decision instead of
    /// silently persisting as "manual".
    /// </summary>
    private static string TriggerLabel(ConnectorSyncTrigger trigger) => trigger switch
    {
        ConnectorSyncTrigger.Manual    => "manual",
        ConnectorSyncTrigger.Scheduled => "scheduled",
        _ => throw new ArgumentOutOfRangeException(
            nameof(trigger), trigger,
            "Unknown sync trigger. Sync history distinguishes automated runs from user-initiated "
            + "ones, so an unmapped trigger must not be persisted under either label."),
    };

    /// <summary>
    /// Projects the approved runtime configuration onto the legacy key names the model-sync helpers
    /// read. <c>OdooBackfillService</c> holds its own copy of this projection; consolidating them is
    /// the backfill slice's business, not this one's.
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
}
