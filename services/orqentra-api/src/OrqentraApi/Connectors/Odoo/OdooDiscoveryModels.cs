using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Priority classification of a model in the sync plan.
/// </summary>
public static class ModelPriority
{
    public const string Core     = "core";
    public const string Optional = "optional";
    public const string Context  = "context";
}

/// <summary>
/// Domain/module grouping for a set of related models.
/// </summary>
public static class ModelDomain
{
    public const string CompanyContext = "company_context";
    public const string Sales          = "sales";
    public const string Crm            = "crm";
    public const string Finance        = "finance";
    public const string Inventory      = "inventory";
    public const string Purchase       = "purchase";
    public const string Products       = "products";
    public const string Pos            = "pos";
    public const string Manufacturing  = "manufacturing";
    public const string Projects       = "projects";
}

/// <summary>
/// Discovery result for a single model, including field availability and access status.
/// </summary>
public sealed class OdooDiscoveryModelResult
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = "";

    [JsonPropertyName("available")]
    public bool Available { get; init; }

    [JsonPropertyName("accessible")]
    public bool Accessible { get; init; }

    [JsonPropertyName("sync_enabled_recommended")]
    public bool SyncEnabledRecommended { get; init; }

    [JsonPropertyName("sync_type")]
    public string SyncType { get; init; } = "none";

    [JsonPropertyName("priority")]
    public string Priority { get; init; } = ModelPriority.Optional;

    [JsonPropertyName("required_fields_available")]
    public bool RequiredFieldsAvailable { get; init; }

    [JsonPropertyName("available_fields")]
    public IReadOnlyList<string> AvailableFields { get; init; } = [];

    [JsonPropertyName("missing_fields")]
    public IReadOnlyList<string> MissingFields { get; init; } = [];

    [JsonPropertyName("warnings")]
    public IReadOnlyList<string> Warnings { get; init; } = [];

    [JsonPropertyName("access_error")]
    public string? AccessError { get; init; }
}

/// <summary>
/// A logical grouping of models within a domain (e.g., "sales", "finance").
/// </summary>
public sealed class OdooDiscoveryDomain
{
    [JsonPropertyName("domain")]
    public string Domain { get; init; } = "";

    [JsonPropertyName("status")]
    public string Status { get; init; } = "unavailable"; // "available" | "partial" | "unavailable"

    [JsonPropertyName("priority")]
    public string Priority { get; init; } = ModelPriority.Optional;

    [JsonPropertyName("models")]
    public IReadOnlyList<OdooDiscoveryModelResult> Models { get; init; } = [];
}

/// <summary>
/// Full sync plan for a tenant's Odoo connector, carried inside the discovery snapshot. Persisted
/// with the snapshot and projected onto the generic discovery entities; the route that once
/// returned it on its own (GET /v1/connectors/odoo/sync-plan) was deleted in C+1.
/// </summary>
public sealed class OdooSyncPlanResponse
{
    [JsonPropertyName("organization_id")]
    public string OrganizationId { get; init; } = "";

    [JsonPropertyName("connector_id")]
    public string ConnectorId { get; init; } = "";

    [JsonPropertyName("odoo_version")]
    public string? OdooVersion { get; init; }

    [JsonPropertyName("api_mode")]
    public string? ApiMode { get; init; }

    [JsonPropertyName("timezone")]
    public string? Timezone { get; init; }

    [JsonPropertyName("date_format")]
    public string? DateFormat { get; init; }

    [JsonPropertyName("modules_detected")]
    public IReadOnlyList<string> ModulesDetected { get; init; } = [];

    [JsonPropertyName("domains")]
    public IReadOnlyList<OdooDiscoveryDomain> Domains { get; init; } = [];

    [JsonPropertyName("recommended_next_syncs")]
    public IReadOnlyList<string> RecommendedNextSyncs { get; init; } = [];
}

/// <summary>
/// A persisted discovery snapshot for a tenant's Odoo connector.
/// Returned by POST /v1/connectors/odoo/discovery/run. The source-wide READ of it
/// (GET /v1/connectors/odoo/discovery) is a 410 tombstone since C+1.
/// </summary>
public sealed class OdooDiscoverySnapshot
{
    [JsonPropertyName("snapshot_id")]
    public Guid SnapshotId { get; init; }

    [JsonPropertyName("organization_id")]
    public string OrganizationId { get; init; } = "";

    [JsonPropertyName("connector_id")]
    public string ConnectorId { get; init; } = "";

    [JsonPropertyName("odoo_version")]
    public string? OdooVersion { get; init; }

    [JsonPropertyName("api_mode")]
    public string? ApiMode { get; init; }

    [JsonPropertyName("timezone")]
    public string? Timezone { get; init; }

    [JsonPropertyName("date_format")]
    public string? DateFormat { get; init; }

    [JsonPropertyName("modules")]
    public IReadOnlyList<string> Modules { get; init; } = [];

    [JsonPropertyName("sync_plan")]
    public OdooSyncPlanResponse SyncPlan { get; init; } = new();

    [JsonPropertyName("status")]
    public string Status { get; init; } = "pending"; // "success" | "partial" | "failed"

    [JsonPropertyName("error")]
    public string? Error { get; init; }

    [JsonPropertyName("discovered_at")]
    public DateTimeOffset DiscoveredAt { get; init; }
}
