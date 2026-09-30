using System.Text.Json;
using OrqentraApi.Connectors.Framework;

namespace OrqentraTools.EventTypeDeclarationPreflight;

/// <summary>
/// Classifies one stored event-type declaration against the adapter that owns its source system.
///
/// THE AUTHORITY IS THE REAL REGISTRY. Adapter lookup is <see cref="IConnectorAdapterResolver.TryResolve"/>
/// and every catalog question goes to that adapter's own <see cref="ConnectorAdapterDescriptor"/> —
/// <see cref="ConnectorAdapterDescriptor.CountUndeclarableEventTypes"/> and
/// <see cref="ConnectorAdapterDescriptor.MissingRequiredEventTypes"/>, the same two methods registration
/// enforces with. This class holds no event-type identifier of its own.
///
/// EXACT, NEVER NORMALIZED. Source systems and event types are compared ordinally: no trim, no case
/// folding, no Unicode normalization. A near-miss is reported as what it is rather than quietly repaired.
///
/// PRECEDENCE, FROZEN: UnknownAdapter, Malformed, LegacyEmpty, LegacyUnknown, LegacyMissingRequired, Valid.
/// </summary>
public sealed class DeclarationClassifier(IConnectorAdapterResolver adapters)
{
    public IConnectorAdapterResolver Adapters { get; } =
        adapters ?? throw new ArgumentNullException(nameof(adapters));

    /// <summary>
    /// A classifier over every connector adapter the API assembly defines, held by the real
    /// <see cref="ConnectorAdapterResolver"/> — which also refuses duplicate or empty identities.
    ///
    /// WHY NOT THE API's DI CONTAINER: composing it runs the API's startup guards (runtime database
    /// identity, token-signing keys), so a read-only operator tool would have to fabricate API secrets to
    /// reach it. A descriptor is built purely from the static production catalogs, and this tool never
    /// invokes an adapter operation, so each adapter is constructed WITHOUT its operational dependencies.
    /// A permanent test pins the identities found here to the ones the API host registers.
    /// </summary>
    public static DeclarationClassifier ForRegisteredAdapters()
    {
        var adapterTypes = typeof(IConnectorAdapter).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IConnectorAdapter).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal);

        var adapters = new List<IConnectorAdapter>();
        foreach (var type in adapterTypes)
        {
            var constructor = type.GetConstructors().SingleOrDefault()
                ?? throw new PreflightConfigurationException(
                    $"Connector adapter {type.Name} has no single public constructor; its descriptor cannot be read.");
            adapters.Add((IConnectorAdapter)constructor.Invoke(new object?[constructor.GetParameters().Length]));
        }

        return new DeclarationClassifier(new ConnectorAdapterResolver(adapters));
    }

    public DeclarationClassification Classify(string sourceSystem, string? eventTypeDefinitionsJson)
    {
        var shape = Inspect(eventTypeDefinitionsJson);

        // 1. No adapter, no catalog: structural observations only; catalog counts are not applicable.
        if (!Adapters.TryResolve(sourceSystem, out var adapter) || adapter is null)
        {
            return new DeclarationClassification(
                shape.JsonType, shape.Entries, shape.InvalidEntries, null, null, DeclarationStatus.UnknownAdapter);
        }

        // 2. Not an array: nothing to count against the catalog.
        if (shape.ValidTypes is null)
        {
            return new DeclarationClassification(shape.JsonType, null, null, null, null, DeclarationStatus.Malformed);
        }

        // Catalog counts cover the structurally valid entries, so both stay visible whatever wins below.
        var descriptor = adapter.Descriptor;
        var unknown = descriptor.CountUndeclarableEventTypes(shape.ValidTypes);
        var missing = descriptor.MissingRequiredEventTypes(shape.ValidTypes).Count;

        var status =
            shape.InvalidEntries > 0 ? DeclarationStatus.Malformed :                  // 2
            shape.Entries == 0       ? DeclarationStatus.LegacyEmpty :                // 3
            unknown > 0              ? DeclarationStatus.LegacyUnknown :              // 4
            missing > 0              ? DeclarationStatus.LegacyMissingRequired :      // 5
                                       DeclarationStatus.Valid;                        // 6

        return new DeclarationClassification(
            shape.JsonType, shape.Entries, shape.InvalidEntries, unknown, missing, status);
    }

    private sealed record Shape(string JsonType, int? Entries, int? InvalidEntries, IReadOnlyList<string>? ValidTypes);

    /// <summary>
    /// Structure only. An entry is usable when it is an object whose <c>event_type</c> is a non-blank
    /// JSON string; the string is kept exactly as stored for the ordinal catalog check.
    /// </summary>
    private static Shape Inspect(string? json)
    {
        if (json is null) return new Shape("null", null, null, null);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return new Shape("invalid", null, null, null);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                var kind = root.ValueKind switch
                {
                    JsonValueKind.Object => "object",
                    JsonValueKind.String => "string",
                    JsonValueKind.Number => "number",
                    JsonValueKind.True or JsonValueKind.False => "boolean",
                    JsonValueKind.Null => "null",
                    _ => "invalid",
                };
                return new Shape(kind, null, null, null);
            }

            var types = new List<string>();
            int entries = 0, invalid = 0;
            foreach (var entry in root.EnumerateArray())
            {
                entries++;
                if (entry.ValueKind == JsonValueKind.Object
                    && entry.TryGetProperty("event_type", out var eventType)
                    && eventType.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(eventType.GetString()))
                {
                    types.Add(eventType.GetString()!);
                }
                else
                {
                    invalid++;
                }
            }

            return new Shape("array", entries, invalid, types);
        }
    }
}
