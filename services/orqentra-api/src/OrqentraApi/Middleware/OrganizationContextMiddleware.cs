using OrqentraApi.Common;

namespace OrqentraApi.Middleware;

/// <summary>
/// Extracts the organization_id from the authenticated JWT's 'org' claim
/// and stores it in HttpContext.Items for downstream use.
/// Runs after UseAuthentication so the ClaimsPrincipal is populated.
/// </summary>
public sealed class OrganizationContextMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var orgClaim = context.User?.FindFirst("org")?.Value;
        if (!string.IsNullOrWhiteSpace(orgClaim))
            context.Items[OrganizationContextKeys.OrganizationId] = orgClaim;

        await next(context);
    }
}
