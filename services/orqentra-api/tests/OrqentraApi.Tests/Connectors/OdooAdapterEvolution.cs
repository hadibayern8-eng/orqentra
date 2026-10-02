using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// RUNTIME EVENT-TYPE H1d — test-only stand-ins for CODE EVOLUTION: a real Odoo adapter that learns a new emittable
/// catalog type, or whose emission metadata now serves a model discovery already reported. Used through the plan
/// source's registry parameter only; the production registry and catalog are never touched.
/// </summary>
internal static class OdooAdapterEvolution
{
    public static IReadOnlyDictionary<string, IOdooModelSyncAdapter> Widened(string model, params string[] extraTypes)
    {
        var registry = OdooAdapterRegistry.All.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        registry[model] = new WidenedAdapter(registry[model], extraTypes);
        return registry;
    }

    public static IReadOnlyDictionary<string, IOdooModelSyncAdapter> NewlySupported(string newModel, string borrowFrom)
    {
        var registry = OdooAdapterRegistry.All.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        registry[newModel] = new RenamedAdapter(registry[borrowFrom], newModel);
        return registry;
    }

    /// <summary>The real adapter, with extra emittable catalog types — "the adapter learned a new event".</summary>
    internal sealed class WidenedAdapter(IOdooModelSyncAdapter inner, string[] extra) : DelegatingAdapter(inner)
    {
        public override IReadOnlyList<DeclarableEventType> EmittableEventTypes =>
            [.. Inner.EmittableEventTypes, .. OdooEventTypes.All.Where(e => extra.Contains(e.EventType))];
    }

    /// <summary>A real adapter's emission metadata under a new model name — "a discovered model became supported".</summary>
    internal sealed class RenamedAdapter(IOdooModelSyncAdapter inner, string model) : DelegatingAdapter(inner)
    {
        public override string ModelName => model;
    }

    internal abstract class DelegatingAdapter(IOdooModelSyncAdapter inner) : IOdooModelSyncAdapter
    {
        protected IOdooModelSyncAdapter Inner { get; } = inner;
        public virtual string ModelName => Inner.ModelName;
        public string DomainName => Inner.DomainName;
        public string SyncKind => Inner.SyncKind;
        public IReadOnlyList<string> RequiredFields => Inner.RequiredFields;
        public IReadOnlyList<string> OptionalFields => Inner.OptionalFields;
        public bool SupportsIncrementalSync => Inner.SupportsIncrementalSync;
        public IReadOnlyList<object[]>? BuildSearchDomain(DateTimeOffset? since) => Inner.BuildSearchDomain(since);
        public IReadOnlyList<string> BuildFieldList(IReadOnlySet<string> availableFields) => Inner.BuildFieldList(availableFields);
        public virtual IReadOnlyList<DeclarableEventType> EmittableEventTypes => Inner.EmittableEventTypes;
        public AdapterEvent? MapRecord(IReadOnlyDictionary<string, object?> record, string connectorId, string organizationId,
            string? connectorTimezone, string? dateFormat) => Inner.MapRecord(record, connectorId, organizationId, connectorTimezone, dateFormat);
    }

}
