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

    /// <summary>
    /// Odoo API-dialect detection observed while LEGACY configuration owned execution.
    ///
    /// RUNTIME HINT, NOT CONFIGURATION. It is produced by the system during an authenticated
    /// round-trip, not supplied by an operator, so it deliberately has no home in the D1
    /// configuration schema. Mixing the two was one of the findings the configuration framework
    /// exists to correct.
    ///
    /// FLAT, not nested. <c>ConnectorRecord.UesMapping</c> is
    /// <c>Dictionary&lt;string, Dictionary&lt;string,string&gt;&gt;</c>, so an object-of-objects
    /// under one key fails to deserialize — and it would fail on EVERY read of that connector row,
    /// including the connector list and the scheduler, not merely on a configuration read. Two flat
    /// sibling keys keep the column's declared shape honest.
    /// </summary>
    public const string OdooRuntimeLegacy = "_odoo_runtime_legacy";

    /// <summary>
    /// Odoo API-dialect detection observed while GENERIC configuration owned execution, STAMPED
    /// WITH THE EXACT CONFIGURATION REVISION IT WAS OBSERVED FOR.
    ///
    /// The revision stamp is the whole point. A generic desired test may run against a different
    /// URL than the one currently executing, so an unversioned hint could steer traffic to a
    /// dialect detected somewhere else entirely. A consumer uses this hint ONLY when its stamp
    /// equals the connector's current <c>configuration_revision</c>; otherwise it re-detects.
    /// </summary>
    public const string OdooRuntimeGeneric = "_odoo_runtime_generic";

    /// <summary>Every reserved key, ordinal-compared.</summary>
    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal)
        {
            OdooConfig, OdooRuntimeLegacy, OdooRuntimeGeneric,
        };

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
