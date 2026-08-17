using OrqentraApi.Common;

namespace OrqentraApi.Auth;

/// <summary>
/// The single place that decides which organization a request operates on.
///
/// <para>
/// The authenticated token's <c>org</c> claim is the ONLY source. There is no query-parameter
/// fallback: a client cannot name the tenant it wants to read or write, under any environment or
/// configuration. The former <c>?organization_id=</c> fallback existed so an unauthenticated
/// dashboard could work in Development, and it was exactly what allowed an anonymous caller to
/// select any tenant. The dashboard now authenticates, so the fallback is gone rather than
/// disabled.
/// </para>
///
/// <para>
/// An authenticated caller whose token carries no usable <c>org</c> claim resolves to null and
/// the caller must fail closed. Falling back to anything else would let any valid token reach an
/// arbitrary tenant, which is worse than rejecting a malformed token.
/// </para>
/// </summary>
public sealed class TenantOrganizationResolver
{
    /// <summary>
    /// Resolves the organization for this request from the validated token, or null when it
    /// cannot be established.
    ///
    /// Also publishes the result to <c>HttpContext.Items</c> so response envelopes and the
    /// repositories' RLS context read the same authoritative value.
    /// </summary>
    public string? Resolve(HttpContext context)
    {
        // Authorization runs before this, so an unauthenticated request never reaches here — but
        // the check is explicit rather than assumed, because a future [AllowAnonymous] on a
        // tenant action would otherwise silently resolve a null identity.
        if (context.User.Identity?.IsAuthenticated != true) return null;

        var orgClaim = context.User.FindFirst("org")?.Value;
        if (string.IsNullOrWhiteSpace(orgClaim)) return null;

        context.Items[OrganizationContextKeys.OrganizationId] = orgClaim;
        return orgClaim;
    }
}

/// <summary>
/// Convenience access from controllers. The resolver is a singleton, so pulling it from request
/// services keeps the tenant controllers free of an extra constructor parameter each while still
/// routing every call through one implementation.
/// </summary>
public static class TenantOrganizationResolverExtensions
{
    public static string? ResolveOrganizationId(this HttpContext context)
        => context.RequestServices
            .GetRequiredService<TenantOrganizationResolver>()
            .Resolve(context);

    /// <summary>
    /// The organization for this request, or a 401 if it cannot be established.
    ///
    /// <para>
    /// Every tenant-scoped action uses this. Reaching it without a resolvable organization means
    /// the caller presented a token that passed signature and issuer validation but carries no
    /// usable <c>org</c> claim — malformed credentials rather than a malformed request, hence 401
    /// via <c>GlobalExceptionFilter</c> rather than 400. Throwing keeps every call site a single
    /// expression and makes it impossible to forget the check and query with a null tenant.
    /// </para>
    /// </summary>
    public static string RequireOrganizationId(this HttpContext context)
        => context.ResolveOrganizationId()
           ?? throw new UnauthorizedAccessException(
               "The access token does not carry a valid organization claim");
}
