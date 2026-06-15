using System.Text.Json.Serialization;

namespace OrqentraApi.Common;

public sealed record ApiResponse<T>(
    [property: JsonPropertyName("data")]       T? Data,
    [property: JsonPropertyName("meta")]       ApiMeta Meta,
    [property: JsonPropertyName("pagination")] ApiPagination? Pagination,
    [property: JsonPropertyName("errors")]     IReadOnlyList<ApiError> Errors
);
