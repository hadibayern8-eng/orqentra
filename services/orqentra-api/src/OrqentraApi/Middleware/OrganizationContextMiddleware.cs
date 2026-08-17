using OrqentraApi.Auth;

namespace OrqentraApi.Middleware;

/// <summary>
/// Publishes the request's organization into <c>HttpContext.Items</c> so cross-cutting consumers
/// — the log enricher, response envelopes, and the global exception filter — see it even on
/// requests that never reach a controller action.
///
/// <para>
/// The decision itself lives in <see cref="TenantOrganizationResolver"/>; this middleware only
/// runs it at the right moment. Re-deriving the organization from claims here would create a
/// second answer to "which tenant is this request", which is precisely the kind of divergence
/// that let a client-supplied value be honoured before Batch C2.
/// </para>
///
/// <para>
/// Must run after <c>UseAuthentication</c>, since the resolver reads the validated principal.
/// </para>
/// </summary>
public sealed class OrganizationContextMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, TenantOrganizationResolver resolver)
    {
        // Resolve() writes the result to HttpContext.Items itself; the return value is unused
        // here because an unresolvable organization is not this middleware's decision to act on.
        // Authorization rejects anonymous callers, and controllers fail closed on a token that
        // carries no usable org claim.
        resolver.Resolve(context);

        await next(context);
    }
}
