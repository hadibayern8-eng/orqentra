using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// RUNTIME EVENT-TYPE H1b — ONE Odoo sync run's FROZEN plan: the models it will sync and the source fields each may
/// read, derived from ONE discovery-snapshot read at admission.
///
/// <para>
/// THE SNAPSHOT POLICY IS UNCHANGED, ONLY MOVED. Exactly what <c>OdooModelSyncOrchestrator.RunAsync</c> derived inside
/// the run before H1b:
/// </para>
/// <list type="bullet">
///   <item>"latest" = the newest snapshot by <c>discovered_at</c>, WHATEVER its status
///   (<c>IOdooDiscoveryRepository.GetLatestSnapshotAsync</c>);</item>
///   <item>no snapshot, or a <c>failed</c> one → the <c>sale.order</c> fallback, with the same warning;</item>
///   <item>otherwise every <c>sync_enabled_recommended ∧ accessible</c> model of that snapshot, in its order — a
///   <c>partial</c> snapshot contributes the models it lists, and an empty recommended set syncs nothing;</item>
///   <item>each model's field set comes from the FIRST entry naming it in the same snapshot (a failed snapshot's
///   entries included), else the empty set.</item>
/// </list>
/// <para>
/// A newer failed snapshot shadowing an older good one is recorded debt, deliberately not changed here.
/// </para>
///
/// <para>
/// WHY FROZEN. Coverage is decided on <see cref="TargetModels"/>, and the run executes these same models with these
/// same field sets — a discovery refresh that lands after admission changes the NEXT run, never this one.
/// </para>
/// </summary>
public sealed record OdooSyncPlan
{
    private OdooSyncPlan() { }

    /// <summary>The fallback warning — byte-identical to the pre-H1b one.</summary>
    public const string FallbackWarning =
        "No discovery snapshot found. Falling back to sale.order only. Run discovery to enable multi-model sync.";

    /// <summary>The models this run will sync, in order. Models without an adapter are still listed and skipped.</summary>
    public required IReadOnlyList<string> TargetModels { get; init; }

    /// <summary>True when the run uses the <c>sale.order</c> fallback.</summary>
    public required bool FallbackMode { get; init; }

    /// <summary>The plan's own warnings (the fallback warning, or none).</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    private IReadOnlyDictionary<string, IReadOnlySet<string>> FieldsByModel { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

    /// <summary>The source fields a model may read under this plan; empty when the snapshot does not list it.</summary>
    public IReadOnlySet<string> AvailableFieldsFor(string model)
        => FieldsByModel.TryGetValue(model, out var fields) ? fields : new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Freezes the plan from the ONE snapshot read at admission (null when the connector has none).</summary>
    public static OdooSyncPlan FromSnapshot(OdooDiscoverySnapshot? snapshot)
    {
        var fields = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        if (snapshot is not null)
        {
            foreach (var domain in snapshot.SyncPlan.Domains)
                foreach (var m in domain.Models)
                    fields.TryAdd(m.Model, new HashSet<string>(m.AvailableFields, StringComparer.Ordinal));
        }

        if (snapshot is null || snapshot.Status == "failed")
        {
            return new OdooSyncPlan
            {
                TargetModels = Array.AsReadOnly(new[] { "sale.order" }),
                FallbackMode = true,
                Warnings = Array.AsReadOnly(new[] { FallbackWarning }),
                FieldsByModel = fields,
            };
        }

        var models = new List<string>();
        foreach (var domain in snapshot.SyncPlan.Domains)
            foreach (var m in domain.Models)
                if (m.SyncEnabledRecommended && m.Accessible)
                    models.Add(m.Model);

        return new OdooSyncPlan
        {
            TargetModels = Array.AsReadOnly(models.ToArray()),
            FallbackMode = false,
            Warnings = Array.AsReadOnly(Array.Empty<string>()),
            FieldsByModel = fields,
        };
    }
}

/// <summary>
/// RUNTIME EVENT-TYPE H1b — the Odoo sync executor's request: the caller's generic request plus the plan frozen at
/// admission. Mirrors <see cref="OdooBackfillExecution"/>, whose plan was already frozen before H1b.
///
/// <see cref="Plan"/> is null only on the way IN: the executor's <c>FreezePlanAsync</c> returns a copy carrying the
/// frozen plan, the orchestrator hands THAT copy to <c>ExecuteAsync</c>, and <c>ExecuteAsync</c> refuses to run
/// without one — so no sync can execute a plan coverage never saw.
/// </summary>
public sealed record OdooSyncExecution
{
    public required ConnectorSyncRequest Request { get; init; }

    public OdooSyncPlan? Plan { get; init; }
}
