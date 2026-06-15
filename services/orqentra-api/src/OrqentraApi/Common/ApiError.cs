using System.Text.Json.Serialization;

namespace OrqentraApi.Common;

public sealed record ApiError(
    [property: JsonPropertyName("code")]    string Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("field")]   string? Field = null
);
