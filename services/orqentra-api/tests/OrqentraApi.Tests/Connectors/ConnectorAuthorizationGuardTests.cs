using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using OrqentraApi.Auth;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D3D structural guards — the property that no connector endpoint can ever ship unprotected
/// again.
///
/// WHY REFLECTION RATHER THAN GREPPING SOURCE. The thing being asserted is what ASP.NET will
/// actually enforce at runtime: the set of authorization attributes in effect on each action, which
/// is the union of the controller's and the action's. A text scan cannot compute that union, cannot
/// see inheritance, and breaks on reformatting. Reading the attributes off the types survives
/// renames, reordering and whitespace, and it fails the moment a new action is added without a
/// policy — which is exactly the regression this exists to stop.
///
/// THE ROLE SETS ARE ASSERTED AS DATA. Because every policy carries its allowed roles on the
/// requirement rather than spelling them in a controller, the sets can be checked directly. That is
/// what makes "ConnectorManage is admin-only" a test rather than a code-review convention.
///
/// The behavioural suites remain authoritative on ENFORCEMENT; this proves PLACEMENT across the
/// whole surface, which no reasonable number of behavioural tests could cover exhaustively.
/// </summary>
public sealed class ConnectorAuthorizationGuardTests
{
    /// <summary>Every controller whose routes live under the connector surface.</summary>
    private static IReadOnlyList<Type> ConnectorControllers()
    {
        var assembly = typeof(OrqentraApi.Auth.ConnectorAuthorization).Assembly;

        var controllers = assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => RouteTemplateOf(t)?.StartsWith("v1/connectors", StringComparison.Ordinal) == true)
            .OrderBy(t => t.Name)
            .ToList();

        controllers.Should().NotBeEmpty("the guard must actually find the connector controllers");
        return controllers;
    }

    private static string? RouteTemplateOf(Type controller)
        => controller.GetCustomAttributes<RouteAttribute>(inherit: true).FirstOrDefault()?.Template;

    private static IEnumerable<MethodInfo> ActionsOf(Type controller)
        => controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any());

    private static string Describe(Type controller, MethodInfo action)
    {
        var verbs = action.GetCustomAttributes<HttpMethodAttribute>(inherit: true)
            .SelectMany(a => a.HttpMethods).Distinct();
        var template = action.GetCustomAttributes<HttpMethodAttribute>(inherit: true)
            .Select(a => a.Template).FirstOrDefault();
        return $"{controller.Name}.{action.Name} [{string.Join('/', verbs)} " +
               $"{RouteTemplateOf(controller)}/{template}]";
    }

    /// <summary>Every AuthorizeAttribute in effect on an action: the action's plus the controller's.</summary>
    private static IReadOnlyList<AuthorizeAttribute> EffectiveAuthorize(Type controller, MethodInfo action)
        => action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
            .ToList();

    // ── Placement ─────────────────────────────────────────────────────────────

    /// <summary>
    /// THE GUARD THIS PHASE EXISTS FOR. Before D3D every connector route carried bare
    /// <c>[Authorize]</c>, so any authenticated tenant member — including <c>employee</c> — could
    /// register a connector, write a Vault credential and trigger a mass republish. A future route
    /// that ships the same way fails here.
    /// </summary>
    [Fact]
    public void EveryConnectorAction_ResolvesToAnApprovedNamedTenantPolicy()
    {
        var offenders = new List<string>();

        foreach (var controller in ConnectorControllers())
        {
            foreach (var action in ActionsOf(controller))
            {
                var authorize = EffectiveAuthorize(controller, action);

                if (authorize.Count == 0)
                {
                    offenders.Add($"{Describe(controller, action)} — no [Authorize] at all");
                    continue;
                }

                var named = authorize
                    .Select(a => a.Policy)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .ToList();

                if (named.Count == 0)
                {
                    offenders.Add($"{Describe(controller, action)} — relies on bare [Authorize]");
                    continue;
                }

                foreach (var policy in named)
                {
                    if (!ConnectorAuthorization.ApprovedPolicyNames.Contains(policy!))
                        offenders.Add($"{Describe(controller, action)} — unapproved policy '{policy}'");
                }
            }
        }

        offenders.Should().BeEmpty(
            "every connector action must name an approved tenant policy; a bare [Authorize] means " +
            "any authenticated member of the organization can call it");
    }

    [Fact]
    public void NoConnectorAction_IsAnonymous()
    {
        var offenders = new List<string>();

        foreach (var controller in ConnectorControllers())
        {
            if (controller.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any())
                offenders.Add(controller.Name + " (controller-level)");

            foreach (var action in ActionsOf(controller))
            {
                if (action.GetCustomAttributes<AllowAnonymousAttribute>(inherit: true).Any())
                    offenders.Add(Describe(controller, action));
            }
        }

        offenders.Should().BeEmpty("[AllowAnonymous] on the connector surface would bypass tenancy entirely");
    }

    /// <summary>
    /// Every connector controller must itself carry a named policy, so an action added WITHOUT its
    /// own attribute inherits a real policy rather than nothing.
    /// </summary>
    [Fact]
    public void EveryConnectorController_CarriesANamedDefaultPolicy()
    {
        foreach (var controller in ConnectorControllers())
        {
            var attributes = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToList();

            attributes.Should().NotBeEmpty($"{controller.Name} must be authorized at the class level");
            attributes.Should().OnlyContain(a => !string.IsNullOrWhiteSpace(a.Policy),
                $"{controller.Name}'s class-level [Authorize] must name a policy, so a new action " +
                "without its own attribute inherits a real one");
            attributes.Select(a => a.Policy!).Should()
                .OnlyContain(p => ConnectorAuthorization.ApprovedPolicyNames.Contains(p));
        }
    }

    // ── The role sets themselves ──────────────────────────────────────────────

    [Fact]
    public void EveryPolicyRoleSet_ContainsOnlyTheV028Vocabulary()
    {
        var sets = new (string Name, IReadOnlySet<string> Roles)[]
        {
            (ConnectorAuthorization.ReadPolicyName,    ConnectorAuthorization.ReadRoles),
            (ConnectorAuthorization.OperatePolicyName, ConnectorAuthorization.OperateRoles),
            (ConnectorAuthorization.ManagePolicyName,  ConnectorAuthorization.ManageRoles),
        };

        foreach (var (name, roles) in sets)
        {
            roles.Should().NotBeEmpty($"{name} must accept at least one role");
            roles.Should().OnlyContain(r => OrganizationRoles.All.Contains(r),
                $"{name} may only name roles that organization_memberships.role permits; an " +
                "invented role would authorize a value the database can never hold");
        }
    }

    [Fact]
    public void ConnectorManage_IsAdminOnly()
        => ConnectorAuthorization.ManageRoles.Should().BeEquivalentTo([OrganizationRoles.Admin]);

    [Fact]
    public void ConnectorOperate_IsExactlyAdminExecutiveManager()
        => ConnectorAuthorization.OperateRoles.Should().BeEquivalentTo(
            [OrganizationRoles.Admin, OrganizationRoles.Executive, OrganizationRoles.Manager]);

    [Fact]
    public void ConnectorRead_IsAllFiveApprovedRoles()
        => ConnectorAuthorization.ReadRoles.Should().BeEquivalentTo(OrganizationRoles.All);

    /// <summary>
    /// The sets must stay NESTED. ASP.NET authorization attributes are ADDITIVE: an action override
    /// is evaluated alongside the controller default, not instead of it. Nesting is what makes the
    /// override the effective policy — if Operate ever contained a role Read did not, an action
    /// marked Operate under a Read controller would silently deny that role.
    /// </summary>
    [Fact]
    public void ThePolicySets_AreNestedSoAdditiveAttributesBehaveAsIntended()
    {
        ConnectorAuthorization.ManageRoles.Should().BeSubsetOf(ConnectorAuthorization.OperateRoles);
        ConnectorAuthorization.OperateRoles.Should().BeSubsetOf(ConnectorAuthorization.ReadRoles);
    }

    [Fact]
    public void NoPolicySet_GrantsEmployeeAnythingBeyondRead()
    {
        ConnectorAuthorization.OperateRoles.Should().NotContain(OrganizationRoles.Employee);
        ConnectorAuthorization.ManageRoles.Should().NotContain(OrganizationRoles.Employee);
        ConnectorAuthorization.ManageRoles.Should().NotContain(OrganizationRoles.Analyst);
        ConnectorAuthorization.ManageRoles.Should().NotContain(OrganizationRoles.Manager);
        ConnectorAuthorization.ManageRoles.Should().NotContain(OrganizationRoles.Executive);
    }

    // ── Platform role must never leak into tenant authorization ───────────────

    /// <summary>
    /// <c>platform_role</c> carries no organization, so honouring it in a tenant policy would let a
    /// platform operator who is merely an <c>employee</c> of a tenant act as an admin inside it.
    /// </summary>
    [Fact]
    public void TheOrganizationRoleHandler_NeverConsultsPlatformRole()
    {
        var source = ReadSource("src/OrqentraApi/Auth/ConnectorAuthorizationPolicies.cs");

        StripComments(source).Should().NotContain("platform_role");
        StripComments(source).Should().NotContain("PlatformAuthorization");
        StripComments(source).Should().Contain("StringComparison.Ordinal",
            "the role claim must be matched exactly");
        StripComments(source).Should().NotContain("OrdinalIgnoreCase");
        StripComments(source).Should().NotContain("ToLower");
        StripComments(source).Should().NotContain("Trim()");
    }

    /// <summary>
    /// No rank arithmetic. The repository documents an ordering, but computing it would silently
    /// grant a future role everything beneath it; each policy names an explicit set instead.
    /// </summary>
    [Fact]
    public void ThereIsNoRoleHierarchyArithmetic()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Auth/ConnectorAuthorizationPolicies.cs"));

        source.Should().NotContainAny("RoleRank", "rank", "hierarchy", "IndexOf(role", "CompareTo");
    }

    // ── Expected placement, action by action ──────────────────────────────────

    /// <summary>
    /// The approved matrix, asserted directly. The generic guards above prove that SOME approved
    /// policy applies everywhere; this proves it is the RIGHT one, so a route cannot be quietly
    /// downgraded from Manage to Read.
    /// </summary>
    [Theory]
    // ── ConnectorRead ──
    [InlineData("ConnectorsController", "List", "ConnectorRead")]
    [InlineData("ConnectorsController", "GetById", "ConnectorRead")]
    [InlineData("ConnectorsController", "GetCapabilities", "ConnectorRead")]
    [InlineData("ConnectorsController", "GetHealth", "ConnectorRead")]
    [InlineData("ConnectorsController", "GetLogs", "ConnectorRead")]
    [InlineData("ConnectorReadController", "SyncHistory", "ConnectorRead")]
    [InlineData("ConnectorReadController", "Discovery", "ConnectorRead")]
    [InlineData("OdooDiscoveryDetailController", "OdooDiscoveryDetail", "ConnectorRead")]
    // The three surviving source-wide GETs are tombstones — config (D5-B), sync-history and
    // discovery (C+1) — and each still resolves to ConnectorRead. "Get" (the connector record) and
    // "GetSyncPlan" were DELETED in the C+1 read retirement, so they have no policy to resolve.
    [InlineData("OdooConnectorController", "GetConfig", "ConnectorRead")]
    [InlineData("OdooConnectorController", "SyncHistory", "ConnectorRead")]
    [InlineData("OdooConnectorController", "GetDiscovery", "ConnectorRead")]
    // ── ConnectorOperate ──
    [InlineData("ConnectorsController", "Test", "ConnectorOperate")]
    [InlineData("ConnectorExecutionController", "TestConnection", "ConnectorOperate")]
    [InlineData("ConnectorExecutionController", "Discovery", "ConnectorOperate")]
    [InlineData("ConnectorExecutionController", "Sync", "ConnectorOperate")]
    [InlineData("OdooConnectorController", "TestConnection", "ConnectorOperate")]
    [InlineData("OdooConnectorController", "SyncNow", "ConnectorOperate")]
    [InlineData("OdooConnectorController", "RunDiscovery", "ConnectorOperate")]
    // ── ConnectorManage ──
    [InlineData("ConnectorsController", "Register", "ConnectorManage")]
    [InlineData("ConnectorsController", "Update", "ConnectorManage")]
    [InlineData("ConnectorsController", "Enable", "ConnectorManage")]
    [InlineData("ConnectorsController", "Disable", "ConnectorManage")]
    [InlineData("ConnectorExecutionController", "Backfill", "ConnectorManage")]
    [InlineData("OdooConnectorController", "Configure", "ConnectorManage")]
    [InlineData("OdooConnectorController", "Backfill", "ConnectorManage")]
    // ── OrganizationAdmin (D3C-C, unchanged) ──
    // ── D4 generic configuration ─────────────────────────────────────────
    //
    // The schema is Read and the values are Manage, and the asymmetry is deliberate. A schema is
    // metadata about a connector TYPE and discloses nothing about the tenant, so anyone who can see
    // the connector may see what it needs. The stored VALUES are operational detail - hosts,
    // databases, service accounts - and the set of people who should read them is the set who may
    // change them.
    [InlineData("ConnectorConfigurationController", "GetSchema", "ConnectorRead")]
    [InlineData("ConnectorConfigurationController", "GetConfiguration", "ConnectorManage")]
    [InlineData("ConnectorConfigurationController", "ReplaceConfiguration", "ConnectorManage")]

    [InlineData("ConnectorSecretRecoveryController", "ListPending", "OrganizationAdmin")]
    [InlineData("ConnectorSecretRecoveryController", "GetStatus", "OrganizationAdmin")]
    [InlineData("ConnectorSecretRecoveryController", "Recover", "OrganizationAdmin")]
    public void ActionResolvesToTheApprovedPolicy(string controllerName, string actionName, string expected)
    {
        var controller = ConnectorControllers().Single(c => c.Name == controllerName);
        var action = ActionsOf(controller).Single(m => m.Name == actionName);

        var policies = EffectiveAuthorize(controller, action)
            .Select(a => a.Policy)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToList();

        policies.Should().Contain(expected,
            $"{controllerName}.{actionName} must be gated by {expected}");

        // Because the sets are nested, the strictest policy in effect IS the effective one.
        var strictest = policies
            .Select(RolesFor)
            .OrderBy(r => r.Count)
            .First();

        strictest.Should().BeEquivalentTo(RolesFor(expected),
            $"{controllerName}.{actionName}'s effective role set must be exactly {expected}'s");
    }

    private static IReadOnlySet<string> RolesFor(string policy) => policy switch
    {
        ConnectorAuthorization.ReadPolicyName => ConnectorAuthorization.ReadRoles,
        ConnectorAuthorization.OperatePolicyName => ConnectorAuthorization.OperateRoles,
        ConnectorAuthorization.ManagePolicyName => ConnectorAuthorization.ManageRoles,
        OrganizationAuthorization.AdminPolicyName =>
            new HashSet<string>(StringComparer.Ordinal) { OrganizationRoles.Admin },
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, "unapproved policy"),
    };

    /// <summary>
    /// The count is pinned so a NEW connector action cannot be added without this suite being
    /// updated — which is the moment a reviewer must decide its policy.
    /// </summary>
    [Fact]
    public void TheConnectorSurface_HasExactlyTheExpectedNumberOfActions()
    {
        var total = ConnectorControllers().Sum(c => ActionsOf(c).Count());

        // 27 through D3D, plus the three D4 generic configuration routes, plus C+1-C1's
        // ConnectorReadController.SyncHistory, plus C+1-C2's ConnectorReadController.Discovery and
        // OdooDiscoveryDetailController.OdooDiscoveryDetail (all ConnectorRead, inherited from
        // their class-level attribute) = 35; minus the two source-wide reads DELETED in the C+1
        // read retirement, OdooConnectorController.Get and OdooConnectorController.GetSyncPlan = 33.
        // (sync-history and discovery became tombstones, not deletions, so they still count.)
        total.Should().Be(33,
            "adding or removing a connector action must force a deliberate policy decision here");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static string ReadSource(string relativePath)
        => File.ReadAllText(Path.Combine(RepoRoot(), relativePath));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    private static string StripComments(string code)
    {
        var withoutBlock = System.Text.RegularExpressions.Regex.Replace(
            code, @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(
            withoutBlock, @"//.*?$", "", System.Text.RegularExpressions.RegexOptions.Multiline);
    }
}
