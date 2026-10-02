namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// The outcome of ONE generic operational execution attempt: either the source ran and produced its
/// own result, or connector STATE refused admission and nothing happened.
///
/// MINIMAL BY CONSTRUCTION, AND DELIBERATELY SMALLER THAN THE RESOLUTION IT COMES FROM.
///
/// DELIBERATELY ABSENT:
///   - <c>ConnectorOwnershipState</c> — a caller that could see it could act on the two Odoo
///     migration states, which is exactly what must not spread. The generic layer already decided.
///   - the approved-facts projection the gate mints for a source builder, and the ownership row
///     behind it — those are the DECISION INPUTS. Handing them back invites a consumer to
///     re-litigate a decision that has already been made, and the row in particular would leak
///     the frozen legacy snapshot and the credential reference.
///   - <c>ConfigurationRevision</c> — omitted ON PURPOSE. No current invariant needs it: operational
///     execution is START-TIME ADMISSION and writes no durable claim that an epoch is proven, so
///     there is nothing here for a revision to fence. The two places an executed epoch would be
///     genuinely useful — <c>odoo_discovery_snapshots</c> and <c>odoo_sync_runs</c> — have no column
///     to record it in, and adding one needs a migration this workstream does not create. Carrying
///     it "in case" would also force a misleading value onto every blocked run, where no epoch was
///     executed at all; <c>0</c> would read as a real epoch. The source's own approved
///     configuration already carries its revision for the one claim-like write that needs it, the
///     runtime hint, which fences itself.
///
/// <c>TResult</c> IS OPAQUE. The framework never inspects it. It exists so a source can map a
/// blocked run into whatever shape that operation's entry point already owes its caller — a failed
/// discovery snapshot, a skipped sync result with its stable blocked reason, or a thrown conflict
/// for backfill — without the generic layer learning any of those vocabularies.
/// </summary>
public sealed record ConnectorOperationalRun<TResult>
{
    private ConnectorOperationalRun() { }

    /// <summary>Whether the source was admitted, refused by state, or the connector was not found.</summary>
    public required ConnectorExecutionEligibility Eligibility { get; init; }

    /// <summary>
    /// What the source produced. Populated ONLY when <see cref="Ran"/> is true.
    ///
    /// Nullable because a blocked run has no result — not because a source may return null. A
    /// source whose operation legitimately has no output declares that in its own
    /// <c>TResult</c>.
    /// </summary>
    public TResult? Result { get; private init; }

    /// <summary>
    /// Why connector STATE refused admission. Populated ONLY when blocked.
    ///
    /// The same closed internal vocabulary the eligibility service produces — not a wire contract.
    /// Each member already corresponds 1:1 to a stable public reason a source can map onto.
    /// </summary>
    public ConnectorExecutionBlockedReason? BlockedReason { get; private init; }

    /// <summary>
    /// Safe operator-facing diagnostic from the generic layer. Never a configuration value, never a
    /// credential, never internal exception text.
    /// </summary>
    public string? Reason { get; private init; }

    /// <summary>
    /// True only when the source executor actually ran. A caller branches on THIS, never on
    /// <see cref="Result"/> being non-null — a source result type could itself be nullable.
    /// </summary>
    public bool Ran => Eligibility == ConnectorExecutionEligibility.Eligible;

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c — the observational coverage of the NEXT normal run's plan, for an executor that reports
    /// one (<see cref="IConnectorNextRunPlanReporter{TConfiguration, TResult}"/>), judged against the declaration the
    /// gate read for THIS run. Null when the executor reports nothing.
    /// </summary>
    public global::OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageResult? EventTypeCoverage { get; private init; }

    /// <summary>
    /// Minted only by the orchestrator, after the source executor returned. Internal so no consumer
    /// can fabricate a "ran" outcome for a connector the generic layer would have refused.
    /// </summary>
    internal static ConnectorOperationalRun<TResult> Executed(
        TResult result, global::OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageResult? eventTypeCoverage = null) =>
        new()
        {
            Eligibility = ConnectorExecutionEligibility.Eligible,
            Result = result,
            EventTypeCoverage = eventTypeCoverage,
        };

    internal static ConnectorOperationalRun<TResult> Blocked(
        ConnectorExecutionBlockedReason reason, string? diagnostic) =>
        new()
        {
            Eligibility = ConnectorExecutionEligibility.Blocked,
            BlockedReason = reason,
            Reason = diagnostic,
        };

    /// <summary>
    /// Missing, or another tenant's. Deliberately the same answer, matching the eligibility service
    /// and the connector-id routes.
    /// </summary>
    internal static ConnectorOperationalRun<TResult> NotFound(string? diagnostic) =>
        new()
        {
            Eligibility = ConnectorExecutionEligibility.NotFound,
            Reason = diagnostic,
        };
}
