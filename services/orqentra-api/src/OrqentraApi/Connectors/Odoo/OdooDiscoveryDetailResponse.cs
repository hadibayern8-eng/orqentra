using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Odoo-specific discovery detail — the future response of
/// <c>GET /v1/connectors/{connectorId}/odoo/discovery-detail</c> (not implemented in C+1-B).
///
/// DELIBERATELY ODOO-ONLY. This lives in the Odoo namespace, not the generic
/// <c>OrqentraApi.Connectors.Framework</c>/<c>.Framework.Reads</c> contract namespace, and nothing
/// in those namespaces references it. There is no generic "detail provider" abstraction and none is
/// approved — a future second adapter that needs its own source-specific discovery detail gets its
/// own strongly typed route and its own response type under its own namespace, reviewed on its own;
/// it never extends or shares this type.
///
/// Contains ONLY the four fields verified live against <c>OdooDiscoveryPanel.tsx</c> — every other
/// field the legacy <c>OdooDiscoverySnapshot</c>/<c>OdooSyncPlan</c> DTOs carry (<c>modules</c>,
/// <c>modules_detected</c>, <c>sync_type</c>, <c>priority</c>, <c>required_fields_available</c>,
/// <c>available_fields</c>, <c>missing_fields</c>, <c>sync_enabled_recommended</c>, and
/// <c>OdooSyncPlan</c>'s duplicate copies of these same four fields) is dead weight the panel never
/// reads and is deliberately not carried forward.
/// </summary>
public sealed record OdooDiscoveryDetailResponse(
    [property: JsonPropertyName("odoo_version")] string? OdooVersion,
    [property: JsonPropertyName("api_mode")]     string? ApiMode,
    [property: JsonPropertyName("timezone")]     string? Timezone,
    [property: JsonPropertyName("date_format")]  string? DateFormat
);
