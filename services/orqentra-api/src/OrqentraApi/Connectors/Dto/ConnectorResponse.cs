using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Dto;

public sealed class ConnectorResponse
{
    [JsonPropertyName("connector_id")]
    public Guid ConnectorId { get; init; }

    [JsonPropertyName("organization_id")]
    public string OrganizationId { get; init; } = "";

    [JsonPropertyName("connector_type")]
    public string ConnectorType { get; init; } = "";

    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = "";

    [JsonPropertyName("auth_method")]
    public string AuthMethod { get; init; } = "";

    [JsonPropertyName("credentials_configured")]
    public bool CredentialsConfigured { get; init; }

    [JsonPropertyName("transport_mode")]
    public string TransportMode { get; init; } = "";

    [JsonPropertyName("polling_interval_sec")]
    public int? PollingIntervalSec { get; init; }

    [JsonPropertyName("event_type_definitions")]
    public IReadOnlyList<EventTypeDefinition> EventTypeDefinitions { get; init; } = [];

    [JsonPropertyName("ues_mapping")]
    public Dictionary<string, Dictionary<string, string>> UesMapping { get; init; } = [];

    [JsonPropertyName("retry_policy")]
    public RetryPolicy RetryPolicy { get; init; } = new();

    [JsonPropertyName("rate_limit_policy")]
    public RateLimitPolicy RateLimitPolicy { get; init; } = new();

    [JsonPropertyName("version")]
    public string Version { get; init; } = "";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    [JsonPropertyName("backfill_supported")]
    public bool? BackfillSupported { get; init; }

    [JsonPropertyName("incremental_sync_supported")]
    public bool? IncrementalSyncSupported { get; init; }

    [JsonPropertyName("data_retention_policy")]
    public string? DataRetentionPolicy { get; init; }

    [JsonPropertyName("sync_log_retention_days")]
    public int? SyncLogRetentionDays { get; init; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; init; }

    [JsonPropertyName("updated_at")]
    public DateTimeOffset UpdatedAt { get; init; }

    [JsonPropertyName("health")]
    public ConnectorHealth Health { get; init; } = new();

    public static ConnectorResponse From(ConnectorRecord r) => new()
    {
        ConnectorId            = r.ConnectorId,
        OrganizationId         = r.OrganizationId,
        ConnectorType          = r.ConnectorType,
        SourceSystem           = r.SourceSystem,
        AuthMethod             = r.AuthMethod,
        CredentialsConfigured  = !string.IsNullOrEmpty(r.CredentialRef),
        TransportMode          = r.TransportMode,
        PollingIntervalSec     = r.PollingIntervalSec,
        EventTypeDefinitions   = r.EventTypeDefinitions,
        UesMapping             = r.UesMapping,
        RetryPolicy            = r.RetryPolicy,
        RateLimitPolicy        = r.RateLimitPolicy,
        Version                = r.Version,
        Enabled                = r.Enabled,
        BackfillSupported      = r.BackfillSupported,
        IncrementalSyncSupported = r.IncrementalSyncSupported,
        DataRetentionPolicy    = r.DataRetentionPolicy,
        SyncLogRetentionDays   = r.SyncLogRetentionDays,
        CreatedAt              = r.CreatedAt,
        UpdatedAt              = r.UpdatedAt,
        Health                 = r.Health,
    };
}
