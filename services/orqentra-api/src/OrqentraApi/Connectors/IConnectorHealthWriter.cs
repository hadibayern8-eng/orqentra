namespace OrqentraApi.Connectors;

/// <summary>
/// The thresholds that turn a SOURCE-REACHABILITY failure streak into an operator-visible status.
///
/// One definition, named once. The SQL in <c>PostgresConnectorRepository</c> binds these as
/// parameters and the in-memory double evaluates <see cref="StatusAfterFailure"/>, so the numbers
/// cannot drift between the implementation, the tests and the documentation.
/// </summary>
public static class ConnectorHealthThresholds
{
    /// <summary>Consecutive source-reachability failures at which a connector becomes degraded.</summary>
    public const int DegradedAt = 3;

    /// <summary>Consecutive source-reachability failures at which a connector becomes failed.</summary>
    public const int FailedAt = 10;

    /// <summary>
    /// The status a connector holds after <paramref name="nextConsecutiveFailures"/> consecutive
    /// source-reachability failures, given the status it held before.
    ///
    /// FAILED IS STICKY UNTIL A SUCCESS RESETS IT. A connector already failed — whether by a
    /// deterministic configuration fault or by crossing <see cref="FailedAt"/> — must not be
    /// DOWNGRADED to degraded by the next unreachable observation. A missing credential is not
    /// repaired by two more failures, and showing an operator a milder status on more evidence of
    /// breakage would be actively misleading. Only a successful source-reachability observation
    /// clears it.
    ///
    /// This is the reference definition. It has no production caller — production evaluates the same
    /// rule inside one atomic UPDATE — and exists so a test double and a documented table cannot
    /// each invent their own version of it.
    /// </summary>
    public static string StatusAfterFailure(string currentStatus, int nextConsecutiveFailures)
        => currentStatus switch
        {
            ConnectorHealthStatuses.Failed                                => ConnectorHealthStatuses.Failed,
            _ when nextConsecutiveFailures >= FailedAt                    => ConnectorHealthStatuses.Failed,
            _ when nextConsecutiveFailures >= DegradedAt                  => ConnectorHealthStatuses.Degraded,
            _                                                             => ConnectorHealthStatuses.Healthy,
        };
}

/// <summary>
/// The four values <c>connectors.health_status</c> accepts, per the V007 CHECK constraint.
/// </summary>
public static class ConnectorHealthStatuses
{
    public const string Healthy  = "healthy";
    public const string Degraded = "degraded";
    public const string Failed   = "failed";

    /// <summary>
    /// OWNED BY THE CONTROL PLANE, NEVER BY EXECUTION. Enable/Disable decides it; a connector
    /// execution health observation must leave it exactly as it found it.
    /// </summary>
    public const string Disabled = "disabled";
}

/// <summary>
/// THE ONLY WAY CONNECTOR EXECUTION PERSISTS RUNTIME HEALTH.
///
/// WHY THIS EXISTS RATHER THAN <c>IConnectorRepository.UpdateAsync</c>. The whole-row update names
/// twenty-two columns. Writing health through it meant every health observation rewrote
/// <c>ues_mapping</c>, <c>credential_ref</c>, <c>enabled</c>, <c>retry_policy</c> and the rest from
/// an in-memory <c>ConnectorRecord</c> read at some earlier moment — so a health write silently
/// reverted anything that changed in between. Two concrete defects followed:
///
///   * A runtime hint patched by <c>TryPatchGenericRuntimeHintAsync</c> was ERASED by the health
///     write that came a few lines later in the same operation, because the in-memory record
///     predated the patch. The hint's own SQL is surgical precisely to avoid this, and routing
///     health through the whole-row rewrite defeated it from outside.
///   * A concurrent Manage edit — a polling interval, a mapping change — was reverted by whichever
///     connector run finished next.
///
/// Neither was a bug in the health rules. Both were a consequence of the MECHANISM, which is why
/// the fix is a narrow port and not a more careful caller. Every method here names only health
/// columns, so no amount of ordering or forgetfulness can widen the blast radius again.
///
/// NO <c>ConnectorRecord</c> CROSSES THIS BOUNDARY, in either direction. A record parameter would
/// reintroduce the read-modify-write shape, and returning one would make a health write a source of
/// configuration facts. Tenant and connector arrive as the two identifiers the tenant-safe predicate
/// needs, both from an already-trusted execution context.
///
/// NO COUNTER ARITHMETIC HAPPENS IN C#. <see cref="RecordSourceUnreachableAsync"/> increments inside
/// PostgreSQL and evaluates the threshold in the SAME statement, so two concurrent failures for one
/// connector cannot lose an increment. A read-then-write counter would.
///
/// HEALTH IS OBSERVABILITY, NOT AUTHORITY. Nothing here reads or writes
/// <c>configuration_revision</c>, <c>verified_configuration_revision</c> or the pending marker, and
/// no eligibility, verification, tenancy or source-identity decision reads health. The predicate is
/// deliberately (id, organization_id) and nothing more: adding a revision or source_system clause
/// would make a reporting write depend on verification state, which is the coupling this whole
/// programme keeps removing.
///
/// SEMANTICS ARE DISTINCT ON PURPOSE. "The source answered", "the source did not answer", "this
/// connector is misconfigured" and "a sync cycle completed cleanly" are four different facts with
/// four different consequences. A MarkHealthy/MarkFailed pair would force every caller to decide
/// which columns a failure touches, and that decision is exactly what belongs here.
/// </summary>
public interface IConnectorHealthWriter
{
    /// <summary>
    /// THE SOURCE ANSWERED AND AUTHENTICATED, just now.
    ///
    /// Resets <c>consecutive_failures</c> to 0, sets <c>health_status</c> to healthy, and clears
    /// <c>last_error</c> and <c>last_error_occurred_at</c> — the recorded error is the CURRENT
    /// unresolved problem, not a history log, and history lives in <c>odoo_sync_runs</c> and the
    /// audit trail. It clears a deterministic configuration fault too: a connector that just
    /// authenticated is no longer misconfigured.
    ///
    /// Does NOT touch <c>last_successful_sync_at</c>. Reaching a source is not completing a sync,
    /// and a test connection must never make the dashboard claim data moved.
    /// </summary>
    /// <returns>
    /// False when no row was writable for this tenant in its current lifecycle state — see the
    /// contract note on <see cref="RecordSuccessfulSyncAsync"/>.
    /// </returns>
    Task<bool> RecordSourceReachableAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);

    /// <summary>
    /// THE SOURCE COULD NOT BE REACHED OR AUTHENTICATED.
    ///
    /// Increments <c>consecutive_failures</c> atomically, records the error and its timestamp, and
    /// derives <c>health_status</c> from the new count in the same statement:
    /// healthy below <see cref="ConnectorHealthThresholds.DegradedAt"/>, degraded from there, failed
    /// from <see cref="ConnectorHealthThresholds.FailedAt"/>. An already-failed connector stays
    /// failed. <c>last_successful_sync_at</c> is untouched — a failure does not rewrite when data
    /// last moved.
    ///
    /// <paramref name="errorMessage"/> must be the operator-safe diagnostic the caller would already
    /// have returned on the wire. It is persisted and shown, so it must never carry a credential.
    /// </summary>
    Task<bool> RecordSourceUnreachableAsync(
        string organizationId,
        Guid connectorId,
        string errorMessage,
        CancellationToken ct = default);

    /// <summary>
    /// THIS CONNECTOR IS DETERMINISTICALLY MISCONFIGURED and cannot be operated at all.
    ///
    /// Sets <c>health_status</c> to failed IMMEDIATELY, with the error and its timestamp. It does
    /// NOT increment <c>consecutive_failures</c>, and that separation is the point:
    /// <c>consecutive_failures</c> measures a repeated SOURCE-REACHABILITY streak, and a connector
    /// whose expected secret is absent never contacted a source, so counting it would conflate a
    /// configuration fault with a flaky network and would push a connector to "failed" by the
    /// threshold for a reason the threshold does not describe.
    ///
    /// Failing immediately is not a weaker signal than the streak — it is a stronger one. Three
    /// retries prove nothing about a missing credential, so waiting for them would hide a
    /// definitively unusable connector behind a healthy badge.
    ///
    /// The current case is a valid <c>credential_ref</c> whose expected secret is absent from the
    /// store. A Vault OUTAGE is NOT this: the platform being unreachable says nothing about the
    /// connector, and blaming the connector for it would turn one infrastructure incident into a
    /// fleet of false connector failures. That path throws and touches no health column.
    /// </summary>
    Task<bool> RecordConfigurationFaultAsync(
        string organizationId,
        Guid connectorId,
        string errorMessage,
        CancellationToken ct = default);

    /// <summary>
    /// A CLEAN SYNC CYCLE COMPLETED. Advances <c>last_successful_sync_at</c> and nothing else.
    ///
    /// A sync that authenticated, ran its model loop and ended with no failed records is clean —
    /// even when zero upstream records changed, every fetched record was a duplicate, and zero
    /// events were dispatched. "Nothing changed upstream" is the ordinary healthy state of a
    /// connector, and making the timestamp depend on event volume would show a working connector as
    /// stale on every quiet day, which is exactly the alert an operator would learn to ignore.
    ///
    /// It does not set a status and does not touch the failure streak: the reachability observation
    /// earlier in the same run already recorded whether the source answered. Two facts, two calls.
    /// </summary>
    /// <returns>
    /// True when the observation was applied. False means no row was writable: the connector does
    /// not exist, belongs to another tenant, or is DISABLED. This layer deliberately does not
    /// distinguish those — a single UPDATE that matches no row returns no row, so telling them apart
    /// would need a second read, and the answer would change nothing. Tenant existence and access
    /// were already decided upstream by the execution context, and lifecycle is the control plane's.
    /// False is a reporting outcome, never an operation failure.
    /// </returns>
    Task<bool> RecordSuccessfulSyncAsync(
        string organizationId,
        Guid connectorId,
        CancellationToken ct = default);
}
