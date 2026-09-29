using OrqentraApi.Common;

namespace OrqentraApi.Middleware;

/// <summary>
/// THE REQUEST-ID AUTHORITY for an HTTP request to this service. The value stored here is what the
/// <c>X-Request-ID</c> response header and <c>meta.request_id</c> return, what connector provenance carries,
/// and what every event a connector operation dispatches carries to orqentra-ingest.
///
/// A caller's <c>X-Request-ID</c> is honoured ONLY when exactly one value arrived and that value is already
/// canonical (<see cref="RequestIdFormat"/>); it is then kept verbatim. Anything else — no header, several
/// values, empty, whitespace, too long, non-ASCII, a comma — is REPLACED by a newly minted id, never rejected:
/// a request id is tracing metadata and must never decide whether a request succeeds. Several values are never
/// resolved by picking one, because "first wins" would let whichever proxy appended last choose the trace.
/// </summary>
public sealed class RequestIdMiddleware(RequestDelegate next)
{
    private const string HeaderName = "X-Request-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        var inbound = context.Request.Headers[HeaderName];

        var requestId = inbound.Count == 1 && RequestIdFormat.IsValid(inbound[0])
            ? inbound[0]!
            : RequestIdFormat.Mint();

        context.Items[RequestIdMiddlewareKeys.RequestId] = requestId;
        context.Response.Headers[HeaderName] = requestId;

        await next(context);
    }
}
