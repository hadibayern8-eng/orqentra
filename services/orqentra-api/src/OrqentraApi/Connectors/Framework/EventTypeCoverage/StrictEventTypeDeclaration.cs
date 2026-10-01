using System.Collections.Frozen;
using System.Text.Json;

namespace OrqentraApi.Connectors.Framework.EventTypeCoverage;

/// <summary>
/// Why a stored declaration is unusable — a closed code, never the stored value. The first offending entry
/// decides. The SAME codes, in the same precedence, as orqentra-validate's <c>parseStoredDeclaration</c>
/// (services/orqentra-validate/src/contract/connector-event-contract.ts): one declaration semantics on both
/// sides of the pipeline, pinned by a shared test-vector table.
/// </summary>
public enum EventTypeDeclarationDefect
{
    /// <summary>Not valid JSON, or valid JSON that is not an array (including JSON null and a missing value).</summary>
    NotArray,

    /// <summary><c>[]</c> — there is no valid zero-type contract; "empty = accept all" is gone.</summary>
    Empty,

    EntryNotObject,
    EventTypeMissing,
    EventTypeNotString,

    /// <summary>Blank by .NET <see cref="string.IsNullOrWhiteSpace(string?)"/> — validate's BLANK rule.</summary>
    EventTypeBlank,
}

/// <summary>
/// RUNTIME EVENT-TYPE H1a — the strict reading of a connector's stored <c>event_type_definitions</c>.
///
/// <para>
/// USABLE means: a JSON array, non-empty, and EVERY entry an object with an own <c>event_type</c> that is a
/// non-blank JSON string. One invalid entry makes the whole declaration unusable. Other entry properties are not the
/// coverage contract and are ignored. Identifiers are kept EXACTLY — no trim, case folding, Unicode normalization,
/// aliasing or coercion — and duplicates collapse into one ordinal set member, so a repeated entry never widens
/// anything.
/// </para>
///
/// <para>
/// PURE. No database, no logging. The result never carries the stored JSON: an unusable declaration is a closed
/// <see cref="EventTypeDeclarationDefect"/> only.
/// </para>
/// </summary>
public sealed class StrictEventTypeDeclaration
{
    private StrictEventTypeDeclaration(FrozenSet<string>? declared, EventTypeDeclarationDefect? defect)
    {
        DeclaredEventTypes = declared;
        Defect = defect;
    }

    /// <summary>True when the declaration is a usable contract.</summary>
    public bool IsUsable => DeclaredEventTypes is not null;

    /// <summary>The declared identifiers, ordinal. Null when unusable.</summary>
    public FrozenSet<string>? DeclaredEventTypes { get; }

    /// <summary>Why the declaration is unusable. Null when usable.</summary>
    public EventTypeDeclarationDefect? Defect { get; }

    /// <summary>Parses the stored column text (<c>event_type_definitions::text</c>), treated as untrusted state.</summary>
    public static StrictEventTypeDeclaration Parse(string? storedJson)
    {
        if (storedJson is null) return Unusable(EventTypeDeclarationDefect.NotArray);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(storedJson);
        }
        catch (JsonException)
        {
            return Unusable(EventTypeDeclarationDefect.NotArray);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array) return Unusable(EventTypeDeclarationDefect.NotArray);
            if (root.GetArrayLength() == 0) return Unusable(EventTypeDeclarationDefect.Empty);

            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in root.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) return Unusable(EventTypeDeclarationDefect.EntryNotObject);
                if (!entry.TryGetProperty("event_type", out var eventType)) return Unusable(EventTypeDeclarationDefect.EventTypeMissing);
                if (eventType.ValueKind != JsonValueKind.String) return Unusable(EventTypeDeclarationDefect.EventTypeNotString);

                var value = eventType.GetString()!;
                if (string.IsNullOrWhiteSpace(value)) return Unusable(EventTypeDeclarationDefect.EventTypeBlank);
                declared.Add(value);
            }

            return new StrictEventTypeDeclaration(declared.ToFrozenSet(StringComparer.Ordinal), null);
        }
    }

    private static StrictEventTypeDeclaration Unusable(EventTypeDeclarationDefect defect) => new(null, defect);
}
