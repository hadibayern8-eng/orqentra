using Microsoft.AspNetCore.Authorization;

namespace OrqentraApi.Auth;

/// <summary>
/// Authorization for platform-operator surfaces (currently /v1/platform/*).
///
/// The decision is made ENTIRELY from the validated JWT claim issued by orqentra-iam.
/// orqentra-api never mints tokens and never re-queries users.platform_role per request:
/// the token is RS256-signed by IAM, so re-reading the database would add a hot-path
/// query without adding trust.
///
/// platform_role is NOT an organization role. It carries no organization_id and must
/// never be used for tenant scoping - tenant isolation stays with `org` + RLS.
/// </summary>
public static class PlatformAuthorization
{
    public const string PolicyName = "PlatformAdmin";
    public const string ClaimType = "platform_role";
    public const string SuperAdmin = "super_admin";
}

public sealed class PlatformAdminRequirement : IAuthorizationRequirement;

public sealed class PlatformAdminHandler : AuthorizationHandler<PlatformAdminRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        PlatformAdminRequirement requirement)
    {
        // Exact ordinal match on the single accepted value. An absent, empty or
        // differently-cased claim never satisfies the policy.
        var hasClaim = context.User.Claims.Any(c =>
            string.Equals(c.Type, PlatformAuthorization.ClaimType, StringComparison.Ordinal) &&
            string.Equals(c.Value, PlatformAuthorization.SuperAdmin, StringComparison.Ordinal));

        if (hasClaim) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
