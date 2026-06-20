using System.Net;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Memberships;
using OrqentraApi.Tests.Organizations;

namespace OrqentraApi.Tests.Memberships;

/// <summary>
/// Integration tests for GET /v1/memberships and GET /v1/memberships/{id}.
/// Uses InMemoryMembershipRepository so no Postgres is required.
/// Each test seeds its own memberships; repository is cleared between tests.
/// </summary>
public sealed class MembershipEndpointTests : IClassFixture<ApiWebApplicationFactory>, IDisposable
{
    private static readonly Guid   OrgA    = InMemoryOrganizationRepository.DevOrgId;
    private const           string OrgAStr = "00000000-0000-0000-0000-000000000001";
    private const           string OrgBStr = "00000000-0000-0000-0000-000000000002";

    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient               _client;

    public MembershipEndpointTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
        _client  = factory.CreateClient();
        _factory.MembershipRepository.Clear();
    }

    public void Dispose() => _factory.MembershipRepository.Clear();

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static MembershipRecord MakeMembership(
        Guid   orgId,
        string email,
        string role        = "analyst",
        bool   deactivated = false) => new(
        Id:             Guid.NewGuid(),
        UserId:         Guid.NewGuid(),
        OrganizationId: orgId,
        Email:          email,
        Role:           role,
        JoinedAt:       DateTimeOffset.UtcNow.AddDays(-30),
        CreatedAt:      DateTimeOffset.UtcNow.AddDays(-30),
        DeactivatedAt:  deactivated ? DateTimeOffset.UtcNow.AddDays(-1) : null);

    private static async Task<JsonElement> ParseDataArray(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static async Task<JsonElement> ParseDataObject(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static async Task<JsonElement> ParseMeta(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("meta").Clone();
    }

    // ── 1. Org A returns its three memberships ────────────────────────────────

    [Fact]
    public async Task List_OrgA_ReturnsThreeMemberships()
    {
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "admin@orgA.com",   "admin"));
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "analyst@orgA.com", "analyst"));
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "manager@orgA.com", "manager"));

        var resp = await _client.GetAsync($"/v1/memberships?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        data.GetArrayLength().Should().Be(3);
        var emails = data.EnumerateArray()
            .Select(m => m.GetProperty("email").GetString())
            .ToList();
        emails.Should().Contain("admin@orgA.com");
        emails.Should().Contain("analyst@orgA.com");
        emails.Should().Contain("manager@orgA.com");
    }

    // ── 2. Org B returns only its one membership ──────────────────────────────

    [Fact]
    public async Task List_OrgB_ReturnsOnlyOrgBMembership()
    {
        _factory.MembershipRepository.Seed(MakeMembership(OrgA,             "admin@orgA.com", "admin"));
        _factory.MembershipRepository.Seed(MakeMembership(Guid.Parse(OrgBStr), "admin@orgB.com", "admin"));

        var resp = await _client.GetAsync($"/v1/memberships?organization_id={OrgBStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        data.GetArrayLength().Should().Be(1);
        data[0].GetProperty("email").GetString().Should().Be("admin@orgB.com");
    }

    // ── 3. Org A cannot retrieve Org B membership by ID ──────────────────────

    [Fact]
    public async Task GetById_OrgA_CannotRetrieveOrgBMembership()
    {
        var orgBMembership = MakeMembership(Guid.Parse(OrgBStr), "admin@orgB.com", "admin");
        _factory.MembershipRepository.Seed(orgBMembership);

        var resp = await _client.GetAsync(
            $"/v1/memberships/{orgBMembership.Id}?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── 4. Org B cannot retrieve Org A membership by ID ──────────────────────

    [Fact]
    public async Task GetById_OrgB_CannotRetrieveOrgAMembership()
    {
        var orgAMembership = MakeMembership(OrgA, "admin@orgA.com", "admin");
        _factory.MembershipRepository.Seed(orgAMembership);

        var resp = await _client.GetAsync(
            $"/v1/memberships/{orgAMembership.Id}?organization_id={OrgBStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── 5. Default list excludes deactivated memberships ─────────────────────

    [Fact]
    public async Task List_ExcludesDeactivatedMemberships_ByDefault()
    {
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "active@orgA.com",   deactivated: false));
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "inactive@orgA.com", deactivated: true));

        var resp = await _client.GetAsync($"/v1/memberships?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        data.GetArrayLength().Should().Be(1);
        data[0].GetProperty("email").GetString().Should().Be("active@orgA.com");
    }

    // ── 6. include_deactivated=true includes deactivated memberships ──────────

    [Fact]
    public async Task List_IncludesDeactivatedMemberships_WhenFlagSet()
    {
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "active@orgA.com",   deactivated: false));
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "inactive@orgA.com", deactivated: true));

        var resp = await _client.GetAsync(
            $"/v1/memberships?organization_id={OrgAStr}&include_deactivated=true");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);

        data.GetArrayLength().Should().Be(2);

        var inactive = data.EnumerateArray()
            .First(m => m.GetProperty("email").GetString() == "inactive@orgA.com");
        inactive.TryGetProperty("deactivated_at", out _).Should().BeTrue(
            "deactivated_at must be present when include_deactivated=true");
    }

    // ── 7. Missing organization_id returns 400 ────────────────────────────────

    [Fact]
    public async Task List_Returns400_WhenNoOrgIdProvided()
    {
        var resp = await _client.GetAsync("/v1/memberships");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("MISSING_ORG");
    }

    // ── 8. Invalid organization_id returns 400 ────────────────────────────────

    [Fact]
    public async Task List_Returns400_WhenOrgIdIsInvalidUuid()
    {
        var resp = await _client.GetAsync("/v1/memberships?organization_id=not-a-uuid");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("INVALID_ORG");
    }

    // ── 9. Invalid membership ID returns 400 ─────────────────────────────────

    [Fact]
    public async Task GetById_Returns400_WhenMembershipIdIsInvalidUuid()
    {
        var resp = await _client.GetAsync(
            $"/v1/memberships/not-a-uuid?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("INVALID_MEMBERSHIP_ID");
    }

    // ── 10. Unknown membership in selected org returns 404 ────────────────────

    [Fact]
    public async Task GetById_Returns404_WhenMembershipNotFoundInOrg()
    {
        var unknownId = Guid.NewGuid();

        var resp = await _client.GetAsync(
            $"/v1/memberships/{unknownId}?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("MEMBERSHIP_NOT_FOUND");
    }

    // ── 11. Response never exposes sensitive fields ───────────────────────────

    [Fact]
    public async Task List_NeverReturnsSensitiveFields()
    {
        _factory.MembershipRepository.Seed(MakeMembership(OrgA, "member@orgA.com"));

        var resp = await _client.GetAsync($"/v1/memberships?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);
        var member = data.EnumerateArray().First();

        // Safe fields present.
        member.TryGetProperty("id",         out _).Should().BeTrue();
        member.TryGetProperty("user_id",    out _).Should().BeTrue();
        member.TryGetProperty("email",      out _).Should().BeTrue();
        member.TryGetProperty("role",       out _).Should().BeTrue();
        member.TryGetProperty("joined_at",  out _).Should().BeTrue();
        member.TryGetProperty("created_at", out _).Should().BeTrue();

        // Sensitive fields must never appear.
        member.TryGetProperty("password_hash",   out _).Should().BeFalse("never expose password_hash");
        member.TryGetProperty("mfa_secret",      out _).Should().BeFalse("never expose mfa_secret");
        member.TryGetProperty("token_hash",      out _).Should().BeFalse("never expose token_hash");
        member.TryGetProperty("refresh_token",   out _).Should().BeFalse("never expose refresh tokens");

        // deactivated_at omitted when member is active (not using include_deactivated=true).
        member.TryGetProperty("deactivated_at", out _).Should().BeFalse(
            "deactivated_at omitted for active members unless include_deactivated=true");
    }

    // ── 12. GetById returns correct membership fields ─────────────────────────

    [Fact]
    public async Task GetById_ReturnsCorrectMembershipFields()
    {
        var membership = MakeMembership(OrgA, "admin@orgA.com", "admin");
        _factory.MembershipRepository.Seed(membership);

        var resp = await _client.GetAsync(
            $"/v1/memberships/{membership.Id}?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataObject(resp);

        data.GetProperty("id").GetString().Should().Be(membership.Id.ToString());
        data.GetProperty("user_id").GetString().Should().Be(membership.UserId.ToString());
        data.GetProperty("email").GetString().Should().Be("admin@orgA.com");
        data.GetProperty("role").GetString().Should().Be("admin");
        data.TryGetProperty("joined_at",  out _).Should().BeTrue();
        data.TryGetProperty("created_at", out _).Should().BeTrue();

        // Sensitive fields must not appear in single-item response.
        data.TryGetProperty("password_hash", out _).Should().BeFalse();
        data.TryGetProperty("mfa_secret",    out _).Should().BeFalse();
        data.TryGetProperty("token_hash",    out _).Should().BeFalse();
    }

    // ── 13. meta.organization_id matches requested org ────────────────────────

    [Fact]
    public async Task List_Meta_OrganizationId_MatchesRequestedOrg()
    {
        var resp = await _client.GetAsync($"/v1/memberships?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var meta = await ParseMeta(resp);
        meta.GetProperty("organization_id").GetString().Should().Be(OrgAStr);
    }

    // ── 14. GetById missing org ID returns 400 ────────────────────────────────

    [Fact]
    public async Task GetById_Returns400_WhenNoOrgIdProvided()
    {
        var membId = Guid.NewGuid();
        var resp = await _client.GetAsync($"/v1/memberships/{membId}");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToList();
        errors.Should().NotBeEmpty();
        errors[0].GetProperty("code").GetString().Should().Be("MISSING_ORG");
    }
}
