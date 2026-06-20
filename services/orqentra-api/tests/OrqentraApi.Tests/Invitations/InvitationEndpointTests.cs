using System.Net;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Invitations;
using OrqentraApi.Tests.Organizations;

namespace OrqentraApi.Tests.Invitations;

/// <summary>
/// Integration tests for GET /v1/invitations.
/// Uses InMemoryInvitationRepository so no Postgres is required.
/// Each test seeds its own invitations via Dispose-cleared state.
/// </summary>
public sealed class InvitationEndpointTests : IClassFixture<ApiWebApplicationFactory>, IDisposable
{
    private static readonly Guid   OrgA    = InMemoryOrganizationRepository.DevOrgId;
    private const           string OrgAStr = "00000000-0000-0000-0000-000000000001";
    private const           string OrgBStr = "00000000-0000-0000-0000-000000000002";

    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient               _client;

    public InvitationEndpointTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
        _client  = factory.CreateClient();
        _factory.InvitationRepository.Clear();
    }

    public void Dispose() => _factory.InvitationRepository.Clear();

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static InvitationRecord MakeInvitation(
        Guid   orgId,
        string email,
        string role   = "analyst",
        string status = "pending") => new(
        Id:             Guid.NewGuid(),
        OrganizationId: orgId,
        Email:          email,
        Role:           role,
        Status:         status,
        ExpiresAt:      DateTimeOffset.UtcNow.AddDays(3),
        AcceptedAt:     status == "accepted" ? DateTimeOffset.UtcNow.AddHours(-1) : null,
        RevokedAt:      status == "revoked"  ? DateTimeOffset.UtcNow.AddHours(-1) : null,
        CreatedAt:      DateTimeOffset.UtcNow.AddHours(-2));

    private static async Task<JsonElement> ParseDataArray(HttpResponseMessage resp)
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

    // ── 1. Returns empty list when org has no invitations ─────────────────────

    [Fact]
    public async Task ReturnsEmptyList_WhenOrgHasNoInvitations()
    {
        var resp = await _client.GetAsync($"/v1/invitations?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);
        data.GetArrayLength().Should().Be(0);
    }

    // ── 2. Returns invitations scoped to the requested org ────────────────────

    [Fact]
    public async Task ReturnsInvitations_ForCorrectOrg()
    {
        _factory.InvitationRepository.Seed(MakeInvitation(OrgA, "alice@example.com", "admin"));
        _factory.InvitationRepository.Seed(MakeInvitation(OrgA, "bob@example.com",   "analyst"));

        var resp = await _client.GetAsync($"/v1/invitations?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);
        data.GetArrayLength().Should().Be(2);

        var emails = data.EnumerateArray()
            .Select(e => e.GetProperty("email").GetString())
            .OrderBy(e => e)
            .ToList();
        emails.Should().Equal("alice@example.com", "bob@example.com");
    }

    // ── 3. Does not return invitations from another org ───────────────────────

    [Fact]
    public async Task DoesNotReturn_InvitationsFromOtherOrg()
    {
        _factory.InvitationRepository.Seed(MakeInvitation(OrgA, "orgA-user@example.com"));
        _factory.InvitationRepository.Seed(
            MakeInvitation(Guid.Parse(OrgBStr), "orgB-user@example.com"));

        var resp = await _client.GetAsync($"/v1/invitations?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);
        data.GetArrayLength().Should().Be(1);
        data[0].GetProperty("email").GetString().Should().Be("orgA-user@example.com");
    }

    // ── 4. Filters by status ──────────────────────────────────────────────────

    [Fact]
    public async Task FiltersInvitations_ByStatus()
    {
        _factory.InvitationRepository.Seed(MakeInvitation(OrgA, "pending@example.com",  status: "pending"));
        _factory.InvitationRepository.Seed(MakeInvitation(OrgA, "accepted@example.com", status: "accepted"));
        _factory.InvitationRepository.Seed(MakeInvitation(OrgA, "expired@example.com",  status: "expired"));

        var resp = await _client.GetAsync($"/v1/invitations?organization_id={OrgAStr}&status=pending");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);
        data.GetArrayLength().Should().Be(1);
        data[0].GetProperty("status").GetString().Should().Be("pending");
        data[0].GetProperty("email").GetString().Should().Be("pending@example.com");
    }

    // ── 5. Invalid status returns 400 ─────────────────────────────────────────

    [Fact]
    public async Task Returns400_WhenStatusIsInvalid()
    {
        var resp = await _client.GetAsync(
            $"/v1/invitations?organization_id={OrgAStr}&status=supersecret");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("INVALID_STATUS");
    }

    // ── 6. Missing organization_id returns 400 ────────────────────────────────

    [Fact]
    public async Task Returns400_WhenOrganizationIdIsMissing()
    {
        var resp = await _client.GetAsync("/v1/invitations");

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("MISSING_ORG");
    }

    // ── 7. Response never includes token_hash ─────────────────────────────────

    [Fact]
    public async Task Response_NeverContains_TokenHash()
    {
        _factory.InvitationRepository.Seed(MakeInvitation(OrgA, "secret@example.com"));

        var resp = await _client.GetAsync($"/v1/invitations?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain("token_hash",
            because: "token_hash must never be returned in any API response");
    }

    // ── 8. meta.organization_id matches requested org ─────────────────────────

    [Fact]
    public async Task Meta_OrganizationId_MatchesRequestedOrg()
    {
        var resp = await _client.GetAsync($"/v1/invitations?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var meta = await ParseMeta(resp);
        meta.GetProperty("organization_id").GetString().Should().Be(OrgAStr);
    }

    // ── 9. Returned fields are correct for a pending invitation ───────────────

    [Fact]
    public async Task ReturnedInvitation_HasCorrectFields()
    {
        var inv = MakeInvitation(OrgA, "carol@example.com", "manager", "pending");
        _factory.InvitationRepository.Seed(inv);

        var resp = await _client.GetAsync($"/v1/invitations?organization_id={OrgAStr}");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ParseDataArray(resp);
        data.GetArrayLength().Should().Be(1);

        var item = data[0];
        item.GetProperty("id").GetString().Should().Be(inv.Id.ToString());
        item.GetProperty("email").GetString().Should().Be("carol@example.com");
        item.GetProperty("role").GetString().Should().Be("manager");
        item.GetProperty("status").GetString().Should().Be("pending");
        item.TryGetProperty("expires_at",  out _).Should().BeTrue();
        item.TryGetProperty("created_at",  out _).Should().BeTrue();
        item.TryGetProperty("accepted_at", out _).Should().BeFalse("null fields are omitted");
        item.TryGetProperty("revoked_at",  out _).Should().BeFalse("null fields are omitted");
        item.TryGetProperty("token_hash",  out _).Should().BeFalse("token_hash is never returned");
    }
}
