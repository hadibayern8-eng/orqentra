using System.Collections.Frozen;

namespace OrqentraApi.Connectors.Framework.EventTypeCoverage;

/// <summary>
/// Why an adapter could not say what a frozen plan can emit. A DETERMINISTIC plan / adapter inconsistency — never an
/// infrastructure failure: an infrastructure failure throws and is never a coverage answer.
/// </summary>
public enum ProducibleEventTypesUndeterminableReason
{
    /// <summary>The frozen plan itself is not a plan the adapter executes (null, blank entries, no enabled stream).</summary>
    PlanInvalid,

    /// <summary>The adapter's own emission metadata is inconsistent (empty, or outside its declarable catalog).</summary>
    AdapterInconsistent,
}

/// <summary>
/// RUNTIME EVENT-TYPE H1a — the event types ONE frozen execution plan can stamp into
/// <c>payload._source_event_type</c>, as computed by the adapter that owns the plan.
///
/// <para>
/// SOURCE-NEUTRAL. This type knows no source system, model, entity or toggle: the adapter derives the set and hands
/// over identifiers only. A plan that emits nothing (for example a sync whose discovery plan selects no model) is a
/// DETERMINED empty set, not an undeterminable one.
/// </para>
/// </summary>
public sealed class ProducibleEventTypes
{
    private ProducibleEventTypes(FrozenSet<string>? eventTypes, ProducibleEventTypesUndeterminableReason? reason)
    {
        EventTypes = eventTypes;
        UndeterminableReason = reason;
    }

    /// <summary>True when the adapter determined the set.</summary>
    public bool IsDetermined => EventTypes is not null;

    /// <summary>The producible identifiers, ordinal. Null when undeterminable.</summary>
    public FrozenSet<string>? EventTypes { get; }

    /// <summary>Why the set could not be determined. Null when determined.</summary>
    public ProducibleEventTypesUndeterminableReason? UndeterminableReason { get; }

    /// <summary>A determined set. Identifiers are kept exactly; a null or blank identifier is an adapter defect.</summary>
    public static ProducibleEventTypes Determined(IEnumerable<string> eventTypes)
    {
        ArgumentNullException.ThrowIfNull(eventTypes);
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var eventType in eventTypes)
        {
            if (string.IsNullOrWhiteSpace(eventType))
                return Undeterminable(ProducibleEventTypesUndeterminableReason.AdapterInconsistent);
            set.Add(eventType);
        }
        return new ProducibleEventTypes(set.ToFrozenSet(StringComparer.Ordinal), null);
    }

    public static ProducibleEventTypes Undeterminable(ProducibleEventTypesUndeterminableReason reason)
        => new(null, reason);
}
