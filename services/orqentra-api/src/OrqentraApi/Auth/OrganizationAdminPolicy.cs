using Microsoft.AspNetCore.Authorization;

namespace OrqentraApi.Auth;

/// <summary>
/// Authorization for ORGANIZATION-LEVEL privileged actions inside a tenant.
///
/// THIS IS THE FIRST TENANT RBAC POLICY IN orqentra-api, and its scope is deliberately narrow. It
/// gates exactly two surfaces:
///   • the operator secret-recovery endpoints, and
///   • <c>PATCH /v1/organizations/me</c>, because once login resolves a tenant by COMPANY NAME the
///     rename becomes a cross-tenant weapon: renaming your own organization to another company's
///     name makes that name ambiguous, and an ambiguous name is refused at login, so an unrelated
///     tenant's least-privileged user could lock every one of that company's users out.
///
/// Every other tenant endpoint still carries plain <c>[Authorize]</c>, which means any
/// authenticated member of the organization — including <c>employee</c> — may register, update and
/// test connectors today. That is a real pre-existing gap, tracked as Phase D3D (connector-surface
/// RBAC hardening), and it is NOT something this policy quietly fixes by being applied more widely
/// than the two surfaces named above.
///
/// THE DECISION IS MADE ENTIRELY FROM THE VALIDATED JWT, exactly as
/// <see cref="PlatformAuthorization"/> does. The <c>role</c> claim is minted by orqentra-iam from
/// the AUTHORITATIVE <c>organization_memberships</c> row — never from the transitional
/// <c>users.role</c> column — so re-querying the database per request would add a hot-path query
/// without adding trust.
///
/// PLATFORM ROLE IS NOT A TENANT BYPASS. <c>platform_role=super_admin</c> alone does NOT satisfy
/// this policy and must never be added as an alternative: that claim carries no organization, so
/// accepting it would let a platform operator who is merely an <c>employee</c> of organization X
/// exercise admin-level credential control inside X. A super_admin reaches this surface only when
/// the same identity also holds <c>role=admin</c> for the tenant its <c>org</c> claim names —
/// through the membership, not through the platform role, and with no special case in code.
///
/// KNOWN AND ACCEPTED: access tokens live 15 minutes and there is no real-time revocation, so a
/// demoted or deactivated member remains effective until their token expires. That is existing
/// IAM/session behaviour, documented in orqentra-iam's JwtPayload, and this policy does not claim
/// to solve it.
/// </summary>
public static class OrganizationAuthorization
{
    /// <summary>Policy name for organization-admin-only actions.</summary>
    public const string AdminPolicyName = "OrganizationAdmin";

    /// <summary>The organization role claim issued by orqentra-iam. NOT <c>platform_role</c>.</summary>
    public const string RoleClaimType = "role";

    /// <summary>
    /// The single accepted value, matching the <c>organization_memberships.role</c> CHECK
    /// constraint introduced by V028 ('admin', 'executive', 'manager', 'analyst', 'employee').
    /// No Orqentra-invented role name appears here.
    /// </summary>
    public const string Admin = "admin";
}

public sealed class OrganizationAdminRequirement : IAuthorizationRequirement;

public sealed class OrganizationAdminHandler : AuthorizationHandler<OrganizationAdminRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        OrganizationAdminRequirement requirement)
    {
        // Exact ordinal match on the single accepted value. An absent, empty, whitespace or
        // differently-cased claim ("Admin", "ADMIN") never satisfies the policy — a case-insensitive
        // comparison here would silently widen the accepted vocabulary beyond what V028 permits.
        var hasClaim = context.User.Claims.Any(c =>
            string.Equals(c.Type, OrganizationAuthorization.RoleClaimType, StringComparison.Ordinal) &&
            string.Equals(c.Value, OrganizationAuthorization.Admin, StringComparison.Ordinal));

        if (hasClaim) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
