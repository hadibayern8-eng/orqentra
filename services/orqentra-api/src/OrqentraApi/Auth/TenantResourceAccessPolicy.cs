using Microsoft.AspNetCore.Authorization;

namespace OrqentraApi.Auth;

/// <summary>
/// Authorization for tenant-scoped resource endpoints.
///
/// <para>
/// An authenticated caller is always allowed - resource authorization and tenant scoping
/// then happen downstream from the validated <c>org</c> claim and PostgreSQL RLS.
/// </para>
///
/// <para>
/// An ANONYMOUS caller is allowed only in the explicit transitional local-development mode:
/// the host environment is Development or Test AND <c>Auth:BypassSignatureValidation</c> is
/// true. In every other configuration an anonymous request is denied before any tenant
/// database work happens.
/// </para>
///
/// <para>
/// TRANSITIONAL. This exists solely because the web dashboard has no IAM login yet and
/// currently calls the API with no Authorization header, passing <c>?organization_id=</c>
/// instead. It will be deleted once frontend IAM integration lands - at which point this
/// policy collapses to a plain authenticated-user requirement and the query-parameter
/// fallback in <see cref="TenantOrganizationResolver"/> goes with it.
/// </para>
/// </summary>
public static class TenantResourceAuthorization
{
    public const string PolicyName = "TenantResourceAccess";
}

public sealed class TenantResourceAccessRequirement : IAuthorizationRequirement;

/// <summary>
/// Whether the transitional anonymous-tenant-access mode is active.
///
/// Resolved ONCE at startup and registered as a singleton, deliberately not read from
/// <see cref="IConfiguration"/> per request. A reloading configuration provider must not be
/// able to switch this on in a running process, and Production must not be able to reach it
/// by editing an unrelated setting. The environment half of the condition is fixed for the
/// lifetime of the host, so caching the whole decision is what makes it structural rather
/// than advisory.
/// </summary>
public sealed class LegacyAnonymousTenantAccess(bool isEnabled)
{
    public bool IsEnabled { get; } = isEnabled;

    /// <summary>
    /// Both halves are required. Production can never satisfy the environment half, so no
    /// configuration value alone can enable anonymous tenant access there. Program.cs
    /// additionally refuses to start if the bypass flag is set while in Production, so the
    /// two guards fail closed independently.
    /// </summary>
    public static LegacyAnonymousTenantAccess Resolve(IWebHostEnvironment environment, IConfiguration configuration)
    {
        var isDevelopmentOrTest = environment.IsDevelopment() || environment.IsEnvironment("Test");
        var bypassEnabled = configuration.GetValue<bool>("Auth:BypassSignatureValidation");
        return new LegacyAnonymousTenantAccess(isDevelopmentOrTest && bypassEnabled);
    }
}

public sealed class TenantResourceAccessHandler(LegacyAnonymousTenantAccess legacyAccess)
    : AuthorizationHandler<TenantResourceAccessRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        TenantResourceAccessRequirement requirement)
    {
        // Authenticated: allowed. Tenant scoping is enforced downstream from the org claim,
        // never from client-supplied input - see TenantOrganizationResolver.
        if (context.User.Identity?.IsAuthenticated == true)
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // Anonymous: allowed only in the transitional development/test mode.
        if (legacyAccess.IsEnabled)
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        // Fail closed. Not calling Fail() explicitly: leaving the requirement unsatisfied
        // produces a 401 for an unauthenticated caller, which is the documented contract.
        return Task.CompletedTask;
    }
}
