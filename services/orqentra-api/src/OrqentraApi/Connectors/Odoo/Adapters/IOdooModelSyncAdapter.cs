namespace OrqentraApi.Connectors.Odoo.Adapters;

public static class SyncKind
{
    public const string Snapshot         = "snapshot";
    public const string Event            = "event";
    public const string EventAndSnapshot = "event_and_snapshot";
}

/// <summary>One event produced by an adapter for a single Odoo record.</summary>
public sealed record AdapterEvent(
    object Payload,
    string RecordId,
    string WriteDate,
    string EventType,
    DateTimeNormalizationResult? NormInfo = null);

/// <summary>
/// Stateless adapter for one Odoo model.
/// Adapters are globally registered but only activated when the tenant's discovery
/// sync plan marks that model as available and recommended (SyncEnabledRecommended).
/// Must never throw — all errors must be returned as null from MapRecord.
/// </summary>
public interface IOdooModelSyncAdapter
{
    string ModelName  { get; }
    string DomainName { get; }
    string SyncKind   { get; }
    IReadOnlyList<string> RequiredFields { get; }
    IReadOnlyList<string> OptionalFields { get; }
    bool   SupportsIncrementalSync { get; }

    /// <summary>
    /// Build the Odoo search domain for this fetch.
    /// Each element is a 3-item array [field, op, value].
    /// Returns null to fetch without a domain filter (full snapshot).
    /// </summary>
    IReadOnlyList<object[]>? BuildSearchDomain(DateTimeOffset? since);

    /// <summary>
    /// Build the field list for this request, intersecting known fields with
    /// what's available in the tenant's discovery plan.
    /// </summary>
    IReadOnlyList<string> BuildFieldList(IReadOnlySet<string> availableFields);

    /// <summary>
    /// RUNTIME EVENT-TYPE H1a — EVERY event type <see cref="MapRecord"/> can emit for this model: the complete
    /// branch vocabulary, over-approximated (a branch that a given tenant's data never reaches is still listed).
    /// Each entry is an <see cref="OdooEventTypes"/> catalog entry. Metadata only: nothing on an execution path reads
    /// it yet. Pinned to real mapper behaviour, both directions, by OdooEmittableEventTypesTests.
    /// </summary>
    IReadOnlyList<OrqentraApi.Connectors.Framework.DeclarableEventType> EmittableEventTypes { get; }

    /// <summary>
    /// BUILD ORDER STEP 13, S13-1 — the model's entity subject: catalog metadata, like
    /// <see cref="EmittableEventTypes"/>. Null means the model has none, so its events never carry the
    /// <c>_source_entity_type</c> / <c>_source_entity_name</c> carriers. The default is null, so an implementation
    /// that says nothing is never eligible.
    /// </summary>
    OdooEntitySubject? EntitySubject => null;

    /// <summary>
    /// Map one raw Odoo record to an Orqentra event payload.
    /// Returns null if the record cannot be mapped (counted as failed, not thrown).
    /// </summary>
    AdapterEvent? MapRecord(
        IReadOnlyDictionary<string, object?> record,
        string connectorId,
        string organizationId,
        string? connectorTimezone,
        string? dateFormat);
}
