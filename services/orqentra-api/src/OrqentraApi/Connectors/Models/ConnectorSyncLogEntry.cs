using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Models;

public sealed record ConnectorSyncLogEntry(
    [property: JsonPropertyName("log_id")]         Guid LogId,
    [property: JsonPropertyName("connector_id")]   Guid ConnectorId,
    [property: JsonPropertyName("organization_id")] string OrganizationId,
    [property: JsonPropertyName("timestamp")]      DateTimeOffset Timestamp,
    [property: JsonPropertyName("event_type")]     string? EventType,
    [property: JsonPropertyName("status")]         string Status,
    [property: JsonPropertyName("rejection_code")] string? RejectionCode,
    [property: JsonPropertyName("message")]        string Message
);
