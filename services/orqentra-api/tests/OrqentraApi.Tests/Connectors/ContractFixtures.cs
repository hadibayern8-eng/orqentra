using System.Text.Json;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// DELIBERATELY BROKEN event-type contract states, and a builder for well-formed ones — TEST ONLY.
///
/// WHY THIS EXISTS. The fixtures repaired before the preflight tool carried '[]', the '{}' column
/// default and a bare string entry BY ACCIDENT: nothing distinguished "this test is about malformed
/// declarations" from "this row just needed a value". A malformed state is now spelled through one of
/// these names, so a malformed contract in a test is a visible decision rather than a leftover.
///
/// NOT A VOCABULARY. Nothing here names a catalog identifier. Well-formed declarations are built from
/// identifiers the caller takes from the production catalogs (OdooEventTypes, BusinessCentralEventTypes),
/// so this helper can never become a second list that drifts from them.
/// </summary>
internal static class ContractFixtures
{
    /// <summary>The database column default: an object where an array belongs.</summary>
    public const string ObjectDefault = "{}";

    /// <summary>An array with no entries. There is no valid zero-type contract.</summary>
    public const string EmptyArray = "[]";

    /// <summary>An entry that is a bare string rather than a definition object.</summary>
    public const string StringEntry = "[\"a-bare-string-entry\"]";

    /// <summary>A definition object whose event_type is whitespace only.</summary>
    public const string BlankType = "[{\"event_type\":\"   \"}]";

    /// <summary>A definition object with no event_type at all.</summary>
    public const string MissingType = "[{\"default_category\":\"commercial\"}]";

    /// <summary>A definition object whose event_type is not a JSON string.</summary>
    public const string NonStringType = "[{\"event_type\":42}]";

    /// <summary>
    /// A well-formed declaration: one definition object per identifier, in order, duplicates kept. Pass
    /// identifiers from the production catalogs — or a deliberately wrong spelling derived from one.
    /// </summary>
    public static string Declaration(params string[] eventTypes)
        => JsonSerializer.Serialize(eventTypes.Select(t => new Dictionary<string, string> { ["event_type"] = t }));
}
