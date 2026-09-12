using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S1 — two production adapters side by side.
///
/// Proves the registries hold both under exact identities, that a duplicate identity still fails
/// loudly, and that Business Central connectors are INVISIBLE to every Odoo-scoped path: legacy
/// sole-instance resolution, adoption and activation.
/// </summary>
public sealed class BusinessCentralMultiAdapterTests
{
    private const string OrgX = "0bc30000-0000-4000-8000-0000000000a1";
    private const string OrgY = "0bc30000-0000-4000-8000-0000000000b2";
    private static readonly Guid BusinessCentralId = Guid.Parse("0bc30000-0000-4000-8000-000000000b01");

    private static readonly ConnectorConfigurationActor Actor =
        new("0bc30000-0000-4000-8000-00000000ac70", "bc-s1-multi-adapter");

    // ── Registries ────────────────────────────────────────────────────────────

    [Fact]
    public void TheAdapterRegistry_HoldsOdooAndBusinessCentral_UnderExactIdentities()
    {
        var resolver = Adapters();

        resolver.RegisteredIdentities.Should().Equal("dynamics365_business_central", "odoo");
        resolver.Resolve("odoo").Should().BeOfType<OdooConnectorAdapter>();
        resolver.Resolve(BusinessCentralSourceIdentity.SourceSystem)
            .Should().BeOfType<BusinessCentralConnectorAdapter>();

        foreach (var variant in new[] { "Dynamics365_Business_Central", "dynamics365", "business_central" })
            resolver.Supports(variant).Should().BeFalse($"'{variant}' is not the canonical identity");
    }

    [Fact]
    public void TheProviderRegistry_HoldsBoth_UnderTheSameIdentities()
    {
        var resolver = Providers();

        resolver.RegisteredIdentities.Should().Equal("dynamics365_business_central", "odoo");
        resolver.Resolve(BusinessCentralSourceIdentity.SourceSystem)
            .Should().BeOfType<BusinessCentralConfigurationProvider>();
    }

    [Fact]
    public void ADuplicateBusinessCentralAdapter_FailsLoudly()
    {
        var act = () => new ConnectorAdapterResolver(
            [OdooAdapter(), new BusinessCentralConnectorAdapter(), new BusinessCentralConnectorAdapter()]);

        act.Should().Throw<ConnectorAdapterRegistrationException>()
            .WithMessage("*claim source system 'dynamics365_business_central'*");
    }

    [Fact]
    public void ADuplicateBusinessCentralProvider_FailsLoudly()
    {
        var act = () => new ConnectorConfigurationProviderResolver(
            [new BusinessCentralConfigurationProvider(), new BusinessCentralConfigurationProvider()]);

        act.Should().Throw<ConnectorConfigurationDefinitionException>()
            .WithMessage("*claim source system 'dynamics365_business_central'*");
    }

    // ── Legacy Odoo sole-instance resolution ──────────────────────────────────

    private static async Task<(InMemoryConnectorRepository Repo, ConnectorRecord OdooA,
        ConnectorRecord BcA, ConnectorRecord BcB, ConnectorRecord BcC)> ScenarioAsync()
    {
        var repo = new InMemoryConnectorRepository();
        var odooA = Record(OrgX, Guid.NewGuid(), sourceSystem: "odoo", authMethod: "api_key");
        var bcA = Record(OrgX, Guid.NewGuid());
        var bcB = Record(OrgX, Guid.NewGuid());
        var bcC = Record(OrgY, Guid.NewGuid());

        foreach (var record in new[] { odooA, bcA, bcB, bcC })
            await repo.CreateAsync(record);

        return (repo, odooA, bcA, bcB, bcC);
    }

    [Fact]
    public async Task LegacyOdooResolution_SeesExactlyTheOdooInstance_BesideTwoBusinessCentralConnectors()
    {
        var (repo, odooA, _, _, _) = await ScenarioAsync();

        var candidates = await OdooConnectorInstance.FindAllAsync(repo, OrgX);
        candidates.Select(c => c.ConnectorId).Should().Equal(odooA.ConnectorId);

        var sole = await OdooConnectorInstance.ResolveSoleAsync(repo, OrgX);
        sole.ConnectorId.Should().Be(odooA.ConnectorId,
            "two Business Central connectors must never make the Odoo legacy routes ambiguous");
    }

    [Fact]
    public async Task AnOrganizationWithOnlyBusinessCentral_HasNoOdooInstance_NotAnAmbiguousOne()
    {
        var (repo, _, _, _, _) = await ScenarioAsync();

        var act = () => OdooConnectorInstance.ResolveSoleAsync(repo, OrgY);

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task ABusinessCentralConnectorId_CannotBeOperatedAsAnOdooConnector()
    {
        var (repo, _, bcA, _, _) = await ScenarioAsync();

        var act = () => OdooConnectorInstance.RequireAsync(repo, OrgX, bcA.ConnectorId);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ── Odoo legacy adoption and activation ───────────────────────────────────

    private sealed record AdoptionRig(
        OdooLegacyAdoptionService Service,
        StubConfigurationRepository Store,
        StubConfigurationAudit Audit,
        RecordingOdooConnectorService Odoo,
        StubConfigurationRepository.Row Row);

    private static AdoptionRig BuildAdoption(long revision, long? verified)
    {
        var store = new StubConfigurationRepository();
        var row = new StubConfigurationRepository.Row
        {
            ConnectorId = BusinessCentralId,
            OrganizationId = OrgX,
            SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
            CredentialRef = CanonicalReference(OrgX, BusinessCentralId),
            Revision = revision,
            SchemaVersion = revision > 0 ? BusinessCentralConfigurationProvider.CurrentSchemaVersion : null,
            VerifiedRevision = verified,
            Document = revision > 0 ? StoredDocument() : ConnectorConfigurationDocument.Empty,
        };
        store.Rows.Add(row);

        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var providers = Providers();
        var odoo = new RecordingOdooConnectorService();
        var audit = new StubConfigurationAudit();

        var service = new OdooLegacyAdoptionService(
            store, providers, new OdooExecutionConfigurationResolver(store, providers, cfg),
            odoo, new InMemorySecretStore(), audit, cfg,
            NullLogger<OdooLegacyAdoptionService>.Instance);

        return new AdoptionRig(service, store, audit, odoo, row);
    }

    [Theory]
    [InlineData(0L, null)]
    [InlineData(1L, null)]
    [InlineData(1L, 1L)]
    [InlineData(2L, 1L)]
    public async Task AdoptLegacy_RefusesABusinessCentralConnector_AndMutatesNothing(long revision, long? verified)
    {
        var rig = BuildAdoption(revision, verified);
        var documentBefore = rig.Row.Document;

        var result = await rig.Service.AdoptAsync(
            OrgX, BusinessCentralId, $"\"cfg-1:{revision}\"", Actor);

        result.Status.Should().Be(OdooAdoptionStatus.NotCandidate);
        rig.Store.CombinedWrites.Should().Be(0, "a refused adoption writes no configuration");
        rig.Audit.RequestedCount.Should().Be(0, "it is refused before the audit, like any non-candidate");
        rig.Row.Revision.Should().Be(revision);
        rig.Row.VerifiedRevision.Should().Be(verified);
        rig.Row.Document.Should().BeSameAs(documentBefore);
        rig.Odoo.GetConnectorCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0L, null)]
    [InlineData(1L, null)]
    [InlineData(1L, 1L)]
    [InlineData(2L, 1L)]
    public async Task ActivateLegacy_RefusesABusinessCentralConnector_AndNeverReachesOdoo(long revision, long? verified)
    {
        var rig = BuildAdoption(revision, verified);

        var result = await rig.Service.ActivateAsync(
            OrgX, BusinessCentralId, $"\"cfg-1:{revision}\"", Actor);

        result.Status.Should().Be(OdooActivationStatus.NotCandidate);
        rig.Odoo.GetConnectorCalls.Should().BeEmpty("no Odoo fallback or test is ever invoked for it");
        rig.Odoo.TestConnectionCalls.Should().BeEmpty();
        rig.Audit.RequestedCount.Should().Be(0);
        rig.Row.VerifiedRevision.Should().Be(verified, "activation certifies nothing for a non-candidate");
    }
}
