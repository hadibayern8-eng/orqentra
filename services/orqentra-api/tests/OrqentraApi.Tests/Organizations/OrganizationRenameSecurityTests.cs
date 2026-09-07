using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Organizations;

namespace OrqentraApi.Tests.Organizations;

/// <summary>
/// Security tests for PATCH /v1/organizations/me once login resolves a tenant by COMPANY NAME.
///
/// The threat these cover is not "an admin typed the wrong name". It is that the rename became a
/// cross-tenant weapon: two ACTIVE organizations whose names normalize alike are ambiguous, IAM
/// refuses an ambiguous name, and BOTH companies lose login. So the endpoint has to refuse both
/// the unprivileged caller and the colliding name.
/// </summary>
public sealed class OrganizationRenameSecurityTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>, IDisposable
{
    private static readonly Guid DevOrgId = InMemoryOrganizationRepository.DevOrgId;
    private static readonly Guid OtherOrgId =
        Guid.Parse("00000000-0000-0000-0000-0000000000ff");

    public void Dispose() => factory.OrganizationRepository.Reset();

    private HttpClient AsRole(string role) =>
        factory.CreateClientForOrg(DevOrgId.ToString(), role);

    /// <summary>A second ACTIVE organization, the one a hostile rename would target.</summary>
    private void SeedOtherOrg(string name) =>
        factory.OrganizationRepository.Seed(new OrganizationRecord(
            Id: OtherOrgId, Name: name, Slug: "org-other-ff", Timezone: "UTC", Region: "eu-west"));

    // Only an organization admin may rename.

    [Theory]
    [InlineData("employee")]
    [InlineData("analyst")]
    [InlineData("manager")]
    [InlineData("executive")]
    public async Task Rename_IsForbidden_ForEveryNonAdminRole(string role)
    {
        var resp = await AsRole(role).PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Renamed By Non Admin" });

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            because: "a tenant " + role + " must not be able to move the organization login key");

        // The refusal must be real, not merely a status code: the stored name is unchanged.
        var after = await factory.OrganizationRepository.GetByIdAsync(DevOrgId);
        after!.Name.Should().Be("Integration Test Org");
    }

    [Fact]
    public async Task Rename_IsForbidden_WhenTheTokenCarriesNoRoleClaim()
    {
        var client = factory.CreateClientWithToken(
            ApiWebApplicationFactory.MintToken(DevOrgId.ToString(), includeRole: false));

        var resp = await client.PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "No Role Claim" });

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Rename_IsAllowed_ForAnAdmin()
    {
        var resp = await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Legitimately Renamed" });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // A colliding name is refused.

    [Fact]
    public async Task Rename_Returns409_WhenAnotherActiveOrgHoldsTheName()
    {
        SeedOtherOrg("Contoso Global");

        var resp = await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Contoso Global" });

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString()
            .Should().Be("ORGANIZATION_NAME_CONFLICT");
    }

    [Theory]
    [InlineData("contoso global")]
    [InlineData("CONTOSO GLOBAL")]
    [InlineData("  Contoso   Global  ")]
    [InlineData("Contoso\tGlobal")]
    public async Task Rename_Returns409_ForNamesThatMerelyNormalizeToATakenName(string attempt)
    {
        // The interesting attack is not the exact string. Casing and spacing are free to vary, and
        // IAM compares normalized keys, so each of these would produce the same ambiguity.
        SeedOtherOrg("Contoso Global");

        var resp = await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = attempt });

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Conflict_DoesNotRevealWhichOrganizationHoldsTheName()
    {
        SeedOtherOrg("Contoso Global");

        var resp = await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Contoso Global" });

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain(OtherOrgId.ToString());
        body.Should().NotContain("org-other-ff");
    }

    // An organization may always restyle its OWN name.

    [Theory]
    [InlineData("INTEGRATION TEST ORG")]
    [InlineData("integration test org")]
    [InlineData("  Integration   Test   Org  ")]
    public async Task Rename_Succeeds_WhenOnlyCaseOrSpacingOfItsOwnNameChanges(string restyled)
    {
        // The collision check excludes the row's own id. Without that exclusion an organization
        // could never fix its own capitalisation, because it would collide with itself.
        var resp = await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = restyled });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("data").GetProperty("name").GetString()
            .Should().Be(restyled, because: "the chosen spelling is stored verbatim");
    }

    // The change is audited.

    [Fact]
    public async Task Successful_rename_writes_an_audit_record_naming_the_changed_field()
    {
        await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Audited Rename" });

        var entry = factory.OrganizationRepository.AuditEntries.Should().ContainSingle().Subject;
        entry.OrganizationId.Should().Be(DevOrgId);
        entry.ChangedFields.Should().Equal("name");
        entry.LoginKeyChanged.Should().BeTrue();
    }

    [Fact]
    public async Task Audit_record_carries_field_keys_but_never_the_name_itself()
    {
        await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Secret Sounding Name" });

        var entry = factory.OrganizationRepository.AuditEntries.Should().ContainSingle().Subject;
        entry.ChangedFields.Should().OnlyContain(f => f == "name" || f == "timezone");
    }

    [Fact]
    public async Task A_case_only_restyle_is_audited_as_NOT_moving_the_login_key()
    {
        await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "INTEGRATION TEST ORG" });

        var entry = factory.OrganizationRepository.AuditEntries.Should().ContainSingle().Subject;
        entry.ChangedFields.Should().Equal("name");
        entry.LoginKeyChanged.Should().BeFalse(
            because: "the stored spelling moved but the key IAM resolves on did not");
    }

    [Fact]
    public async Task A_refused_rename_writes_no_audit_record()
    {
        SeedOtherOrg("Contoso Global");

        await AsRole("admin").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Contoso Global" });

        factory.OrganizationRepository.AuditEntries.Should().BeEmpty();
    }

    [Fact]
    public async Task A_forbidden_rename_writes_no_audit_record()
    {
        await AsRole("employee").PatchAsJsonAsync(
            "/v1/organizations/me", new { name = "Renamed By Non Admin" });

        factory.OrganizationRepository.AuditEntries.Should().BeEmpty();
    }
}
