using Microsoft.AspNetCore.Authorization;

namespace OrqentraApi.Auth;

/// <summary>
/// The three connector-surface tenant policies, and the ONE requirement they all share.
///
/// WHY THESE EXIST
///
/// Until D3D every connector route carried bare <c>[Authorize]</c>, which means any authenticated
/// member of the organization — INCLUDING <c>employee</c> — could register a connector, rewrite its
/// fields, disable ingestion, write a Vault credential through the legacy Odoo configure route, and
/// trigger a mass republish. Recovery (D3C-C) was the only exception. D3D closes that, and it must
/// close BEFORE D4 exposes generic configuration writes: widening the write surface over an
/// already-open door is the wrong order.
///
/// THREE CAPABILITIES, NOT A RANK
///
///   READ     inspect connector metadata, health, capabilities, history, snapshots
///   OPERATE  cause external activity with a stored credential — test, discovery, sync
///   MANAGE   connector identity, credential material, lifecycle, and mass republish
///
/// EACH POLICY CARRIES AN EXPLICIT ROLE SET. There is deliberately NO hierarchy arithmetic: nothing
/// here computes that admin outranks executive outranks manager. The repository documents such an
/// ordering, but the only role-enforcement precedent in the codebase (orqentra-iam's RbacGuard)
/// matches by exact set membership, and rank arithmetic would silently grant a future role
/// everything below it. A set is auditable at a glance; a comparison is not.
///
/// PLATFORM ROLE IS NOT TENANT AUTHORITY. <c>platform_role=super_admin</c> satisfies none of these,
/// ever. It carries no organization, so honouring it would let a platform operator who is merely an
/// <c>employee</c> of organization X act as an admin inside X. A super_admin reaches these routes
/// only through a membership that already carries the required role — no special case in code.
///
/// AUTHORIZATION RUNS BEFORE THE TENANT LOOKUP, which is what keeps it from leaking existence: a
/// caller without the role receives 403 for EVERY connector id, real or invented, so the 403 is a
/// property of the caller and never of the target. A caller WITH the role receives 404 for a
/// cross-tenant id, byte-identical to a random GUID.
/// </summary>
public static class ConnectorAuthorization
{
    public const string ReadPolicyName = "ConnectorRead";
    public const string OperatePolicyName = "ConnectorOperate";
    public const string ManagePolicyName = "ConnectorManage";

    /// <summary>
    /// Inspecting connector state. Deliberately UNCHANGED from the pre-D3D surface: no evidence in
    /// the repository supports removing read access from any role, and a security phase is the wrong
    /// place to make a product decision about who may see integration topology.
    /// </summary>
    public static readonly IReadOnlySet<string> ReadRoles =
        new HashSet<string>(StringComparer.Ordinal)
        {
            OrganizationRoles.Admin,
            OrganizationRoles.Executive,
            OrganizationRoles.Manager,
            OrganizationRoles.Analyst,
            OrganizationRoles.Employee,
        };

    /// <summary>
    /// Causing external activity with the organization's stored credential.
    ///
    /// This is NOT a read. test-connection resolves the configured credential and authenticates to
    /// the live external system: it never returns the secret, but it lets a caller exercise a
    /// configured external identity and confirm that credential still works. Sync additionally
    /// produces Kafka events and moves ingestion state.
    /// </summary>
    public static readonly IReadOnlySet<string> OperateRoles =
        new HashSet<string>(StringComparer.Ordinal)
        {
            OrganizationRoles.Admin,
            OrganizationRoles.Executive,
            OrganizationRoles.Manager,
        };

    /// <summary>
    /// Connector identity, credential material, lifecycle, and mass republish. Admin only, matching
    /// <see cref="OrganizationAuthorization.AdminPolicyName"/>.
    ///
    /// Kept as a SEPARATE named policy rather than reusing OrganizationAdmin even though the role
    /// sets are identical today: OrganizationAdmin is a tenant-wide concept and this is a
    /// connector-surface one. Collapsing them would make any future divergence a breaking rename
    /// across every controller.
    /// </summary>
    public static readonly IReadOnlySet<string> ManageRoles =
        new HashSet<string>(StringComparer.Ordinal) { OrganizationRoles.Admin };

    /// <summary>Every policy name this surface is allowed to use. The structural guard reads this.</summary>
    public static readonly IReadOnlySet<string> ApprovedPolicyNames =
        new HashSet<string>(StringComparer.Ordinal)
        {
            ReadPolicyName,
            OperatePolicyName,
            ManagePolicyName,
            OrganizationAuthorization.AdminPolicyName,
        };
}

/// <summary>
/// The V028 organization role vocabulary, and nothing else.
///
/// These are the only values <c>organization_memberships.role</c> permits. No Orqentra-invented role
/// name (ConnectorAdmin, SecretAdmin, SecurityAdmin) appears here or anywhere else, and adding one
/// would require a role-model change approved separately.
/// </summary>
public static class OrganizationRoles
{
    public const string Admin = "admin";
    public const string Executive = "executive";
    public const string Manager = "manager";
    public const string Analyst = "analyst";
    public const string Employee = "employee";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal)
        { Admin, Executive, Manager, Analyst, Employee };
}

/// <summary>
/// One requirement for every organization-role policy, carrying the set it accepts.
///
/// A requirement per policy — or worse, a handler per endpoint — would multiply the places a role
/// set can be got wrong. Carrying the set as data means the policy definitions in Program.cs are the
/// single readable statement of who may do what, and a structural test can assert those sets
/// directly rather than parsing attributes.
/// </summary>
public sealed class OrganizationRoleRequirement(IReadOnlySet<string> allowedRoles)
    : IAuthorizationRequirement
{
    public IReadOnlySet<string> AllowedRoles { get; } = allowedRoles;
}

public sealed class OrganizationRoleHandler : AuthorizationHandler<OrganizationRoleRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        OrganizationRoleRequirement requirement)
    {
        // EXACT ORDINAL MATCH, and the set itself is ordinal. "Admin", "ADMIN", "admin " and " admin"
        // all fail, as does an absent or empty claim: a case-insensitive or trimming comparison would
        // silently widen the accepted vocabulary past what V028 permits, and a claim the database
        // could never hold must never authorize anything.
        //
        // FAIL CLOSED ON A MISSING ROLE CLAIM. There is deliberately no fallback to `employee`: an
        // authenticated token carrying no usable role is malformed credentials, and treating it as
        // the lowest role would grant access on the strength of an absence.
        var satisfied = context.User.Claims.Any(c =>
            string.Equals(c.Type, OrganizationAuthorization.RoleClaimType, StringComparison.Ordinal) &&
            requirement.AllowedRoles.Contains(c.Value));

        if (satisfied) context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
