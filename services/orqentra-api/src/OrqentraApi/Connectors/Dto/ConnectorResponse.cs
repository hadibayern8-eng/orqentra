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

    // credentials_configured was REMOVED in D5-B.
    //
    // It was defined as !IsNullOrEmpty(credential_ref) — "a reference string exists". Since
    // registration now DERIVES that reference from the connector's identity, every connector has
    // one from birth, so the field would have been permanently true and would have said nothing.
    //
    // It is removed rather than redefined because the honest definition — "a required secret is
    // actually present" — cannot be answered from the connectors table. Answering it on the LIST
    // route would mean one Vault read per connector, and an N+1 credential lookup behind a listing
    // is a worse outcome than not showing a badge.
    //
    // The authoritative credential state is GET /v1/connectors/{id}/configuration:
    // secrets_status plus secrets[].configured, which asks Vault once, for one connector, when a
    // caller is actually looking at it.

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
        TransportMode          = r.TransportMode,
        PollingIntervalSec     = r.PollingIntervalSec,
        EventTypeDefinitions   = r.EventTypeDefinitions,
        // Server-owned reserved entries are filtered out: they are connector CONFIGURATION that
        // temporarily lives inside ues_mapping, not UES event mappings, and returning them here
        // presented them as something they are not. Audited before removing — no frontend, pipeline
        // service, or generic caller reads them; every consumer is inside the Odoo domain and reads
        // the connector record directly, and the dedicated Odoo config endpoint still serves the
        // non-secret values to the UI.
        UesMapping             = WithoutReservedEntries(r.UesMapping),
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

    /// <summary>
    /// Returns the UES mappings a client should see — every entry except the server-owned reserved
    /// ones. Allocates a copy so the caller can never mutate the record's own dictionary through
    /// the response object.
    /// </summary>
    private static Dictionary<string, Dictionary<string, string>> WithoutReservedEntries(
        Dictionary<string, Dictionary<string, string>> uesMapping)
        => uesMapping
            .Where(entry => !ReservedConnectorMetadataKeys.IsReserved(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
}
