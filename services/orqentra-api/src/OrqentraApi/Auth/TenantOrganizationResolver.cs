using OrqentraApi.Common;

namespace OrqentraApi.Auth;

/// <summary>
/// The single place that decides which organization a request operates on.
///
/// <para>Precedence is fixed and not negotiable per call site:</para>
/// <list type="number">
///   <item>
///     <b>Authenticated with an <c>org</c> claim</b> - the claim wins and any
///     client-supplied <c>?organization_id=</c> is IGNORED. An authenticated caller can
///     never switch tenants by adding a query parameter.
///   </item>
///   <item>
///     <b>Anonymous, and the transitional development mode is active</b> - the query
///     parameter is accepted. This is the only path that trusts client input, and it exists
///     only because the dashboard has no login yet.
///   </item>
///   <item><b>Anything else</b> - null. Callers must fail closed.</item>
/// </list>
///
/// <para>
/// Note the asymmetry in case 1: an authenticated caller with no <c>org</c> claim gets null
/// rather than falling through to the query parameter. Falling through would let a caller
/// holding any valid token pick an arbitrary tenant, which is a worse outcome than a
/// malformed-token rejection.
/// </para>
///
/// <para>TRANSITIONAL - case 2 is removed when frontend IAM integration lands.</para>
/// </summary>
public sealed class TenantOrganizationResolver(LegacyAnonymousTenantAccess legacyAccess)
{
    /// <summary>
    /// Resolves the organization for this request, or null when it cannot be established.
    /// Also publishes the result to <c>HttpContext.Items</c> so response envelopes and the
    /// repositories' RLS context read the same authoritative value.
    /// </summary>
    public string? Resolve(HttpContext context, string? queryParamOrganizationId)
    {
        var isAuthenticated = context.User.Identity?.IsAuthenticated == true;
        var orgClaim = context.User.FindFirst("org")?.Value;

        string? resolved;
        if (isAuthenticated)
        {
            // Claim is authoritative; query parameter is deliberately not consulted.
            resolved = string.IsNullOrWhiteSpace(orgClaim) ? null : orgClaim;
        }
        else if (legacyAccess.IsEnabled)
        {
            resolved = string.IsNullOrWhiteSpace(queryParamOrganizationId) ? null : queryParamOrganizationId;
        }
        else
        {
            resolved = null;
        }

        if (resolved is not null)
            context.Items[OrganizationContextKeys.OrganizationId] = resolved;

        return resolved;
    }
}

/// <summary>
/// Convenience access from controllers. The resolver is a singleton, so pulling it from
/// request services keeps the seven tenant controllers free of an extra constructor
/// parameter each while still routing every call through one implementation.
/// </summary>
public static class TenantOrganizationResolverExtensions
{
    public static string? ResolveOrganizationId(this HttpContext context, string? queryParamOrganizationId)
        => context.RequestServices
            .GetRequiredService<TenantOrganizationResolver>()
            .Resolve(context, queryParamOrganizationId);
}
