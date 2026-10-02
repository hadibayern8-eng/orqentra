using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// RUNTIME EVENT-TYPE H1c — the Odoo connector's CURRENT NORMAL executable plan, for declaration replacement.
///
/// <para>
/// THE SAME PLAN H1b ADMITS A NORMAL SYNC ON, BY CONSTRUCTION: ONE read of the latest discovery snapshot
/// (<see cref="IOdooDiscoveryRepository.GetLatestSnapshotAsync"/>, "latest" by <c>discovered_at</c>), turned into the
/// plan by the one policy <see cref="OdooSyncPlan.FromSnapshot"/> (no usable snapshot → the <c>sale.order</c>
/// fallback; otherwise the recommended ∧ accessible models), and its producible set by
/// <see cref="OdooProducibleEventTypes"/> (models without an adapter contribute nothing). Nothing is re-implemented
/// here, so the replacement check can never drift from the run check.
/// </para>
///
/// <para>
/// READ ONCE, NEVER AGAIN. A snapshot committed after this read changes the NEXT run, whose H1b admission is the
/// backstop; the replacement does not re-read it. No Odoo call, no Vault, no discovery, no sync.
/// </para>
///
/// <para>
/// THE ADAPTER REGISTRY IS THE LIVE CODE. Production always uses <see cref="Adapters.OdooAdapterRegistry.All"/> (the
/// default); the registry parameter exists so the H1d code-evolution proofs can show that a newly emittable type or a
/// newly adapter-backed model changes the producible set — i.e. that coverage is judged against the current
/// executable code, never against a stored catalog.
/// </para>
/// </summary>
public sealed class OdooCurrentPlanCoverageSource(
    IOdooDiscoveryRepository discovery,
    IReadOnlyDictionary<string, Adapters.IOdooModelSyncAdapter>? adapterRegistry = null) : IConnectorCurrentPlanCoverageSource
{
    private readonly IReadOnlyDictionary<string, Adapters.IOdooModelSyncAdapter> _registry =
        adapterRegistry ?? Adapters.OdooAdapterRegistry.All;

    public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

    public async Task<ConnectorCurrentPlanObservation> ObserveCurrentNormalPlanAsync(
        ConnectorCurrentPlanFacts facts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var snapshot = await discovery.GetLatestSnapshotAsync(facts.OrganizationId, facts.ConnectorId, ct);
        var plan = OdooSyncPlan.FromSnapshot(snapshot);
        var producible = OdooProducibleEventTypes.ForFrozenPlan(plan.TargetModels, _registry).Producible;

        // Internal only: which observation the decision used. A snapshot id, never a model name.
        var basis = snapshot is null
            ? "odoo:no-snapshot:fallback"
            : plan.FallbackMode
                ? $"odoo:snapshot:{snapshot.SnapshotId:D}:fallback"
                : $"odoo:snapshot:{snapshot.SnapshotId:D}";

        return new ConnectorCurrentPlanObservation(producible, basis);
    }
}
