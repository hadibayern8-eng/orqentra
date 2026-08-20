namespace OrqentraApi.Connectors;

/// <summary>
/// Server-owned entries that live inside <c>connectors.ues_mapping</c> but are NOT UES mappings.
///
/// WHY THIS EXISTS — READ BEFORE ADDING ANYTHING HERE
/// The Odoo connector predates the generic configuration architecture, so its non-secret
/// configuration (url, database, username, api_mode, …) is temporarily stored under the reserved
/// key <c>_odoo_config</c> inside <c>ues_mapping</c> — a column whose declared meaning is
/// "event type → source-field map". That is a known misuse, recorded in the Phase D architecture
/// audit, and it is scheduled to move to a real configuration store.
///
/// The immediate problem this type solves: <c>PUT /v1/connectors/{id}</c> accepts a full
/// <c>ues_mapping</c> replacement, so an ordinary generic connector update — one that only meant to
/// edit event mappings — silently destroyed the connector's Odoo configuration, and a client could
/// equally inject its own. Configuration integrity must not depend on every generic caller knowing
/// about a magic key.
///
/// THIS IS TEMPORARY COMPATIBILITY, NOT THE CONFIGURATION MODEL.
/// Do not add new reserved keys here to give another connector somewhere to put its configuration.
/// The correct destination is the Phase D configuration store; this list should SHRINK to empty
/// when Odoo's configuration migrates, and this file should then be deleted.
///
/// Matching is EXACT and ORDINAL. There is deliberately no case-insensitive or fuzzy matching: a
/// differently-cased key such as "_ODOO_CONFIG" is simply a different dictionary entry and cannot
/// address the reserved one, so treating it as equivalent would only add ambiguity.
/// </summary>
public static class ReservedConnectorMetadataKeys
{
    /// <summary>
    /// Odoo's temporary non-secret configuration payload. Written ONLY by the Odoo configuration
    /// path (<c>OdooConnectorService.ConfigureAsync</c> and its detected-state updates); never by a
    /// generic connector write.
    /// </summary>
    public const string OdooConfig = "_odoo_config";

    /// <summary>Every reserved key, ordinal-compared.</summary>
    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { OdooConfig };

    /// <summary>True if <paramref name="key"/> is EXACTLY a reserved server-owned entry.</summary>
    public static bool IsReserved(string key) => All.Contains(key);

    /// <summary>
    /// The reserved entries a client supplied — which it must not. Empty when the map is clean.
    /// </summary>
    public static IReadOnlyList<string> FindIn<TValue>(IReadOnlyDictionary<string, TValue>? mapping)
        => mapping is null
            ? []
            : mapping.Keys.Where(IsReserved).OrderBy(k => k, StringComparer.Ordinal).ToList();
}
