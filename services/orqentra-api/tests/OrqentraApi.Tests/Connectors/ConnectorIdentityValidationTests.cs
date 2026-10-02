using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase B — canonical connector identity.
///
/// source_system is the runtime dispatch key for adapter resolution, and it is free text in
/// PostgreSQL (no CHECK constraint) and at the DTO layer (only [Required][MinLength(1)]). Phase B
/// closes that at the APPLICATION write boundary instead of with a migration, because registered
/// adapters are extensible application capabilities — a new connector should not require a schema
/// change.
///
/// The rule under test is deliberately strict: an identity that is not an EXACT registered adapter
/// identity is REJECTED, never repaired. Silently trimming or lower-casing would persist a value
/// the caller never sent and — worse — could create a record that OdooConnectorService,
/// OdooBackfillService and OdooSchedulerService could not find, since all three match with
/// SourceSystem == "odoo".
/// </summary>
public sealed class ConnectorIdentityValidationTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;

    /// <summary>
    /// The REAL resolver holding the REAL OdooConnectorAdapter — identity validation is exercised
    /// against the genuine "odoo" descriptor, not a stub that could disagree with it.
    /// </summary>
    private static IConnectorAdapterResolver RealResolver()
        => new ConnectorAdapterResolver([
            new OdooConnectorAdapter(
                new RecordingOdooConnectorService(),
                new RecordingOdooDiscoveryService(),
                new RecordingOdooBackfillService(),
                TestConnectionWiring.Unused()),
        ]);

    private static ConnectorService BuildService(out InMemoryConnectorRepository repo)
    {
        repo = new InMemoryConnectorRepository();
        return new ConnectorService(repo, RealResolver(), OrqentraApi.Tests.Secrets.TestVaultConfig.Build(), NullLogger<ConnectorService>.Instance, new OrqentraApi.Tests.Connectors.EventTypeCoverage.InMemoryConnectorDeclarationReplacement(repo));
    }

    // ── Accepted: the exact canonical identity ────────────────────────────────────────────────

    [Fact]
    public async Task ExactCanonicalIdentity_IsAccepted()
    {
        var svc = BuildService(out var repo);

        var record = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));

        record.SourceSystem.Should().Be("odoo");
        repo.Count.Should().Be(1);
    }

    // ── Rejected: everything that is not exactly that ─────────────────────────────────────────

    [Theory]
    [InlineData("Odoo")]        // case variation
    [InlineData("ODOO")]        // case variation
    [InlineData("odoo ")]       // trailing space
    [InlineData(" odoo")]       // leading space
    [InlineData("unknown")]     // no such adapter
    [InlineData("sap")]         // a real future connector — NOT reserved in advance
    [InlineData("")]            // empty
    [InlineData("   ")]         // whitespace only
    public async Task NonCanonicalIdentity_IsRejected_AndNothingIsPersisted(string sourceSystem)
    {
        var svc = BuildService(out var repo);

        var act = async () =>
            await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest(sourceSystem));

        await act.Should().ThrowAsync<ValidationException>();

        // The critical half: a rejected registration must not leave a row behind.
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task RejectionIsNotSilentRepair_TheValueIsNeverNormalizedIntoAValidOne()
    {
        var svc = BuildService(out var repo);

        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("Odoo")));

        // If validation had trimmed/lower-cased instead of rejecting, a connector would exist here
        // with a source_system the caller never sent.
        repo.Count.Should().Be(0);
        var all = await svc.ListAsync(OrgA);
        all.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidationMessage_NamesSupportedIdentities_AndLeaksNoSecret()
    {
        var svc = BuildService(out _);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("unknown")));

        // Registered identities are application capability metadata — helpful, and not tenant data.
        ex.Message.Should().Contain("odoo");
        ex.Message.Should().Contain("exact");

        // No credential material of any kind, even though the request carried a credential_ref.
        ex.Message.Should().NotContain("vault:");
        ex.Message.Should().NotContainEquivalentOf("api_key");
        ex.Message.Should().NotContainEquivalentOf("password");
        ex.Message.Should().NotContainEquivalentOf("secret");
    }

    [Fact]
    public void ValidationCannotInspectCredentials_TheServiceHasNoSecretStoreAtAll()
    {
        // Structural rather than behavioural: ConnectorService has no ISecretStore dependency, so
        // registration validation provably cannot read a credential — there is nothing to read it
        // with. Stronger than asserting one code path happens not to call Vault today.
        var dependencies = typeof(ConnectorService).GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType.Name)
            .ToList();

        dependencies.Should().NotContain(n => n.Contains("SecretStore", StringComparison.Ordinal));
        dependencies.Should().NotContain(n => n.Contains("Vault", StringComparison.Ordinal));
    }

    // ── Through the public API: correct existing error envelope ───────────────────────────────

    [Fact]
    public async Task Register_ViaApi_Returns422_WithTheEstablishedErrorEnvelope()
    {
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            "/v1/connectors", ConnectorTestData.ValidPollingRequest("Odoo"));

        // ValidationException -> 422 VALIDATION_ERROR is the existing convention
        // (see GlobalExceptionFilter); Phase B introduces no new error style.
        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var errors = doc.RootElement.GetProperty("errors");
        errors.GetArrayLength().Should().BeGreaterThan(0);
        errors[0].GetProperty("code").GetString().Should().Be("VALIDATION_ERROR");

        // The standard envelope is intact.
        doc.RootElement.TryGetProperty("meta", out var meta).Should().BeTrue();
        meta.GetProperty("request_id").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Register_ViaApi_AcceptsTheCanonicalIdentity()
    {
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            "/v1/connectors", ConnectorTestData.ValidPollingRequest("odoo"));

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // ── source_system is immutable — Phase B preserves that ───────────────────────────────────

    [Fact]
    public void UpdateRequest_ExposesNoSourceSystem_SoIdentityCannotBeMutated()
    {
        // Audited and preserved, not introduced: UpdateConnectorRequest has never carried
        // source_system and ConnectorService.UpdateAsync never assigns record.SourceSystem, so a
        // connector's adapter identity is fixed at creation. Phase B deliberately does NOT add the
        // ability to change it — re-pointing a configured connector at a different source system
        // would leave its credential_ref, ues_mapping and accumulated odoo_* sync state describing
        // a system it no longer talks to.
        typeof(OrqentraApi.Connectors.Dto.UpdateConnectorRequest)
            .GetProperties()
            .Should().NotContain(p => p.Name.Contains("SourceSystem", StringComparison.Ordinal));

        typeof(OrqentraApi.Connectors.Dto.RegisterConnectorRequest)
            .GetProperties()
            .Should().Contain(p => p.Name == "SourceSystem",
                "identity is set exactly once, at registration");
    }

    // ── Registry invariants still hold ────────────────────────────────────────────────────────

    [Fact]
    public void Registry_SupportsExactIdentityOnly_AndPerformsNoNormalization()
    {
        var resolver = RealResolver();

        resolver.Supports("odoo").Should().BeTrue();

        foreach (var variant in new[] { "Odoo", "ODOO", "odoo ", " odoo", "", "   ", "sap" })
        {
            resolver.Supports(variant).Should().BeFalse(
                $"'{variant}' must not be normalized into a supported identity");
        }
    }

    [Fact]
    public void Registry_ExposesItsIdentities_WithoutTenantOrCredentialState()
    {
        var resolver = RealResolver();

        resolver.RegisteredIdentities.Should().Equal("odoo");

        // Capability metadata only — nothing organization- or credential-shaped.
        typeof(IConnectorAdapterResolver).GetProperties()
            .Should().NotContain(p =>
                p.Name.Contains("Organization", StringComparison.OrdinalIgnoreCase)
                || p.Name.Contains("Credential", StringComparison.OrdinalIgnoreCase)
                || p.Name.Contains("Secret", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DuplicateIdentities_StillFailDeterministically()
    {
        var act = () => new ConnectorAdapterResolver([
            new OdooConnectorAdapter(new RecordingOdooConnectorService(), new RecordingOdooDiscoveryService(), new RecordingOdooBackfillService(), TestConnectionWiring.Unused()),
            new OdooConnectorAdapter(new RecordingOdooConnectorService(), new RecordingOdooDiscoveryService(), new RecordingOdooBackfillService(), TestConnectionWiring.Unused()),
        ]);

        act.Should().Throw<ConnectorAdapterRegistrationException>();
    }
}
