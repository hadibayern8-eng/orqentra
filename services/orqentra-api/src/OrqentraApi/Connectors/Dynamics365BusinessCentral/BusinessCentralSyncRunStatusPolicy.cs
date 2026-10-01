using OrqentraApi.Connectors.Framework.Persistence;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>Why one stream stopped before reaching its cutoff. Closed, and ordered by severity.</summary>
public enum BusinessCentralStreamIncompletion
{
    /// <summary>The stream consumed its whole bounded window. Zero rows counts as complete.</summary>
    None,

    /// <summary>
    /// The source refused, timed out, exhausted retries, or contradicted the window or the ordering
    /// the cursor depends on. A property of the SOURCE, never of one record.
    /// </summary>
    SourceFailure,

    /// <summary>The ingest boundary could not accept a record now. Not the source's fault.</summary>
    TransientIngestFailure,

    /// <summary>
    /// Another run owns a record, or won the checkpoint compare-and-set. SAFE CONCURRENCY — never a
    /// failure, and never allowed to look like one.
    /// </summary>
    Contention,

    /// <summary>The operation's time or page budget ended a still-healthy stream.</summary>
    BudgetExhausted,

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 - ingest refused the run's event-type fence: the connector's declaration changed
    /// after the run was admitted. The whole run stops (a global abort, so the run is Failed). Not a source failure
    /// and not an ingest outage: the affected claim is marked transient, retryable by a later run under the
    /// current generation, and connector health is never set to unreachable for it.
    /// </summary>
    EventTypeFenceSuperseded,
}

/// <summary>Everything one enabled stream did, as facts rather than as a status.</summary>
public sealed record BusinessCentralStreamOutcome
{
    public required BusinessCentralSyncStream Stream { get; init; }
    public required BusinessCentralStreamIncompletion Incompletion { get; init; }
    public required ConnectorRunCounters Counters { get; init; }

    /// <summary>This run advanced this stream's checkpoint at least once.</summary>
    public required bool AdvancedCheckpoint { get; init; }

    /// <summary>Fixed connector-authored text, surfaced as a run warning. Never vendor text.</summary>
    public string? Warning { get; init; }

    public bool Completed => Incompletion == BusinessCentralStreamIncompletion.None;
}

/// <summary>
/// THE run-status calculator. One place, one precedence, no branch in the executor may decide a status.
///
/// The ordering exists because several conditions can be true at once and the honest answer is not the
/// last one observed. In particular: <c>skipped</c> is reserved for SAFE CONCURRENCY with no
/// authoritative progress — a source or ingest failure must never be able to wear it, because an
/// operator reading "skipped" would conclude nothing was wrong.
/// </summary>
public static class BusinessCentralSyncRunStatusPolicy
{
    public static ConnectorRunStatus Resolve(
        bool globalAbort,
        IReadOnlyList<BusinessCentralStreamOutcome> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);

        // 1. Infrastructure or global-abort path: missing secret, token failure, a source 401, an ingest
        //    deployment refusal, an unexpected ingest success code, a propagated database failure.
        if (globalAbort) return ConnectorRunStatus.Failed;

        var dispatched = streams.Sum(s => s.Counters.EventsDispatched);
        var failedRecords = streams.Sum(s => s.Counters.FailedRecords);
        var advancedCheckpoint = streams.Any(s => s.AdvancedCheckpoint);
        var anyCleanCompletion = streams.Any(s => s.Completed);
        var madeProgress = dispatched > 0 || advancedCheckpoint;

        // 2. A permanently rejected record — this run's or an earlier run's — is never a clean success.
        if (failedRecords > 0) return ConnectorRunStatus.PartiallySucceeded;

        // 3. A stream-scoped source or transient-ingest failure. Partial only when something else in
        //    this run genuinely worked; otherwise the run failed and must say so.
        if (streams.Any(s => s.Incompletion is BusinessCentralStreamIncompletion.SourceFailure
                                            or BusinessCentralStreamIncompletion.TransientIngestFailure))
        {
            return anyCleanCompletion || madeProgress
                ? ConnectorRunStatus.PartiallySucceeded
                : ConnectorRunStatus.Failed;
        }

        // 4. A bounded, intentional stop. Never "skipped": the operator asked for work that is unfinished.
        if (streams.Any(s => s.Incompletion == BusinessCentralStreamIncompletion.BudgetExhausted))
            return ConnectorRunStatus.PartiallySucceeded;

        // 5. Contention only. Partial when this run still did authoritative work, otherwise skipped.
        if (streams.Any(s => s.Incompletion == BusinessCentralStreamIncompletion.Contention))
        {
            return anyCleanCompletion || madeProgress
                ? ConnectorRunStatus.PartiallySucceeded
                : ConnectorRunStatus.Skipped;
        }

        // 6. Every enabled stream reached its cutoff with nothing outstanding. Zero rows and
        //    all-already-dispatched both land here, and both are genuine successes.
        return ConnectorRunStatus.Success;
    }

    /// <summary>The run's counters are the sum of its streams'. Disabled streams contribute nothing.</summary>
    public static ConnectorRunCounters Aggregate(IReadOnlyList<BusinessCentralStreamOutcome> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);

        return new ConnectorRunCounters(
            streams.Sum(s => s.Counters.RecordsFetched),
            streams.Sum(s => s.Counters.EventsDispatched),
            streams.Sum(s => s.Counters.DuplicatesSkipped),
            streams.Sum(s => s.Counters.FailedRecords));
    }
}
