using System.Diagnostics;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central's MANUAL INCREMENTAL SYNC: read what changed, claim each source version, dispatch it
/// once, and advance a checkpoint only across records that are durably finished with.
///
/// IT DECIDES NOTHING ABOUT ELIGIBILITY. It is reached only through the generic operational orchestrator,
/// after the gate approved this exact configuration epoch. It holds no connector repository, no
/// configuration repository, no eligibility service and no registration lookup — so it cannot run an
/// unadmitted connector, and it cannot re-derive what it is allowed to emit. The event vocabulary it
/// emits is the one registration already proved was declared.
///
/// THE SAFETY ARGUMENT, IN ORDER:
///   1. One captured clock. Every window bound, every filter and every comparison uses ONE
///      <c>capturedStartUtc</c>; a second clock read could move a boundary mid-run.
///   2. A closed window. Rows must satisfy the operation's own bounds, re-checked per row, so a
///      continuation that behaved unexpectedly cannot widen the extraction.
///   3. Monotonic order. The response must respect the ordering the cursor depends on, across page
///      boundaries; a decrease is a protocol failure, not something to reorder around.
///   4. Inclusive resume. The watermark is re-read from (watermark - overlap), so an equal-timestamp
///      cohort split across pages is re-read rather than stepped over. Business Central cannot express
///      a tuple cursor (OR across two fields is refused) and documents no GUID ordering, so the
///      tie-breaker is deliberately NULL and duplicates are absorbed by the durable claim ledger.
///   5. Terminal prefix only. The checkpoint advances to the last row of a CONTIGUOUS terminal prefix.
///      InFlight, a transient ingest failure and an uncertain mark all end that prefix.
///   6. Observed timestamps only. A watermark is always some row's own lastModifiedDateTime. A zero-row
///      scan therefore advances NOTHING: a wall clock cannot attest to source completeness.
///
/// WHAT IT DOES NOT CLAIM: exactly-once source observation. Business Central publishes no bounded
/// read-consistency guarantee, so a version that only becomes visible after it has fallen outside the
/// reconciliation overlap can be missed. That limitation is the source's, and it is documented rather
/// than hidden behind a reassuring status.
/// </summary>
public sealed class BusinessCentralSyncExecutor(
    ISecretStore secrets,
    BusinessCentralTokenClient tokenClient,
    BusinessCentralApiClient apiClient,
    IConnectorSyncStateRepository syncState,
    IConnectorRawEventDispatcher dispatcher,
    IConnectorHealthWriter health,
    BusinessCentralSyncLimits limits,
    ILogger<BusinessCentralSyncExecutor> logger)
    : IConnectorOperationExecutor<BusinessCentralRuntimeConfiguration, ConnectorSyncRequest, ConnectorSyncOutcome>
{
    /// <summary>The bounded window for the terminal run write when the operation is failing or cancelled.</summary>
    private static readonly TimeSpan CleanupDeadline = TimeSpan.FromSeconds(5);

    public string SourceSystem => BusinessCentralSourceIdentity.SourceSystem;

    /// <summary>
    /// RUNTIME EVENT-TYPE H1b — a Business Central sync emits exactly the families of the streams its APPROVED
    /// configuration enables (the same instance <see cref="ExecuteAsync"/> receives, so the frozen plan is the
    /// configuration itself). Read-only: no run row, no Vault, no Entra or Business Central call.
    /// </summary>
    public Task<ConnectorRunPlan<ConnectorSyncRequest>> FreezePlanAsync(
        ConnectorExecutionContext context,
        BusinessCentralRuntimeConfiguration configuration,
        ConnectorSyncRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Task.FromResult(ConnectorRunPlan<ConnectorSyncRequest>.Emitting(
            request, BusinessCentralProducibleEventTypes.ForConfiguration(configuration)));
    }

    public async Task<ConnectorSyncOutcome> ExecuteAsync(
        ConnectorExecutionContext context,
        BusinessCentralRuntimeConfiguration configuration,
        ConnectorSyncRequest request,
        ConnectorEventTypeFence fence,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(request);

        if (context.ConnectorId is not { } connectorId)
        {
            throw new ArgumentException(
                "Business Central sync requires an explicit connector id; it never infers a tenant's " +
                "sole instance for a source system.",
                nameof(context));
        }

        var organizationId = context.OrganizationId;
        var startedAt = DateTimeOffset.UtcNow;

        // ── FAIL CLOSED ON AN IMPOSSIBLE CONFIGURATION ────────────────────────
        // Validation and the runtime builder both refuse "no stream enabled". If one ever reached here
        // anyway, an empty success would be a lie about work that was never attempted.
        var streams = EnabledStreams(configuration);
        if (streams.Count == 0)
        {
            logger.LogError(
                "Business Central sync aborted - no stream enabled connector_id={ConnectorId}", connectorId);
            return Failed(startedAt, BusinessCentralSourceMessages.SyncNoStreamsEnabled);
        }

        // ── 1. THE RUN EXISTS BEFORE ANY SIDE EFFECT ──────────────────────────
        // A database failure here means zero Vault, zero Microsoft, zero ingest and zero health: it
        // propagates as infrastructure, and no phantom run is left behind.
        var runId = await syncState.BeginRunAsync(
            organizationId, connectorId, request.Trigger, configuration.ConfigurationRevision, ct);

        // H1c-F3: the run's ONE frozen fence, carried with its provenance to every dispatch of every stream.
        var run = new RunState(organizationId, connectorId, runId, configuration, startedAt, context.Provenance, fence);

        try
        {
            return await RunAsync(run, streams, ct);
        }
        catch (Exception ex)
        {
            // BOUNDED, NON-REQUEST-LINKED CLEANUP. A client disconnecting mid-sync must not strand a
            // run in 'running' forever, and an unbounded token must not let cleanup hang either.
            await TryCompleteAfterFailureAsync(run, ex);
            throw;
        }
    }

    private async Task<ConnectorSyncOutcome> RunAsync(
        RunState run, IReadOnlyList<BusinessCentralSyncStream> streams, CancellationToken ct)
    {
        var budget = Stopwatch.StartNew();
        var warnings = new List<string>();

        // ── 2. ONE SECRET READ ────────────────────────────────────────────────
        var clientSecret = await secrets.GetSecretAsync(
            run.Configuration.CredentialReference,
            BusinessCentralConfigurationProvider.Keys.ClientSecret,
            ct);

        if (clientSecret is null)
        {
            await health.RecordConfigurationFaultAsync(
                run.OrganizationId, run.ConnectorId, BusinessCentralSourceMessages.MissingClientSecret, ct);

            return await CompleteAsync(
                run, ConnectorRunStatus.Failed, ConnectorRunCounters.Empty,
                BusinessCentralSourceMessages.MissingClientSecret, warnings, ct);
        }

        // ── 3. ONE TOKEN, SHARED BY EVERY STREAM, PAGE AND RETRY ──────────────
        var token = await tokenClient.AcquireAsync(
            run.Configuration.EntraTenantId, run.Configuration.ClientId, clientSecret, ct);

        if (!token.Succeeded)
        {
            await health.RecordSourceUnreachableAsync(
                run.OrganizationId, run.ConnectorId, token.Message, ct);

            return await CompleteAsync(
                run, ConnectorRunStatus.Failed, ConnectorRunCounters.Empty, token.Message, warnings, ct);
        }

        // ── 4. THE STREAMS, IN A FIXED ORDER ──────────────────────────────────
        var outcomes = new List<BusinessCentralStreamOutcome>(streams.Count);
        var globalAbort = false;
        string? globalMessage = null;
        var sourceFailed = false;
        var sourceContacted = false;
        var fenceSuperseded = false;
        string? streamMessage = null;

        foreach (var stream in streams)
        {
            var result = await SyncStreamAsync(run, stream, token.Token, budget, ct);

            outcomes.Add(result.Outcome);
            sourceContacted |= result.ContactedSource;
            sourceFailed |= result.Outcome.Incompletion == BusinessCentralStreamIncompletion.SourceFailure;
            fenceSuperseded |= result.Outcome.Incompletion == BusinessCentralStreamIncompletion.EventTypeFenceSuperseded;

            if (result.Outcome.Warning is { } warning)
            {
                warnings.Add(warning);

                // The FIRST stream that could not finish supplies the run's reason. Captured while
                // iterating rather than searched for afterwards: picking one out of a collection is the
                // shape this connector family is structurally forbidden from using.
                if (!result.Outcome.Completed) streamMessage ??= warning;
            }

            if (result.GlobalAbort)
            {
                globalAbort = true;
                globalMessage = result.Outcome.Warning ?? BusinessCentralSourceMessages.BusinessCentralRefused;
                break;      // a credential-level refusal or an ingest deployment fault ends the run
            }
        }

        // ── 5. ONE SOURCE OBSERVATION, AFTER THE OUTCOME IS KNOWN ─────────────
        // Never "reachable" early and "unreachable" later in the same run: the two would contradict each
        // other in the connector's history, and the streak counter would be wrong either way.
        // H1c-F3: a fence refusal is a global abort but NOT a source fact - Business Central answered every page -
        // so it never records the source as unreachable.
        if (sourceFailed || (globalAbort && !fenceSuperseded))
        {
            await health.RecordSourceUnreachableAsync(
                run.OrganizationId, run.ConnectorId,
                globalMessage ?? BusinessCentralSourceMessages.BusinessCentralUnavailable, ct);
        }
        else if (sourceContacted)
        {
            await health.RecordSourceReachableAsync(run.OrganizationId, run.ConnectorId, ct);
        }

        var status = BusinessCentralSyncRunStatusPolicy.Resolve(globalAbort, outcomes);
        var counters = BusinessCentralSyncRunStatusPolicy.Aggregate(outcomes);

        // ── 6. A CLEAN SYNC, AND ONLY A CLEAN SYNC, ADVANCES FRESHNESS ────────
        if (status == ConnectorRunStatus.Success)
            await health.RecordSuccessfulSyncAsync(run.OrganizationId, run.ConnectorId, ct);

        // AN UNFINISHED RUN MUST SAY WHY. A global abort has its own reason; otherwise the first stream
        // that could not finish supplies it. Leaving this null would hand an operator a failed run with
        // nothing to act on, and every one of these strings is fixed connector-authored text.
        var message = status == ConnectorRunStatus.Success
            ? BusinessCentralSourceMessages.SyncCompleted
            : globalMessage ?? streamMessage;

        return await CompleteAsync(run, status, counters, message, warnings, ct);
    }

    /// <summary>
    /// ONE STREAM: page through its bounded window, claim-dispatch-mark each row, and advance the
    /// checkpoint at most once per page across the contiguous terminal prefix.
    /// </summary>
    private async Task<StreamRun> SyncStreamAsync(
        RunState run,
        BusinessCentralSyncStream stream,
        BusinessCentralAccessToken token,
        Stopwatch budget,
        CancellationToken ct)
    {
        var streamKey = BusinessCentralStreamKeys.For(stream);
        var checkpoint = await syncState.GetCheckpointAsync(run.OrganizationId, run.ConnectorId, streamKey, ct);

        // The lower bound: the initial lookback for a never-synced stream, otherwise an inclusive
        // re-read from (watermark - overlap). The overlap is a reconciliation heuristic, not a promise.
        var lower = checkpoint is null
            ? run.StartedAt.AddDays(-run.Configuration.InitialLookbackDays)
            : checkpoint.WatermarkAt - limits.ResumeOverlap;

        var cutoff = run.StartedAt;

        var collectionPath = BusinessCentralSyncQueryPolicy.CollectionPath(
            run.Configuration.EnvironmentName, run.Configuration.CompanyId, stream);
        var filter = BusinessCentralSyncQueryPolicy.FilterFor(lower, cutoff);
        var select = BusinessCentralSyncQueryPolicy.SelectFor(stream);

        var path = BusinessCentralSyncQueryPolicy.InitialPath(
            run.Configuration.EnvironmentName, run.Configuration.CompanyId, stream, lower, cutoff);

        var counters = ConnectorRunCounters.Empty;
        var version = checkpoint?.Version ?? 0;
        var advanced = false;
        var contactedSource = false;
        var degraded = false;
        DateTimeOffset? previous = null;
        string? warning = null;

        for (var page = 1; ; page++)
        {
            if (budget.Elapsed >= limits.OperationBudget)
                return Stop(BusinessCentralStreamIncompletion.BudgetExhausted,
                            BusinessCentralSourceMessages.OperationBudgetExhausted);

            var response = await apiClient.FetchSyncPageAsync(
                path, run.Configuration.EnvironmentName, token, ct);

            contactedSource = true;

            if (!response.Succeeded)
            {
                // A credential-level refusal is global: the same token will be refused identically for
                // every other stream, so continuing would only burn the tenant's request quota.
                var global = response.Failure == BusinessCentralPageFailure.CredentialRefused;
                return Stop(BusinessCentralStreamIncompletion.SourceFailure, response.Message, global);
            }

            var parsed = BusinessCentralSyncRowParser.Parse(stream, response.Body!);
            if (!parsed.Succeeded)
                return Stop(BusinessCentralStreamIncompletion.SourceFailure, parsed.Message);

            var parsedPage = parsed.Page!;
            degraded |= parsedPage.HadDegradedValues;

            // Window and order are re-proven per row, on EVERY page including continuations.
            foreach (var row in parsedPage.Rows)
            {
                if (row.LastModifiedDateTime < lower || row.LastModifiedDateTime > cutoff)
                    return Stop(BusinessCentralStreamIncompletion.SourceFailure,
                                BusinessCentralSourceMessages.SourceRecordOutsideWindow);

                if (previous is { } last && row.LastModifiedDateTime < last)
                    return Stop(BusinessCentralStreamIncompletion.SourceFailure,
                                BusinessCentralSourceMessages.SourceOrderViolated);

                previous = row.LastModifiedDateTime;
            }

            // ── The page's records, in order, until the terminal prefix ends ──
            var prefix = await DispatchPageAsync(run, parsedPage.Rows, ct);
            counters = Add(counters, prefix.Counters);

            if (prefix.TerminalThrough is { } watermark)
            {
                var moved = await syncState.TryAdvanceCheckpointAsync(
                    run.OrganizationId, run.ConnectorId, streamKey, version, watermark, null, run.RunId, ct);

                if (!moved)
                {
                    // Another run advanced first. Never retry against the winner's state and never
                    // overwrite it — that would be exactly the lost-update this CAS exists to prevent.
                    return Stop(BusinessCentralStreamIncompletion.Contention,
                                BusinessCentralSourceMessages.CheckpointContended);
                }

                version += 1;
                advanced = true;
            }

            if (prefix.Incompletion != BusinessCentralStreamIncompletion.None)
                return Stop(prefix.Incompletion, prefix.Message, prefix.GlobalAbort);

            if (parsedPage.NextLink is null) break;      // the window is fully consumed

            if (page >= limits.MaxPagesPerStream)
                return Stop(BusinessCentralStreamIncompletion.BudgetExhausted,
                            BusinessCentralSourceMessages.PageLimitReached);

            if (!BusinessCentralSyncQueryPolicy.TryAcceptContinuation(
                    parsedPage.NextLink, collectionPath, filter, select, out var next)
                || string.Equals(next, path, StringComparison.Ordinal))
            {
                logger.LogWarning(
                    "Business Central sync refused a continuation link stream={Stream}", streamKey);
                return Stop(BusinessCentralStreamIncompletion.SourceFailure,
                            BusinessCentralSourceMessages.ContinuationRefused);
            }

            path = next;
        }

        return Stop(BusinessCentralStreamIncompletion.None, null);

        StreamRun Stop(BusinessCentralStreamIncompletion incompletion, string? message, bool global = false)
        {
            if (degraded) warning = BusinessCentralSourceMessages.DegradedSourceValues;

            return new StreamRun(
                new BusinessCentralStreamOutcome
                {
                    Stream = stream,
                    Incompletion = incompletion,
                    Counters = counters,
                    AdvancedCheckpoint = advanced,
                    Warning = message ?? warning,
                },
                contactedSource,
                global);
        }
    }

    /// <summary>
    /// The per-record loop: claim, dispatch, mark. NO DATABASE TRANSACTION IS OPEN ACROSS THE HTTP CALL —
    /// the claim commits first, the dispatch happens with nothing held, and only then is the result
    /// recorded. That ordering is what makes the ledger meaningful after a crash.
    /// </summary>
    private async Task<PagePrefix> DispatchPageAsync(
        RunState run, IReadOnlyList<BusinessCentralSourceRow> rows, CancellationToken ct)
    {
        var counters = ConnectorRunCounters.Empty;
        DateTimeOffset? terminalThrough = null;

        foreach (var row in rows)
        {
            var key = BusinessCentralEventMapper.IdempotencyKey(run.OrganizationId, run.ConnectorId, row);

            var claim = await syncState.AcquireClaimAsync(
                run.OrganizationId, run.ConnectorId, run.RunId, key, Guid.NewGuid(), limits.ClaimLease, ct);

            counters = counters with { RecordsFetched = counters.RecordsFetched + 1 };

            switch (claim.Status)
            {
                case ConnectorClaimAcquisitionStatus.AlreadyDispatched:
                    // Terminal, and genuinely a duplicate: this exact version already reached ingest.
                    counters = counters with { DuplicatesSkipped = counters.DuplicatesSkipped + 1 };
                    terminalThrough = row.LastModifiedDateTime;
                    continue;

                case ConnectorClaimAcquisitionStatus.PermanentlyFailed:
                    // Terminal, but NOT a duplicate: this version was rejected and never became an
                    // event. The run must keep reporting that, however old the rejection is.
                    counters = counters with { FailedRecords = counters.FailedRecords + 1 };
                    terminalThrough = row.LastModifiedDateTime;
                    continue;

                case ConnectorClaimAcquisitionStatus.InFlight:
                    // Another run owns it right now. Not terminal, not a failure — the prefix ends here.
                    return new PagePrefix(
                        counters, terminalThrough,
                        BusinessCentralStreamIncompletion.Contention,
                        BusinessCentralSourceMessages.StreamContended);
            }

            var dispatch = await dispatcher.DispatchAsync(
                BusinessCentralEventMapper.ToRawEvent(run.OrganizationId, run.ConnectorId, row), run.Fence, run.Provenance, ct);

            switch (dispatch.Outcome)
            {
                case ConnectorDispatchOutcome.Accepted:
                {
                    var marked = await syncState.MarkDispatchedAsync(
                        run.OrganizationId, run.ConnectorId, key, claim.ClaimToken!.Value, ct);

                    // The event WAS published, so the counter says so — but ownership is no longer
                    // certain, so the prefix cannot include it.
                    counters = counters with { EventsDispatched = counters.EventsDispatched + 1 };

                    if (!marked)
                    {
                        // The event reached ingest but ownership was lost, so this record cannot end a
                        // terminal prefix. Contention, not failure: nothing went wrong with the data.
                        return new PagePrefix(
                            counters, terminalThrough,
                            BusinessCentralStreamIncompletion.Contention,
                            BusinessCentralSourceMessages.StreamContended);
                    }

                    terminalThrough = row.LastModifiedDateTime;
                    continue;
                }

                case ConnectorDispatchOutcome.PermanentRejected:
                {
                    await syncState.MarkFailedAsync(
                        run.OrganizationId, run.ConnectorId, key, claim.ClaimToken!.Value,
                        ConnectorClaimFailureClass.Permanent, ct);

                    counters = counters with { FailedRecords = counters.FailedRecords + 1 };
                    terminalThrough = row.LastModifiedDateTime;     // terminal for this exact version
                    continue;
                }

                case ConnectorDispatchOutcome.ProtocolFailed:
                {
                    // The DEPLOYMENT is wrong, not the record: transient, and the whole run stops rather
                    // than marking every record permanently against an endpoint fault.
                    await syncState.MarkFailedAsync(
                        run.OrganizationId, run.ConnectorId, key, claim.ClaimToken!.Value,
                        ConnectorClaimFailureClass.Transient, ct);

                    counters = counters with { FailedRecords = counters.FailedRecords + 1 };

                    return new PagePrefix(
                        counters, terminalThrough,
                        BusinessCentralStreamIncompletion.TransientIngestFailure,
                        dispatch.Message,
                        GlobalAbort: true);
                }

                case ConnectorDispatchOutcome.FenceRejected:
                {
                    // RUNTIME EVENT-TYPE H1c-F3 - THE RUN IS SUPERSEDED. Ingest refused this run's fence before
                    // publishing anything. The claim is marked TRANSIENT - the existing "not sent, retry later"
                    // class - so a later run, admitted under the current generation, re-claims and resends it; it
                    // is never PermanentRejected (the record is fine) and never retried under this fence. The
                    // checkpoint cannot pass it, and the whole run stops.
                    await syncState.MarkFailedAsync(
                        run.OrganizationId, run.ConnectorId, key, claim.ClaimToken!.Value,
                        ConnectorClaimFailureClass.Transient, ct);

                    counters = counters with { FailedRecords = counters.FailedRecords + 1 };

                    return new PagePrefix(
                        counters, terminalThrough,
                        BusinessCentralStreamIncompletion.EventTypeFenceSuperseded,
                        ConnectorEventTypeFenceMessages.Superseded,
                        GlobalAbort: true);
                }

                default:
                {
                    // Transient, including the ambiguous timeout where ingest may have accepted. The
                    // same key is resent by a later run; downstream dedup absorbs it inside its TTL.
                    await syncState.MarkFailedAsync(
                        run.OrganizationId, run.ConnectorId, key, claim.ClaimToken!.Value,
                        ConnectorClaimFailureClass.Transient, ct);

                    counters = counters with { FailedRecords = counters.FailedRecords + 1 };

                    return new PagePrefix(
                        counters, terminalThrough,
                        BusinessCentralStreamIncompletion.TransientIngestFailure,
                        dispatch.Message);
                }
            }
        }

        return new PagePrefix(counters, terminalThrough, BusinessCentralStreamIncompletion.None, null);
    }

    private static IReadOnlyList<BusinessCentralSyncStream> EnabledStreams(
        BusinessCentralRuntimeConfiguration configuration)
    {
        var streams = new List<BusinessCentralSyncStream>(2);
        if (configuration.SyncSalesOrders) streams.Add(BusinessCentralSyncStream.SalesOrders);
        if (configuration.SyncInventoryLedgerEntries) streams.Add(BusinessCentralSyncStream.ItemLedgerEntries);
        return streams;
    }

    private static ConnectorRunCounters Add(ConnectorRunCounters a, ConnectorRunCounters b)
        => new(a.RecordsFetched + b.RecordsFetched,
               a.EventsDispatched + b.EventsDispatched,
               a.DuplicatesSkipped + b.DuplicatesSkipped,
               a.FailedRecords + b.FailedRecords);

    private async Task<ConnectorSyncOutcome> CompleteAsync(
        RunState run,
        ConnectorRunStatus status,
        ConnectorRunCounters counters,
        string? message,
        IReadOnlyList<string> warnings,
        CancellationToken ct)
    {
        // A failure here propagates: the operation cannot truthfully claim a fully persisted history,
        // and nothing is undone — the events were published and the checkpoint is where it is.
        await syncState.CompleteRunAsync(
            run.OrganizationId, run.ConnectorId, run.RunId, status, counters, message, ct);

        return new ConnectorSyncOutcome
        {
            Operation = ConnectorOperation.Sync,
            Status = Project(status),
            StartedAt = run.StartedAt,
            CompletedAt = DateTimeOffset.UtcNow,
            Message = message,
            Warnings = warnings.Distinct(StringComparer.Ordinal).ToList(),
            RunId = run.RunId,
            RecordsFetched = counters.RecordsFetched,
            EventsPublished = counters.EventsDispatched,
            DuplicatesSkipped = counters.DuplicatesSkipped,
            FailedRecords = counters.FailedRecords,
        };
    }

    /// <summary>
    /// Best effort, bounded, and NOT linked to the caller's token — a client that disconnected is exactly
    /// when the run row must still be closed. An unbounded token is refused too: cleanup may not hang.
    /// </summary>
    private async Task TryCompleteAfterFailureAsync(RunState run, Exception cause)
    {
        using var cleanup = new CancellationTokenSource(CleanupDeadline);

        try
        {
            await syncState.CompleteRunAsync(
                run.OrganizationId, run.ConnectorId, run.RunId,
                ConnectorRunStatus.Failed, ConnectorRunCounters.Empty, null, cleanup.Token);
        }
        catch (Exception cleanupFailure)
        {
            // Safe infrastructure metadata only: no vendor body, no credential, no record value. The
            // original failure is what the caller must see, so it is preserved by the caller's rethrow.
            logger.LogError(
                "Business Central sync cleanup could not close the run connector_id={ConnectorId} " +
                "cleanup_error={CleanupError} original_error={OriginalError}",
                run.ConnectorId, cleanupFailure.GetType().Name, cause.GetType().Name);
        }
    }

    private static ConnectorOperationStatus Project(ConnectorRunStatus status) => status switch
    {
        ConnectorRunStatus.Success => ConnectorOperationStatus.Succeeded,
        ConnectorRunStatus.PartiallySucceeded => ConnectorOperationStatus.PartiallySucceeded,
        ConnectorRunStatus.Skipped => ConnectorOperationStatus.Skipped,
        _ => ConnectorOperationStatus.Failed,
    };

    private ConnectorSyncOutcome Failed(DateTimeOffset startedAt, string message) => new()
    {
        Operation = ConnectorOperation.Sync,
        Status = ConnectorOperationStatus.Failed,
        StartedAt = startedAt,
        CompletedAt = DateTimeOffset.UtcNow,
        Message = message,
    };

    /// <summary>
    /// One run's fixed facts. <see cref="Provenance"/> is the provenance of the operation that started the run;
    /// every row the run dispatches carries it unchanged, so one operation keeps one request id.
    /// </summary>
    private sealed record RunState(
        string OrganizationId,
        Guid ConnectorId,
        Guid RunId,
        BusinessCentralRuntimeConfiguration Configuration,
        DateTimeOffset StartedAt,
        ConnectorRequestProvenance Provenance,
        ConnectorEventTypeFence Fence);

    private readonly record struct StreamRun(
        BusinessCentralStreamOutcome Outcome, bool ContactedSource, bool GlobalAbort);

    private readonly record struct PagePrefix(
        ConnectorRunCounters Counters,
        DateTimeOffset? TerminalThrough,
        BusinessCentralStreamIncompletion Incompletion,
        string? Message,
        bool GlobalAbort = false);
}
