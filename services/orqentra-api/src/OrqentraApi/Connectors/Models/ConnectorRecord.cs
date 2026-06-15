namespace OrqentraApi.Connectors.Models;

// Internal storage model — never serialized directly to API responses.
public sealed class ConnectorRecord
{
    public Guid ConnectorId { get; init; }
    public string OrganizationId { get; init; } = "";
    public string ConnectorType { get; set; } = "";
    public string SourceSystem { get; set; } = "";
    public string AuthMethod { get; set; } = "";
    public string CredentialRef { get; set; } = "";
    public string TransportMode { get; set; } = "";
    public int? PollingIntervalSec { get; set; }
    public List<EventTypeDefinition> EventTypeDefinitions { get; set; } = [];
    public Dictionary<string, Dictionary<string, string>> UesMapping { get; set; } = [];
    public RetryPolicy RetryPolicy { get; set; } = new();
    public RateLimitPolicy RateLimitPolicy { get; set; } = new();
    public string Version { get; set; } = "";
    public bool Enabled { get; set; }
    public bool? BackfillSupported { get; set; }
    public bool? IncrementalSyncSupported { get; set; }
    public string? DataRetentionPolicy { get; set; }
    public int? SyncLogRetentionDays { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
    public ConnectorHealth Health { get; init; } = new();
}
