using OrqentraApi.Common;

namespace OrqentraApi.Middleware;

public sealed class RequestIdMiddleware(RequestDelegate next)
{
    private const string HeaderName = "X-Request-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = context.Request.Headers[HeaderName].FirstOrDefault();

        if (string.IsNullOrWhiteSpace(requestId))
            requestId = Guid.NewGuid().ToString();

        context.Items[RequestIdMiddlewareKeys.RequestId] = requestId;
        context.Response.Headers[HeaderName] = requestId;

        await next(context);
    }
}
