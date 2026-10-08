namespace OrqentraApi.Auth;

/// <summary>
/// The two entity-registry surface policies (Build Order Step 13, S13-6; docs/05_API_SPEC.md → "Step 13").
///
/// Two policy NAMES over the unchanged V028 role vocabulary, following <see cref="ConnectorAuthorization"/>
/// exactly: an explicit role set per policy, no rank arithmetic, and the one shared
/// <see cref="OrganizationRoleRequirement"/> / <see cref="OrganizationRoleHandler"/>. No IAM, token or claim change.
///
///   READ    the entity list, entity detail (with aliases) and the merge-proposal queue
///   MANAGE  approve or reject a pending merge proposal (the merge transaction)
///
/// PLATFORM ROLE IS NOT TENANT AUTHORITY. <c>platform_role=super_admin</c> satisfies neither policy.
///
/// AUTHORIZATION RUNS BEFORE THE TENANT LOOKUP: a caller without the role receives 403 for every id, real or
/// invented, so the 403 is a property of the caller and never of the target.
/// </summary>
public static class EntityAuthorization
{
    public const string ReadPolicyName = "EntityRead";
    public const string ManagePolicyName = "EntityManage";

    /// <summary>
    /// docs/07_UI_UX_SPEC.md navigation: Entities → "Analyst, Admin". Widening it to executive / manager is a product
    /// decision, not assumed here.
    /// </summary>
    public static readonly IReadOnlySet<string> ReadRoles =
        new HashSet<string>(StringComparer.Ordinal) { OrganizationRoles.Admin, OrganizationRoles.Analyst };

    /// <summary>
    /// A merge decision is an organization-admin act. Kept as its own policy rather than reusing OrganizationAdmin,
    /// whose own documentation scopes it to exactly two surfaces.
    /// </summary>
    public static readonly IReadOnlySet<string> ManageRoles =
        new HashSet<string>(StringComparer.Ordinal) { OrganizationRoles.Admin };

    /// <summary>Every policy name the entity surface may use. The structural guard reads this.</summary>
    public static readonly IReadOnlySet<string> ApprovedPolicyNames =
        new HashSet<string>(StringComparer.Ordinal) { ReadPolicyName, ManagePolicyName };
}
