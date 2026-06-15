using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Models;

public sealed record ConnectorTestResult(
    [property: JsonPropertyName("success")]    bool Success,
    [property: JsonPropertyName("message")]    string Message,
    [property: JsonPropertyName("checked_at")] DateTimeOffset CheckedAt
);
