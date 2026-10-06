namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// BUILD ORDER STEP 13, S13-1 — THE APPROVED ENTITY TYPE VOCABULARY (operator decision D-S13-2, 2026-10-05).
///
/// PLATFORM-OWNED AND CLOSED. An adapter's source-model catalog may only ever name one of these literals as the
/// entity class of a source model; nothing here is derived from vendor data, configuration, an event type or a
/// display label. A source model that fits none of them has NO entity subject — it is never forced into the
/// nearest-sounding class, and no "unknown" class exists to fall back to. Widening this set is a new vocabulary
/// decision, never an adapter change: the future V044 CHECK constraint enforces the same seven values.
///
/// Matched ORDINALLY everywhere ("Party" is not "party").
/// </summary>
public static class EntitySubjectTypes
{
    public const string Equipment = "equipment";
    public const string Team = "team";
    public const string Location = "location";
    public const string System = "system";
    public const string Person = "person";

    /// <summary>An external business party — customer, vendor or contact, company or individual.</summary>
    public const string Party = "party";

    public const string Product = "product";

    public static readonly IReadOnlySet<string> Approved =
        new HashSet<string>(StringComparer.Ordinal)
        {
            Equipment, Team, Location, System, Person, Party, Product,
        };
}
