using System.Net;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Organizations;
using OrqentraApi.Users;

namespace OrqentraApi.Tests.Users;

/// <summary>
/// Integration tests for GET /v1/users.
/// Uses InMemoryUserRepository so no Postgres is required.
/// Each test seeds its own users to avoid cross-test state.
/// </summary>
public sealed class UserEndpointTests : IClassFixture<ApiWebApplicationFactory>, IDisposable
{
    private static readonly Guid OrgA = InMemoryOrganizationRepository.DevOrgId;
    private const string OrgAStr      = "00000000-0000-0000-0000-000000000001";
    private const string OrgBStr      = "00000000-0000-0000-0000-000000000002";

    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient               _client;

    public UserEndpointTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
        _client  = factory.CreateClient();
        // Clear between tests — factory is class-fixture (shared instance).
        _factory.UserRepository.Clear();
    }

    public void Dispose() => _factory.UserRepository.Clear();

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static UserRecord MakeUser(
        Guid   orgId,
        string email,
        string role          = "analyst",
        bool   mfaEnabled    = false,
        bool   deactivated   = false) => new(
        Id:             Guid.NewGuid(),
        OrganizationId: orgId,
        Email:          email,
        Role:           role,
        MfaEnabled:     mfaEnabled,
        CreatedAt:      DateTimeOffset.UtcNow.AddDays(-1),
        DeactivatedAt:  deactivated ? DateTimeOffset.UtcNow.AddHours(-1) : null);

    private static async Task<JsonElement> ParseDataArray(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        // Copy to avoid ObjectDisposedException after using block exits.
        return doc.RootElement.GetProperty("data").Clone();
    }

    // ── 1. Returns users scoped to the requested org ──────────────────────────

    [Fact]
    public async Task List_ReturnsUsersForRequestedOrg_WhenQueryParamProvided()
    {
        _factory.UserRepository.Seed(MakeUser(OrgA, "admin@orgA.com", "admin"));
        _factory.UserRepository.Seed(MakeUser(OrgA, "analyst@orgA.com", "analyst"));

        var resp = await _client.GetAsync($"/v1/users?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        var emails = data.EnumerateArray()
            .Select(u => u.GetProperty("email").GetString())
            .ToList();

        emails.Should().HaveCount(2);
        emails.Should().Contain("admin@orgA.com");
        emails.Should().Contain("analyst@orgA.com");
    }

    // ── 2. Org B cannot see Org A users ──────────────────────────────────────

    [Fact]
    public async Task List_OrgB_DoesNotSeeOrgAUsers()
    {
        _factory.UserRepository.Seed(MakeUser(OrgA, "admin@orgA.com", "admin"));
        // No users seeded for org B.

        var resp = await _client.GetAsync($"/v1/users?organization_id={OrgBStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        data.EnumerateArray().Should().BeEmpty("org B must not see org A users");
    }

    // ── 3. Deactivated users excluded by default ──────────────────────────────

    [Fact]
    public async Task List_ExcludesDeactivatedUsers_ByDefault()
    {
        _factory.UserRepository.Seed(MakeUser(OrgA, "active@orgA.com",   deactivated: false));
        _factory.UserRepository.Seed(MakeUser(OrgA, "inactive@orgA.com", deactivated: true));

        var resp = await _client.GetAsync($"/v1/users?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        var emails = data.EnumerateArray()
            .Select(u => u.GetProperty("email").GetString())
            .ToList();

        emails.Should().ContainSingle().Which.Should().Be("active@orgA.com");
    }

    // ── 4. include_deactivated=true returns all users ─────────────────────────

    [Fact]
    public async Task List_IncludesDeactivatedUsers_WhenFlagSet()
    {
        _factory.UserRepository.Seed(MakeUser(OrgA, "active@orgA.com",   deactivated: false));
        _factory.UserRepository.Seed(MakeUser(OrgA, "inactive@orgA.com", deactivated: true));

        var resp = await _client.GetAsync(
            $"/v1/users?organization_id={OrgAStr}&include_deactivated=true");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        data.EnumerateArray().Should().HaveCount(2);

        // deactivated_at must be present for the deactivated user.
        var inactive = data.EnumerateArray()
            .First(u => u.GetProperty("email").GetString() == "inactive@orgA.com");
        inactive.TryGetProperty("deactivated_at", out _).Should().BeTrue(
            "deactivated_at must be returned when include_deactivated=true");
    }

    // ── 5. Sensitive fields are never returned ────────────────────────────────

    [Fact]
    public async Task List_NeverReturnsSensitiveFields()
    {
        _factory.UserRepository.Seed(MakeUser(OrgA, "user@orgA.com"));

        var resp = await _client.GetAsync($"/v1/users?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        var user = data.EnumerateArray().First();

        // Safe fields present.
        user.TryGetProperty("id",          out _).Should().BeTrue();
        user.TryGetProperty("email",       out _).Should().BeTrue();
        user.TryGetProperty("role",        out _).Should().BeTrue();
        user.TryGetProperty("mfa_enabled", out _).Should().BeTrue();
        user.TryGetProperty("created_at",  out _).Should().BeTrue();

        // Sensitive fields must never appear.
        user.TryGetProperty("password_hash",   out _).Should().BeFalse("never expose password_hash");
        user.TryGetProperty("mfa_secret",      out _).Should().BeFalse("never expose mfa_secret");
        user.TryGetProperty("organization_id", out _).Should().BeFalse("internal field not needed by caller");

        // deactivated_at omitted by default (user is active).
        user.TryGetProperty("deactivated_at", out _).Should().BeFalse(
            "deactivated_at omitted unless include_deactivated=true");
    }

    // ── 6. JWT org claim takes precedence over query param ────────────────────

    [Fact]
    public async Task List_JwtClaimTakesPrecedence_OverQueryParam()
    {
        _factory.UserRepository.Seed(MakeUser(OrgA, "admin@orgA.com"));
        _factory.UserRepository.Seed(MakeUser(Guid.Parse(OrgBStr), "admin@orgB.com"));

        var client = _factory.CreateClient();
        TestJwtBuilder.SetOrg(client, OrgAStr);

        // Query param says org B, JWT says org A — JWT must win.
        var resp = await client.GetAsync($"/v1/users?organization_id={OrgBStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        var emails = data.EnumerateArray()
            .Select(u => u.GetProperty("email").GetString())
            .ToList();

        emails.Should().ContainSingle().Which.Should().Be("admin@orgA.com",
            "JWT org claim must override query param");
    }

    // ── 7. Missing org param returns 400 ──────────────────────────────────────

    [Fact]
    public async Task List_Returns400_WhenNoOrgIdProvided()
    {
        var resp = await _client.GetAsync("/v1/users");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("MISSING_ORG");
    }
}
