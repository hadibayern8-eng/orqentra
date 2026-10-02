using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The shared Odoo discovery facade: one entry point for the generic connector-id route and the
/// legacy sole-instance route, and the place Odoo maps a generic run onto the answer each of those
/// routes already owes its caller.
///
/// LIVE ON THE GENERIC OPERATIONAL ORCHESTRATOR. Ordinary discovery no longer resolves its own
/// eligibility: it hands a trusted context to
/// <see cref="IConnectorOperationOrchestrator{TConfiguration, TRequest, TResult}"/>, which performs
/// the one ownership read, applies the generic operational invariant, proves the executor's source
/// identity against the persisted one, and only then reaches
/// <see cref="OdooDiscoveryExecutor"/> with an already-approved configuration. This service holds
/// no eligibility service, no runtime-configuration builder, no configuration repository, no secret
/// store, no API client factory and no executor — there is nothing here to bypass the gate with.
///
/// IT NO LONGER READS THE CONNECTOR ROW TO EXECUTE. That read existed to echo back an id the caller
/// already had and to re-assert the source system from a SEPARATE row version. The generic gate now
/// reads ownership once and checks source identity twice against THAT row — the builder's identity
/// inside the eligibility service and the executor's inside the orchestrator — so the extra read
/// added a second row version without adding a fact. Discovery writes no health, so nothing after
/// admission needs the connector record at all. The remaining reads are the controller's tenant
/// boundary and the gate's own ownership read.
///
/// THREE OUTCOMES, NOT TWO. A missing or cross-tenant connector is NOT an ordinary block: mapping
/// every refused run onto a failed snapshot would turn a deletion race — and every cross-tenant id —
/// into HTTP 200 with a failure body, silently replacing a security-relevant 404. NotFound is
/// therefore rethrown as the same <see cref="KeyNotFoundException"/> the previous connector read
/// produced, and no second read is performed to recover it: the run already says so.
/// </summary>
public sealed class OdooDiscoveryService(
    IConnectorOperationOrchestrator<
        OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot> discovery)
    : IOdooDiscoveryService
{
    /// <summary>
    /// Runs discovery for the connector named on the trusted context.
    ///
    /// THE CONTEXT IS PASSED THROUGH, NOT REBUILT. On the generic route it is the exact instance the
    /// controller minted from the validated JWT, the route id, the subject claim and the request
    /// provenance; reconstructing a thinner one here would discard attribution the platform already
    /// established. Provenance stays descriptive and is never an eligibility input.
    /// </summary>
    public async Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
        => (await RunDiscoveryWithCoverageAsync(context, ct)).Snapshot;

    /// <summary>
    /// The one orchestrated discovery run, carrying the orchestrator's OBSERVATIONAL next-run coverage (Runtime
    /// Event-Type H1c). A refused run reports none: no coverage result is fabricated for a discovery that did not run.
    /// </summary>
    public async Task<OdooDiscoveryRunOutcome> RunDiscoveryWithCoverageAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Named for the caller's benefit only — the gate reads the connector id off the context
        // itself and refuses a context without one rather than inferring a sole instance.
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException(
                "Odoo discovery requires an explicit ConnectorId on the execution context. An "
                + "organization may own several Odoo connector instances, so the instance cannot be "
                + "inferred from the organization alone.",
                nameof(context));

        var run = await discovery.RunAsync(context, default, ct);

        // ── NOT FOUND: missing, or another tenant's. Deliberately the same answer ──
        // The generic layer already established this from its own ownership read, so recovering the
        // 404 costs no second read. The message matches what the previous connector read produced,
        // because a caller must not be able to tell the two implementations apart.
        if (run.Eligibility == ConnectorExecutionEligibility.NotFound)
            throw new KeyNotFoundException($"Connector {connectorId} not found");

        // ── REFUSED BY STATE: the existing failed snapshot, unchanged ─────────────
        // No Vault call, no network call and no snapshot row: the executor was never reached. The
        // reason is the generic layer's own bounded diagnostic, which carries the same wording the
        // previous resolver produced for every reachable state.
        if (!run.Ran)
            return new(OdooDiscoverySnapshotFactory.Failed(
                context.OrganizationId, connectorId,
                run.Reason ?? "Configuration is not eligible for execution."), null);

        return new(run.Result!, run.EventTypeCoverage);
    }

    // The persisted READS (GetLatestSnapshotAsync, GetSyncPlanAsync) served only the source-wide GET
    // routes and retired with them in C+1. With them went this service's connector-service and
    // discovery-repository dependencies: the facade now holds the orchestrator and nothing else.
}
