using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Dto;

// All fields optional — only non-null values are applied to the connector record.
// [AllowedValues] intentionally omitted on nullable fields: .NET 8 AllowedValuesAttribute
// fails validation when the value is null (null not in allowed set), breaking partial updates.
// Allowed-value enforcement for non-null fields is handled in ConnectorService.
public sealed class UpdateConnectorRequest
{
    [JsonPropertyName("auth_method")]
    public string? AuthMethod { get; init; }

    [VaultRef(AllowNull = true)]
    [JsonPropertyName("credential_ref")]
    public string? CredentialRef { get; init; }

    [JsonPropertyName("transport_mode")]
    public string? TransportMode { get; init; }

    [JsonPropertyName("polling_interval_sec")]
    public int? PollingIntervalSec { get; init; }

    [JsonPropertyName("event_type_definitions")]
    public List<EventTypeDefinition>? EventTypeDefinitions { get; init; }

    [JsonPropertyName("ues_mapping")]
    public Dictionary<string, Dictionary<string, string>>? UesMapping { get; init; }

    [JsonPropertyName("retry_policy")]
    public RetryPolicy? RetryPolicy { get; init; }

    [JsonPropertyName("rate_limit_policy")]
    public RateLimitPolicy? RateLimitPolicy { get; init; }

    [JsonPropertyName("version")]
    public string? Version { get; init; }

    [JsonPropertyName("backfill_supported")]
    public bool? BackfillSupported { get; init; }

    [JsonPropertyName("incremental_sync_supported")]
    public bool? IncrementalSyncSupported { get; init; }

    [JsonPropertyName("data_retention_policy")]
    public string? DataRetentionPolicy { get; init; }

    [JsonPropertyName("sync_log_retention_days")]
    public int? SyncLogRetentionDays { get; init; }
}
