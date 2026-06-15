using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Dto;

public sealed class RegisterConnectorRequest
{
    [Required]
    [AllowedValues("erp", "collaboration", "it_infrastructure", "industrial")]
    [JsonPropertyName("connector_type")]
    public string ConnectorType { get; init; } = "";

    [Required]
    [MinLength(1)]
    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = "";

    [Required]
    [AllowedValues("oauth2", "api_key", "basic", "mtls", "saml")]
    [JsonPropertyName("auth_method")]
    public string AuthMethod { get; init; } = "";

    [Required]
    [VaultRef]
    [JsonPropertyName("credential_ref")]
    public string CredentialRef { get; init; } = "";

    [Required]
    [AllowedValues("polling", "webhook", "grpc_stream")]
    [JsonPropertyName("transport_mode")]
    public string TransportMode { get; init; } = "";

    // Required when transport_mode = "polling"; validated in service.
    [JsonPropertyName("polling_interval_sec")]
    public int? PollingIntervalSec { get; init; }

    [Required]
    [JsonPropertyName("event_type_definitions")]
    public List<EventTypeDefinition> EventTypeDefinitions { get; init; } = [];

    [Required]
    [JsonPropertyName("ues_mapping")]
    public Dictionary<string, Dictionary<string, string>> UesMapping { get; init; } = [];

    [Required]
    [JsonPropertyName("retry_policy")]
    public RetryPolicy RetryPolicy { get; init; } = new();

    [Required]
    [JsonPropertyName("rate_limit_policy")]
    public RateLimitPolicy RateLimitPolicy { get; init; } = new();

    [Required]
    [MinLength(1)]
    [JsonPropertyName("version")]
    public string Version { get; init; } = "";

    [JsonPropertyName("backfill_supported")]
    public bool? BackfillSupported { get; init; }

    [JsonPropertyName("incremental_sync_supported")]
    public bool? IncrementalSyncSupported { get; init; }

    [JsonPropertyName("data_retention_policy")]
    public string? DataRetentionPolicy { get; init; }

    [JsonPropertyName("sync_log_retention_days")]
    public int? SyncLogRetentionDays { get; init; }
}
