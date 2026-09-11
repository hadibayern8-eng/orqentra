using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D3D — behavioural proof that the connector surface actually ENFORCES the approved policies.
///
/// The structural guard proves PLACEMENT across all 27 actions. This proves ENFORCEMENT: that a
/// role which should be refused really is, through the real authorization pipeline, on every route
/// whose access narrows.
///
/// WHAT IS BEING DEFENDED. Before D3D, every one of these routes accepted any authenticated member
/// of the organization. An `employee` could register a connector, rewrite fourteen of its fields,
/// disable ingestion, write a Vault credential through the legacy Odoo configure route, and trigger
/// an unbounded republish. None of those was ever intended.
///
/// A DENIED CALL MUST NOT REACH THE HANDLER, and the assertions below rely on that: authorization
/// runs before the tenant lookup, so a 403 is returned for every connector id — real or invented —
/// and therefore says nothing about whether the target exists.
/// </summary>
public sealed class ConnectorRoleMatrixTests
{
    private const string Org = ApiWebApplicationFactory.DefaultOrgId;

    /// <summary>A connector id that does not exist. Authorization must refuse before anything looks.</summary>
    private static readonly Guid Absent = new("cccccccc-0000-4000-8000-00000000000c");

    private const string Admin = "admin";
    private const string Executive = "executive";
    private const string Manager = "manager";
    private const string Analyst = "analyst";
    private const string Employee = "employee";

    // ── The surface under test, by policy class ───────────────────────────────

    /// <summary>Read routes. Nobody loses access; every approved role must still reach them.</summary>
    public static TheoryData<string, string> ReadRoutes() => new()
    {
        { "GET",  "/v1/connectors" },
        { "GET",  $"/v1/connectors/{Absent}" },
        { "GET",  $"/v1/connectors/{Absent}/capabilities" },
        { "GET",  $"/v1/connectors/{Absent}/health" },
        { "GET",  $"/v1/connectors/{Absent}/logs" },
        { "GET",  $"/v1/connectors/{Absent}/sync-history" },
        { "GET",  $"/v1/connectors/{Absent}/discovery" },
        { "GET",  $"/v1/connectors/{Absent}/odoo/discovery-detail" },
        // The three source-wide GETs that still EXIST are all tombstones now — config (D5-B),
        // sync-history and discovery (C+1) — and each is still ConnectorRead-protected, so every
        // approved role must still get PAST authorization (to the 410). The connector-record route and
        // sync-plan were DELETED in C+1; they are no longer read routes at all, and their anonymous
        // 401 is pinned by AnonymousTenantAccessTests and OdooLegacyReadRetirementTests instead.
        { "GET",  "/v1/connectors/odoo/config" },
        { "GET",  "/v1/connectors/odoo/sync-history" },
        { "GET",  "/v1/connectors/odoo/discovery" },
    };

    /// <summary>Operate routes — 7, 11, 12, 13, 18, 19, 22. analyst and employee lose these.</summary>
    public static TheoryData<string, string> OperateRoutes() => new()
    {
        { "POST", $"/v1/connectors/{Absent}/test" },              // 7
        { "POST", $"/v1/connectors/{Absent}/test-connection" },   // 11
        { "POST", $"/v1/connectors/{Absent}/discovery" },         // 12
        { "POST", $"/v1/connectors/{Absent}/sync" },              // 13
        { "POST", "/v1/connectors/odoo/test-connection" },        // 18
        { "POST", "/v1/connectors/odoo/sync-now" },               // 19
        { "POST", "/v1/connectors/odoo/discovery/run" },          // 22
    };

    /// <summary>Manage routes — 2, 4, 5, 6, 14, 17, 24. Everyone below admin loses these.</summary>
    public static TheoryData<string, string> ManageRoutes() => new()
    {
        { "POST", "/v1/connectors" },                             // 2
        { "PUT",  $"/v1/connectors/{Absent}" },                   // 4
        { "POST", $"/v1/connectors/{Absent}/enable" },            // 5
        { "POST", $"/v1/connectors/{Absent}/disable" },           // 6
        { "POST", $"/v1/connectors/{Absent}/backfill" },          // 14
        { "POST", "/v1/connectors/odoo/configure" },              // 17
        { "POST", "/v1/connectors/odoo/backfill" },               // 24

        // D5-B: the two ownership transitions. Manage — and the reason is not "writes are
        // admin-only". These are the operations that SURRENDER A WORKING LEGACY FALLBACK, one of
        // them irreversibly. A never-legacy connector has no fallback to give up, so its first
        // verification stays ordinary ConnectorOperate.
        //
        // Being in this list means every role below admin is refused, INCLUDING a platform
        // super_admin holding a non-admin tenant membership — proven by the shared theories below
        // rather than restated here.
        { "POST", $"/v1/connectors/{Absent}/configuration/adopt-legacy" },     // 31
        { "POST", $"/v1/connectors/{Absent}/configuration/activate-legacy" }, // 32
    };

    // ── Harness ───────────────────────────────────────────────────────────────

    private static async Task<HttpResponseMessage> CallAsync(
        WebApplicationFactory<Program> factory, string method, string path,
        string? role = Admin, string? platformRole = null, string? token = null)
    {
        var client = token is not null
            ? factory.CreateClientWithToken(token)
            : role is null
                ? factory.CreateClient()
                : factory.CreateClientForOrg(Org, role, platformRole);

        var request = new HttpRequestMessage(new HttpMethod(method), path);

        // A body only matters once authorization has already passed; every denial assertion below
        // must fail on the role, never on model binding.
        if (method is "POST" or "PUT") request.Content = JsonContent.Create(new { });

        return await client.SendAsync(request);
    }

    /// <summary>
    /// Denied means 403 and ONLY 403. Not 404, not 422, not 500 — anything else would mean the
    /// request reached past authorization.
    /// </summary>
    private static async Task AssertForbiddenAsync(
        WebApplicationFactory<Program> factory, string method, string path,
        string role, string? platformRole = null)
    {
        var response = await CallAsync(factory, method, path, role, platformRole);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            $"{role} must be refused {method} {path} before the request reaches the handler");
    }

    /// <summary>
    /// Allowed means "got past authorization". The route may then legitimately answer 404 (the
    /// connector does not exist), 409, 422 or 500 from a downstream stub — what matters is that it
    /// is NOT 401 and NOT 403.
    /// </summary>
    private static async Task AssertAuthorizedAsync(
        WebApplicationFactory<Program> factory, string method, string path,
        string role, string? platformRole = null)
    {
        var response = await CallAsync(factory, method, path, role, platformRole);
        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden,
            $"{role} must pass authorization for {method} {path}");
        response.StatusCode.Should().NotBe(HttpStatusCode.Unauthorized,
            $"{role} presents a valid token for {method} {path}");
    }

    // ── ConnectorRead ─────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(ReadRoutes))]
    public async Task ReadRoutes_AreUnchangedForEveryApprovedRole(string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();

        foreach (var role in new[] { Admin, Executive, Manager, Analyst, Employee })
            await AssertAuthorizedAsync(factory, method, path, role);
    }

    [Theory]
    [MemberData(nameof(ReadRoutes))]
    public async Task ReadRoutes_RejectAnonymousCallers(string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();

        var response = await CallAsync(factory, method, path, role: null);
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── ConnectorOperate ──────────────────────────────────────────────────────

    /// <summary>
    /// §8 — every Operate route proves the lower role is denied. Not one representative route:
    /// an attribute missing from a single action would otherwise go unnoticed.
    /// </summary>
    [Theory]
    [MemberData(nameof(OperateRoutes))]
    public async Task OperateRoutes_DenyAnalystAndEmployee(string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();

        await AssertForbiddenAsync(factory, method, path, Analyst);
        await AssertForbiddenAsync(factory, method, path, Employee);
    }

    [Theory]
    [MemberData(nameof(OperateRoutes))]
    public async Task OperateRoutes_AdmitManagerExecutiveAndAdmin(string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();

        await AssertAuthorizedAsync(factory, method, path, Manager);
        await AssertAuthorizedAsync(factory, method, path, Executive);
        await AssertAuthorizedAsync(factory, method, path, Admin);
    }

    // ── ConnectorManage ───────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(ManageRoutes))]
    public async Task ManageRoutes_DenyEveryRoleBelowAdmin(string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();

        await AssertForbiddenAsync(factory, method, path, Executive);
        await AssertForbiddenAsync(factory, method, path, Manager);
        await AssertForbiddenAsync(factory, method, path, Analyst);
        await AssertForbiddenAsync(factory, method, path, Employee);
    }

    [Theory]
    [MemberData(nameof(ManageRoutes))]
    public async Task ManageRoutes_AdmitAdmin(string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();
        await AssertAuthorizedAsync(factory, method, path, Admin);
    }

    // ── Claim handling ────────────────────────────────────────────────────────

    /// <summary>
    /// §23 — fail closed. An authenticated token with no usable role claim must not fall back to
    /// `employee`: granting access on the strength of an ABSENCE is the failure mode this prevents.
    /// </summary>
    [Fact]
    public async Task AMissingRoleClaim_IsForbiddenEverywhere()
    {
        using var factory = new ApiWebApplicationFactory();
        var token = ApiWebApplicationFactory.MintToken(Org, role: string.Empty);

        foreach (var path in new[]
                 {
                     "/v1/connectors",
                     "/v1/connectors/odoo/sync-now",
                     "/v1/connectors/odoo/configure",
                 })
        {
            var method = path == "/v1/connectors" ? "GET" : "POST";
            var response = await CallAsync(factory, method, path, token: token);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
                $"{path} must fail closed when the role claim carries no usable value");
        }
    }

    /// <summary>
    /// A token carrying NO role claim at all — distinct from one carrying an empty value. Both must
    /// fail closed, and only a genuinely absent claim proves there is no implicit fallback.
    /// </summary>
    [Fact]
    public async Task AnAbsentRoleClaim_IsForbiddenEverywhere()
    {
        using var factory = new ApiWebApplicationFactory();
        var token = ApiWebApplicationFactory.MintToken(Org, includeRole: false);

        (await CallAsync(factory, "GET", "/v1/connectors", token: token))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "ConnectorRead must fail closed");
        (await CallAsync(factory, "POST", "/v1/connectors/odoo/sync-now", token: token))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "ConnectorOperate must fail closed");
        (await CallAsync(factory, "POST", "/v1/connectors/odoo/configure", token: token))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "ConnectorManage must fail closed");
    }

    /// <summary>
    /// THE EXACT LITERAL "admin" IS ALLOWED. Stated as its own test because the malformed-variant
    /// theory below contains values that RENDER almost identically — "admin " and " admin" differ
    /// from "admin" by one space each — and a reader skimming the two together could easily believe
    /// the valid value is being denied. It is not: no deny case anywhere contains the bare literal.
    /// </summary>
    [Fact]
    public async Task TheExactAdminLiteral_IsAllowedOnEveryPolicyClass()
    {
        using var factory = new ApiWebApplicationFactory();

        Admin.Should().Be("admin");
        Admin.Should().HaveLength(5, "the accepted value carries no surrounding whitespace");

        await AssertAuthorizedAsync(factory, "GET", "/v1/connectors", Admin);
        await AssertAuthorizedAsync(factory, "POST", "/v1/connectors/odoo/sync-now", Admin);
        await AssertAuthorizedAsync(factory, "POST", "/v1/connectors/odoo/configure", Admin);
    }

    /// <summary>
    /// Exact ordinal matching. A case-insensitive or trimming comparison would accept values
    /// organization_memberships.role can never hold.
    ///
    /// The two whitespace cases are the ones worth reading carefully: <c>"admin "</c> has a TRAILING
    /// space and <c>" admin"</c> a LEADING one. Neither is the accepted value, and the length
    /// assertion inside the test makes that explicit rather than leaving it to the eye.
    /// </summary>
    [Theory]
    [InlineData("ADMIN")]
    [InlineData("Admin")]
    [InlineData("admin ")]
    [InlineData(" admin")]
    [InlineData("Administrator")]
    [InlineData("super_admin")]
    [InlineData("adminn")]
    public async Task RoleClaimVariants_DoNotSatisfyAnyConnectorPolicy(string role)
    {
        using var factory = new ApiWebApplicationFactory();

        // Guards the theory against itself: if a case were ever edited down to the accepted value,
        // this suite would start asserting that a valid admin is denied.
        role.Should().NotBe(Admin, "a malformed-variant case must never be the accepted literal");

        // Even the most permissive policy refuses a value outside the vocabulary.
        (await CallAsync(factory, "GET", "/v1/connectors", role))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CallAsync(factory, "POST", "/v1/connectors/odoo/sync-now", role))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CallAsync(factory, "POST", "/v1/connectors/odoo/configure", role))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AnExpiredToken_IsUnauthorizedNotForbidden()
    {
        using var factory = new ApiWebApplicationFactory();
        var expired = ApiWebApplicationFactory.MintToken(
            Org, Admin, expires: DateTime.UtcNow.AddMinutes(-5));

        (await CallAsync(factory, "GET", "/v1/connectors", token: expired))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ATokenWithoutAnOrganizationClaim_FailsClosed()
    {
        using var factory = new ApiWebApplicationFactory();
        var noOrg = ApiWebApplicationFactory.MintToken(role: Admin, includeOrg: false);

        // Authorization passes on the role; the tenant resolver then refuses. Either way the
        // request never reaches tenant data.
        var response = await CallAsync(factory, "GET", "/v1/connectors", token: noOrg);
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "a token carrying no usable organization claim is malformed credentials");
    }

    // ── Platform role must never escalate inside a tenant ─────────────────────

    /// <summary>
    /// §2 / §20 — platform_role carries NO organization. Honouring it in a tenant policy would let a
    /// platform operator who is merely an employee of organization X act as an admin inside X.
    /// </summary>
    [Theory]
    [MemberData(nameof(ManageRoutes))]
    public async Task PlatformSuperAdminWithLowTenantRole_GainsNothingOnManageRoutes(
        string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();

        await AssertForbiddenAsync(factory, method, path, Employee, platformRole: "super_admin");
        await AssertForbiddenAsync(factory, method, path, Analyst, platformRole: "super_admin");
        await AssertForbiddenAsync(factory, method, path, Manager, platformRole: "super_admin");
    }

    [Theory]
    [MemberData(nameof(OperateRoutes))]
    public async Task PlatformSuperAdminWithLowTenantRole_GainsNothingOnOperateRoutes(
        string method, string path)
    {
        using var factory = new ApiWebApplicationFactory();

        await AssertForbiddenAsync(factory, method, path, Employee, platformRole: "super_admin");
        await AssertForbiddenAsync(factory, method, path, Analyst, platformRole: "super_admin");
    }

    [Fact]
    public async Task PlatformSuperAdminWhoIsAlsoTenantAdmin_IsAdmittedThroughTheMembership()
    {
        using var factory = new ApiWebApplicationFactory();

        await AssertAuthorizedAsync(factory, "GET", "/v1/connectors", Admin, "super_admin");
        await AssertAuthorizedAsync(factory, "POST", "/v1/connectors/odoo/sync-now", Admin, "super_admin");
        await AssertAuthorizedAsync(factory, "POST", "/v1/connectors/odoo/configure", Admin, "super_admin");
    }

    /// <summary>
    /// A platform operator with no tenant context at all cannot reach a tenant connector route,
    /// however privileged they are platform-side.
    /// </summary>
    [Fact]
    public async Task PlatformSuperAdminWithNoOrganization_CannotReachTheConnectorSurface()
    {
        using var factory = new ApiWebApplicationFactory();
        var token = ApiWebApplicationFactory.MintToken(
            role: Admin, platformRole: "super_admin", includeOrg: false);

        (await CallAsync(factory, "GET", "/v1/connectors", token: token))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Authorization must not leak target existence ──────────────────────────

    /// <summary>
    /// §10 — an insufficient role is refused BEFORE the tenant lookup, so the 403 is identical for a
    /// connector that exists and one that never did. If authorization ran after the lookup, the pair
    /// would differ and the difference would be an existence oracle.
    /// </summary>
    [Fact]
    public async Task AnInsufficientRole_LearnsNothingAboutWhetherTheTargetExists()
    {
        using var factory = new ApiWebApplicationFactory();

        var real = await SeedConnectorAsync(factory);
        var invented = Guid.NewGuid();

        foreach (var id in new[] { real, invented })
        {
            var response = await CallAsync(
                factory, "POST", $"/v1/connectors/{id}/sync", Analyst);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
                "the refusal is a property of the caller, never of the target");
        }
    }

    /// <summary>
    /// And the converse: a sufficiently authorized role gets 404 for a connector that does not
    /// exist — proving the 403s above really were authorization and not a missing route.
    /// </summary>
    [Fact]
    public async Task AnAuthorizedRole_ReachesTheHandlerAndGetsATenantScopedNotFound()
    {
        using var factory = new ApiWebApplicationFactory();

        var response = await CallAsync(
            factory, "GET", $"/v1/connectors/{Guid.NewGuid()}", Employee);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "an authorized caller reaches the tenant lookup, which reports the connector absent");
    }

    private static async Task<Guid> SeedConnectorAsync(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClientForOrg(Org, Admin);
        var response = await client.PostAsJsonAsync(
            "/v1/connectors", ConnectorTestData.ValidPollingRequest());

        response.StatusCode.Should().Be(HttpStatusCode.Created,
            "the fixture needs a real connector to compare against an invented one");

        using var doc = System.Text.Json.JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return Guid.Parse(doc.RootElement.GetProperty("data")
            .GetProperty("connector_id").GetString()!);
    }
}
