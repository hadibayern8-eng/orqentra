using System.Text.Json.Serialization;

namespace OrqentraApi.Common;

public sealed record ApiMeta(
    [property: JsonPropertyName("request_id")]    string RequestId,
    [property: JsonPropertyName("timestamp")]     DateTimeOffset Timestamp,
    [property: JsonPropertyName("api_version")]   string ApiVersion,
    [property: JsonPropertyName("organization_id")] string? OrganizationId
);
