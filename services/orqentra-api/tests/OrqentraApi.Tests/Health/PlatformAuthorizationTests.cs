using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Xunit;

namespace OrqentraApi.Tests.Health;

/// <summary>
/// The platform boundary. Frontend navigation gating is convenience only - the API must
/// refuse a caller who lacks platform_role regardless of their organization role.
/// </summary>
public sealed class PlatformAuthorizationTests
{
    private static async Task<bool> Evaluate(params Claim[] claims)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "test"));
        var requirement = new PlatformAdminRequirement();
        var context = new AuthorizationHandlerContext([requirement], user, resource: null);

        await new PlatformAdminHandler().HandleAsync(context);
        return context.HasSucceeded;
    }

    [Fact]
    public async Task PlatformSuperAdmin_IsAllowed()
        => (await Evaluate(
                new Claim("sub", "u1"),
                new Claim("org", "o1"),
                new Claim("role", "analyst"),
                new Claim(PlatformAuthorization.ClaimType, PlatformAuthorization.SuperAdmin)))
            .Should().BeTrue();

    [Fact]
    public async Task OrdinaryOrganizationUser_IsDenied()
        => (await Evaluate(new Claim("sub", "u1"), new Claim("org", "o1"), new Claim("role", "employee")))
            .Should().BeFalse();

    [Fact]
    public async Task OrganizationAdminWithoutPlatformRole_IsDenied()
        => (await Evaluate(new Claim("sub", "u1"), new Claim("org", "o1"), new Claim("role", "admin")))
            .Should().BeFalse("organization admin is not a platform operator");

    [Fact]
    public async Task OrganizationRoleSuperAdmin_DoesNotGrantPlatformAccess()
        // users.role='super_admin' is an ORGANIZATION role. Only the separate
        // platform_role claim may unlock platform surfaces.
        => (await Evaluate(new Claim("sub", "u1"), new Claim("org", "o1"), new Claim("role", "super_admin")))
            .Should().BeFalse();

    [Theory]
    [InlineData("")]
    [InlineData("SUPER_ADMIN")]
    [InlineData("Super_Admin")]
    [InlineData("admin")]
    [InlineData("true")]
    public async Task WrongOrEmptyPlatformClaimValue_IsDenied(string value)
        => (await Evaluate(
                new Claim("sub", "u1"),
                new Claim("org", "o1"),
                new Claim("role", "admin"),
                new Claim(PlatformAuthorization.ClaimType, value)))
            .Should().BeFalse();

    [Fact]
    public async Task NoClaimsAtAll_IsDenied()
        => (await Evaluate()).Should().BeFalse();
}

public sealed class PlatformEndpointAuthorizationTests
{
    [Theory]
    [InlineData("/v1/platform/health")]
    [InlineData("/v1/platform/health/summary")]
    public async Task AnonymousCaller_IsRejected(string route)
    {
        using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(route);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        response.StatusCode.Should().NotBe(HttpStatusCode.OK, "platform health must never be anonymous");
    }
}
