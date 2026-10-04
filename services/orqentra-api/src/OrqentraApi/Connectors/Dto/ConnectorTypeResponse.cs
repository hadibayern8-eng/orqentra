using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Dto;

/// <summary>
/// AC-0 — ONE entry of <c>GET /v1/connector-types</c>: product metadata about a registered adapter TYPE, enough to build a
/// valid <c>POST /v1/connectors</c> without the browser holding its own copy of adapter truth.
///
/// IT DESCRIBES A TYPE, NEVER AN INSTANCE. There is no connector id, organization id, credential reference, Vault path,
/// configuration, secret, health, discovery, sync, fence or scheduler field, and nothing here varies by tenant. Event
/// types reuse the registration wire model (<see cref="EventTypeDefinition"/>) so the catalog and POST share one shape.
/// </summary>
public sealed class ConnectorTypeResponse
{
    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = "";

    [JsonPropertyName("display_name")]
    public string DisplayName { get; init; } = "";

    [JsonPropertyName("connector_type")]
    public string ConnectorType { get; init; } = "";

    /// <summary>What the TYPE implements (descriptor capabilities). Per-connector executability stays on the capabilities endpoint.</summary>
    [JsonPropertyName("capabilities")]
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    [JsonPropertyName("auth_methods")]
    public IReadOnlyList<string> AuthMethods { get; init; } = [];

    [JsonPropertyName("transport_modes")]
    public IReadOnlyList<string> TransportModes { get; init; } = [];

    [JsonPropertyName("default_polling_interval_sec")]
    public int? DefaultPollingIntervalSec { get; init; }

    [JsonPropertyName("declarable_event_types")]
    public IReadOnlyList<EventTypeDefinition> DeclarableEventTypes { get; init; } = [];

    [JsonPropertyName("required_event_types")]
    public IReadOnlyList<string> RequiredEventTypes { get; init; } = [];

    [JsonPropertyName("initial_event_type_definitions")]
    public IReadOnlyList<EventTypeDefinition> InitialEventTypeDefinitions { get; init; } = [];

    [JsonPropertyName("registration_defaults")]
    public ConnectorRegistrationDefaultsResponse RegistrationDefaults { get; init; } = new();

    /// <summary>
    /// Builds the entry from the descriptor and its registration profile — the same objects registration validates against.
    /// Every list is ordinal-sorted so the response is byte-stable.
    /// </summary>
    internal static ConnectorTypeResponse From(ConnectorAdapterDescriptor descriptor, ConnectorRegistrationProfile profile)
    {
        var declarable = (descriptor.DeclarableEventTypes ?? [])
            .OrderBy(t => t.EventType, StringComparer.Ordinal)
            .ToList();

        return new ConnectorTypeResponse
        {
            SourceSystem = descriptor.SourceSystem,
            DisplayName = profile.DisplayName,
            ConnectorType = descriptor.ConnectorType,
            Capabilities = ConnectorCapabilitiesResponse.DescribeCapabilities(descriptor.Capabilities),
            AuthMethods = profile.AuthMethods.Order(StringComparer.Ordinal).ToList(),
            TransportModes = profile.TransportModes.Order(StringComparer.Ordinal).ToList(),
            DefaultPollingIntervalSec = profile.DefaultPollingIntervalSec,
            DeclarableEventTypes = declarable.Select(ToDefinition).ToList(),
            RequiredEventTypes = (descriptor.RequiredEventTypes ?? new HashSet<string>()).Order(StringComparer.Ordinal).ToList(),
            InitialEventTypeDefinitions = declarable
                .Where(t => profile.InitialEventTypes.Contains(t.EventType))
                .Select(ToDefinition)
                .ToList(),
            RegistrationDefaults = new ConnectorRegistrationDefaultsResponse
            {
                RetryPolicy = ConnectorRegistrationDefaults.RetryPolicy(),
                RateLimitPolicy = ConnectorRegistrationDefaults.RateLimitPolicy(),
                UesMapping = ConnectorRegistrationDefaults.UesMapping(),
                Version = profile.Version,
                // Fixed from the adapter's capabilities — the exact values registration validation accepts. Never a choice.
                BackfillSupported = descriptor.Supports(ConnectorCapabilities.Backfill),
                IncrementalSyncSupported = descriptor.Supports(ConnectorCapabilities.IncrementalSync),
            },
        };
    }

    private static EventTypeDefinition ToDefinition(DeclarableEventType t) => new()
    {
        EventType = t.EventType,
        DefaultCategory = t.DefaultCategory,
        DefaultSubcategory = t.DefaultSubcategory,
        DefaultSeverity = t.DefaultSeverity,
        DefaultAiTags = t.DefaultAiTags,
    };
}

/// <summary>AC-0 — the server-owned values for registration fields a person should not invent. Never a credential.</summary>
public sealed class ConnectorRegistrationDefaultsResponse
{
    [JsonPropertyName("retry_policy")]
    public RetryPolicy RetryPolicy { get; init; } = new();

    [JsonPropertyName("rate_limit_policy")]
    public RateLimitPolicy RateLimitPolicy { get; init; } = new();

    [JsonPropertyName("ues_mapping")]
    public Dictionary<string, Dictionary<string, string>> UesMapping { get; init; } = [];

    [JsonPropertyName("version")]
    public string Version { get; init; } = "";

    [JsonPropertyName("backfill_supported")]
    public bool BackfillSupported { get; init; }

    [JsonPropertyName("incremental_sync_supported")]
    public bool IncrementalSyncSupported { get; init; }
}
