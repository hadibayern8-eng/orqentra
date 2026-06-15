namespace OrqentraApi.Common;

public static class ResponseHelper
{
    public static ApiResponse<T> Ok<T>(T data, HttpContext ctx)
        => Envelope(data, ctx, null);

    public static ApiResponse<T> Created<T>(T data, HttpContext ctx)
        => Envelope(data, ctx, null);

    public static ApiResponse<T> Paginated<T>(T data, HttpContext ctx, ApiPagination pagination)
        => Envelope(data, ctx, pagination);

    public static ApiResponse<object> Error(HttpContext ctx, params ApiError[] errors)
        => Envelope<object>(null, ctx, null, errors);

    private static ApiResponse<T> Envelope<T>(
        T? data,
        HttpContext ctx,
        ApiPagination? pagination,
        IReadOnlyList<ApiError>? errors = null)
    {
        var requestId = ctx.Items[RequestIdMiddlewareKeys.RequestId] as string
                        ?? Guid.NewGuid().ToString();
        var orgId = ctx.Items[OrganizationContextKeys.OrganizationId] as string;

        var meta = new ApiMeta(
            RequestId: requestId,
            Timestamp: DateTimeOffset.UtcNow,
            ApiVersion: "1",
            OrganizationId: orgId);

        return new ApiResponse<T>(
            Data: data,
            Meta: meta,
            Pagination: pagination,
            Errors: errors ?? []);
    }
}

public static class RequestIdMiddlewareKeys
{
    public const string RequestId = "RequestId";
}

public static class OrganizationContextKeys
{
    public const string OrganizationId = "OrganizationId";
}
