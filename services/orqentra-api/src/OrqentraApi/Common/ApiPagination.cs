using System.Text.Json.Serialization;

namespace OrqentraApi.Common;

public sealed record ApiPagination(
    [property: JsonPropertyName("total")]    int? Total,
    [property: JsonPropertyName("limit")]    int? Limit,
    [property: JsonPropertyName("cursor")]   string? Cursor,
    [property: JsonPropertyName("has_more")] bool? HasMore
);
