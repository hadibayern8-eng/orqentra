using FluentAssertions;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Secrets;

public sealed class CredentialReferenceTests
{
    private static readonly Guid OrgId       = Guid.Parse("a1a1a1a1-0000-4000-8000-000000000001");
    private static readonly Guid ConnectorId = Guid.Parse("b2b2b2b2-0000-4000-8000-000000000002");

    // ── Create ────────────────────────────────────────────────────────────────

    [Fact]
    public void Create_WithValidEnvironment_ProducesCanonicalString()
    {
        var reference = CredentialReference.Create("development", OrgId, ConnectorId);

        reference.ToString().Should().Be(
            $"vault:secret/orqentra/development/organizations/{OrgId}/connectors/{ConnectorId}");
        reference.Environment.Should().Be("development");
        reference.OrganizationId.Should().Be(OrgId);
        reference.ConnectorId.Should().Be(ConnectorId);
    }

    [Theory]
    [InlineData("development")]
    [InlineData("staging")]
    [InlineData("production")]
    public void Create_AcceptsAllApprovedEnvironments(string environment)
    {
        var act = () => CredentialReference.Create(environment, OrgId, ConnectorId);
        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("prod")]
    [InlineData("Production")]
    [InlineData("dev")]
    [InlineData("")]
    [InlineData(" ")]
    public void Create_RejectsUnapprovedEnvironment(string environment)
    {
        var act = () => CredentialReference.Create(environment, OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void Create_RejectsNullEnvironment()
    {
        var act = () => CredentialReference.Create(null!, OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void Create_VaultPath_OmitsScheme()
    {
        var reference = CredentialReference.Create("staging", OrgId, ConnectorId);
        reference.VaultPath.Should().Be(
            $"orqentra/staging/organizations/{OrgId}/connectors/{ConnectorId}");
        reference.VaultPath.Should().NotContain("vault:");
    }

    // ── Parse: valid round-trip ──────────────────────────────────────────────

    [Fact]
    public void Parse_ValidMatchingReference_Succeeds()
    {
        var raw = $"vault:secret/orqentra/production/organizations/{OrgId}/connectors/{ConnectorId}";

        var reference = CredentialReference.Parse(raw, "production", OrgId, ConnectorId);

        reference.Environment.Should().Be("production");
        reference.OrganizationId.Should().Be(OrgId);
        reference.ConnectorId.Should().Be(ConnectorId);
    }

    [Fact]
    public void Parse_RoundTrips_WithCreate()
    {
        var created = CredentialReference.Create("development", OrgId, ConnectorId);
        var parsed  = CredentialReference.Parse(created.ToString(), "development", OrgId, ConnectorId);

        parsed.ToString().Should().Be(created.ToString());
    }

    // ── Parse: mismatches must fail closed ──────────────────────────────────

    [Fact]
    public void Parse_MismatchedEnvironment_Throws()
    {
        var raw = $"vault:secret/orqentra/staging/organizations/{OrgId}/connectors/{ConnectorId}";

        var act = () => CredentialReference.Parse(raw, "production", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void Parse_MismatchedOrganization_Throws()
    {
        var differentOrg = Guid.NewGuid();
        var raw = $"vault:secret/orqentra/development/organizations/{OrgId}/connectors/{ConnectorId}";

        var act = () => CredentialReference.Parse(raw, "development", differentOrg, ConnectorId);
        act.Should().Throw<CredentialReferenceException>(
            "a stored reference that does not match the connector's real organization must be rejected");
    }

    [Fact]
    public void Parse_MismatchedConnector_Throws()
    {
        var differentConnector = Guid.NewGuid();
        var raw = $"vault:secret/orqentra/development/organizations/{OrgId}/connectors/{ConnectorId}";

        var act = () => CredentialReference.Parse(raw, "development", OrgId, differentConnector);
        act.Should().Throw<CredentialReferenceException>(
            "a stored reference that does not match the connector's real id must be rejected");
    }

    // ── Parse: malformed input ───────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_EmptyOrWhitespace_Throws(string raw)
    {
        var act = () => CredentialReference.Parse(raw, "development", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Theory]
    [InlineData("not-a-reference-at-all")]
    [InlineData("vault:secret/orqentra/development/connectors/missing-org-segment")]
    [InlineData("http://example.com/not-vault")]
    [InlineData("vault:secret/orqentra//organizations//connectors/")]
    public void Parse_MalformedShape_Throws(string raw)
    {
        var act = () => CredentialReference.Parse(raw, "development", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void Parse_NonGuidOrganizationSegment_Throws()
    {
        var raw = $"vault:secret/orqentra/development/organizations/not-a-guid/connectors/{ConnectorId}";
        var act = () => CredentialReference.Parse(raw, "development", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void Parse_NonGuidConnectorSegment_Throws()
    {
        var raw = $"vault:secret/orqentra/development/organizations/{OrgId}/connectors/not-a-guid";
        var act = () => CredentialReference.Parse(raw, "development", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void Parse_UnapprovedEnvironmentInString_Throws_EvenIfExpectedMatchesLiterally()
    {
        // "prod" is not an approved environment even though it superficially looks plausible.
        var raw = $"vault:secret/orqentra/prod/organizations/{OrgId}/connectors/{ConnectorId}";
        var act = () => CredentialReference.Parse(raw, "prod", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    // ── Legacy Odoo reference compatibility (Phase A/B only) ────────────────

    [Fact]
    public void IsLegacyOdooReference_TrueForExactLegacyShape()
    {
        CredentialReference.IsLegacyOdooReference(
            $"vault:secret/orqentra/{OrgId}/connectors/odoo").Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("vault:secret/orqentra/development/organizations/{ORG}/connectors/{CONN}")] // canonical
    [InlineData("vault:secret/orqentra/{ORG}/connectors/sap")]   // different connector literal
    [InlineData("vault:secret/orqentra/{ORG}/connectors/odoo/extra")]
    [InlineData("not-a-reference")]
    public void IsLegacyOdooReference_FalseForNonLegacyShapes(string template)
    {
        var raw = template.Replace("{ORG}", OrgId.ToString()).Replace("{CONN}", ConnectorId.ToString());
        CredentialReference.IsLegacyOdooReference(raw).Should().BeFalse();
    }

    [Fact]
    public void Parse_RejectsLegacyReference_CanonicalStaysStrict()
    {
        // The strict canonical Parse must NOT accept a legacy reference — legacy tolerance is
        // isolated to FromLegacyOdooReference / the resolver, never the canonical path.
        var raw = $"vault:secret/orqentra/{OrgId}/connectors/odoo";
        var act = () => CredentialReference.Parse(raw, "development", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void FromLegacyOdooReference_ValidLegacy_ProducesLegacyFlaggedReference()
    {
        var raw = $"vault:secret/orqentra/{OrgId}/connectors/odoo";

        var reference = CredentialReference.FromLegacyOdooReference(raw, "development", OrgId, ConnectorId);

        reference.IsLegacy.Should().BeTrue();
        reference.Environment.Should().Be("development");
        reference.OrganizationId.Should().Be(OrgId);
        reference.ConnectorId.Should().Be(ConnectorId, "the connector id comes from the trusted record, not the legacy string");
    }

    [Fact]
    public void FromLegacyOdooReference_OrganizationMismatch_Throws()
    {
        var otherOrg = Guid.NewGuid();
        var raw = $"vault:secret/orqentra/{OrgId}/connectors/odoo";

        var act = () => CredentialReference.FromLegacyOdooReference(raw, "development", otherOrg, ConnectorId);
        act.Should().Throw<CredentialReferenceException>(
            "the org encoded in the legacy string must match the expected org — fail closed on mismatch");
    }

    [Fact]
    public void FromLegacyOdooReference_MalformedString_Throws()
    {
        var act = () => CredentialReference.FromLegacyOdooReference(
            $"vault:secret/orqentra/development/organizations/{OrgId}/connectors/{ConnectorId}",
            "development", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>("a canonical string is not a legacy string");
    }

    [Fact]
    public void FromLegacyOdooReference_UnapprovedEnvironment_Throws()
    {
        var raw = $"vault:secret/orqentra/{OrgId}/connectors/odoo";
        var act = () => CredentialReference.FromLegacyOdooReference(raw, "prod", OrgId, ConnectorId);
        act.Should().Throw<CredentialReferenceException>();
    }

    [Fact]
    public void Create_ProducesNonLegacyReference()
    {
        CredentialReference.Create("development", OrgId, ConnectorId).IsLegacy.Should().BeFalse();
    }

    // ── Exception messages never contain anything secret-shaped ─────────────

    [Fact]
    public void CredentialReferenceException_NeverDerivesFromNarrowExceptionTypes()
    {
        // Must not be silently convertible into a client/degraded result by existing
        // narrow catch blocks elsewhere in the API (mirrors AuditLogWriteException's design).
        typeof(CredentialReferenceException).Should().BeDerivedFrom<Exception>();
        typeof(CredentialReferenceException).Should().NotBeAssignableTo<KeyNotFoundException>();
        typeof(CredentialReferenceException).Should().NotBeAssignableTo<ArgumentException>();
        typeof(CredentialReferenceException).Should().NotBeAssignableTo<InvalidOperationException>();
    }
}
