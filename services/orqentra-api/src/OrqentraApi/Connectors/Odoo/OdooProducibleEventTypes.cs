using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// The Odoo producible-set calculation for one FROZEN plan, with an INTERNAL diagnostic.
///
/// <see cref="UnsupportedModels"/> is for operators and tests only — model names are tenant discovery facts and are
/// never part of an API-safe coverage result (<see cref="EventTypeCoverageResult"/> carries identifiers only).
/// </summary>
public sealed record OdooProducibleEventTypesCalculation(
    ProducibleEventTypes Producible,
    IReadOnlyList<string> UnsupportedModels);

/// <summary>
/// RUNTIME EVENT-TYPE H1a — what a FROZEN Odoo execution plan can emit.
///
/// <para>
/// THE CALLER FREEZES THE PLAN; THIS CLASS NEVER READS DISCOVERY. A sync plan is the latest snapshot's
/// recommended ∧ accessible models (or the <c>sale.order</c> fallback when there is no usable snapshot); a backfill plan
/// is its explicit <c>entities</c>, honoured AS REQUESTED (D-H1-4), or the same rule. That policy lives with execution
/// and is not changed here — this calculation takes the model list exactly as supplied.
/// </para>
///
/// <para>
/// PRODUCIBLE = the union, over the plan's models that have a production adapter, of that adapter's complete branch
/// vocabulary (<see cref="IOdooModelSyncAdapter.EmittableEventTypes"/>). It is NEVER the 32-type catalog. Duplicate
/// models collapse.
/// </para>
///
/// <para>
/// UNSUPPORTED MODELS CONTRIBUTE NOTHING — BECAUSE EXECUTION SKIPS THEM. Both emitting paths resolve the adapter
/// first and skip a model with none before any mapping or dispatch (<c>OdooModelSyncOrchestrator</c>:
/// <c>SkipReason.NoAdapter</c>; <c>OdooBackfillExecutor</c>: "No adapter registered for this model"). They are listed
/// in the internal diagnostic so the skip is explicit, never silent.
/// </para>
///
/// <para>
/// UNDETERMINABLE, DETERMINISTICALLY:
/// a null plan or a null / blank model entry (<see cref="ProducibleEventTypesUndeterminableReason.PlanInvalid"/>);
/// an adapter whose emittable set is empty, holds a null, or names anything outside <see cref="OdooEventTypes.All"/>
/// (<see cref="ProducibleEventTypesUndeterminableReason.AdapterInconsistent"/>).
/// </para>
///
/// <para>PURE AND NOT WIRED (H1a): no database, logging or I/O, and no execution path calls it yet.</para>
/// </summary>
public static class OdooProducibleEventTypes
{
    /// <summary>The calculation against the production adapter registry.</summary>
    public static OdooProducibleEventTypesCalculation ForFrozenPlan(IReadOnlyList<string>? plannedModels)
        => ForFrozenPlan(plannedModels, OdooAdapterRegistry.All);

    /// <summary>The calculation against a supplied registry (the production one, or a test double).</summary>
    public static OdooProducibleEventTypesCalculation ForFrozenPlan(
        IReadOnlyList<string>? plannedModels,
        IReadOnlyDictionary<string, IOdooModelSyncAdapter> registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var none = Array.AsReadOnly(Array.Empty<string>());

        if (plannedModels is null)
            return new(ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid), none);

        var catalog = OdooEventTypes.All.Select(e => e.EventType).ToHashSet(StringComparer.Ordinal);
        var producible = new List<string>();
        var unsupported = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var model in plannedModels)
        {
            if (string.IsNullOrWhiteSpace(model))
                return new(ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid), none);
            if (!seen.Add(model)) continue;

            if (!registry.TryGetValue(model, out var adapter))
            {
                unsupported.Add(model);
                continue;
            }

            var emittable = adapter.EmittableEventTypes;
            if (emittable is null || emittable.Count == 0)
                return new(ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.AdapterInconsistent), none);

            foreach (var entry in emittable)
            {
                if (entry is null || !catalog.Contains(entry.EventType))
                    return new(ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.AdapterInconsistent), none);
                producible.Add(entry.EventType);
            }
        }

        return new(ProducibleEventTypes.Determined(producible), Array.AsReadOnly(unsupported.ToArray()));
    }
}
