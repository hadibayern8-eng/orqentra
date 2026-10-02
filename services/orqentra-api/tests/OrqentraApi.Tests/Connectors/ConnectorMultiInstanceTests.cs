using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// MULTI-TENANT **AND** MULTI-CONNECTOR invariant.
///
/// Orqentra organizations hold many connector INSTANCES at once, including several instances of the
/// SAME source system — "Odoo Main" and "Odoo Subsidiary", "WinCC Factory 1" and "WinCC Factory 2",
/// two Slack workspaces. The three identities are distinct and must stay that way:
///
///   connector.id      unique CONNECTOR INSTANCE identity  (what a request is about)
///   organization_id   tenant ownership                    (who may see it)
///   source_system     ADAPTER TYPE / implementation       (which code executes it)
///   credential_ref    that INSTANCE's own credentials
///
/// The failure this suite exists to prevent is treating source_system as an instance identifier —
/// which would make "the organization's Odoo connector" a meaningful phrase. It is not: an
/// organization may have several, each with independent credentials, configuration, state,
/// checkpoints, sync runs, health, discovery, backfill and audit trail.
///
/// The adapter registry is GLOBAL APPLICATION METADATA. Connector instances are TENANT-OWNED
/// RESOURCES. Instance state must never live in the registry.
/// </summary>
public sealed class ConnectorMultiInstanceTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;
    private const string OrgB = "00000000-0000-0000-0000-000000000002";

    private IConnectorRepository Repo()
        => factory.Services.GetRequiredService<IConnectorRepository>();

    /// <summary>
    /// A second adapter TYPE, registered only inside this suite. It proves the framework is
    /// genuinely multi-adapter without adding a second production connector — the implementation
    /// behind it is deliberately absent, since only its identity and capability declaration are
    /// under test here.
    /// </summary>
    private sealed class StubWinCcAdapter : ConnectorAdapterBase
    {
        public override ConnectorAdapterDescriptor Descriptor { get; } = new()
        {
            SourceSystem = "wincc",
            ConnectorType = "industrial",
            Capabilities = ConnectorCapabilities.TestConnection | ConnectorCapabilities.Polling,
        };
    }

    private static IConnectorAdapterResolver MultiAdapterResolver()
        => new ConnectorAdapterResolver([
            new OdooConnectorAdapter(
                new RecordingOdooConnectorService(),
                new RecordingOdooDiscoveryService(),
                new RecordingOdooBackfillService(),
                TestConnectionWiring.Unused()),
            new StubWinCcAdapter(),
        ]);

    private static ConnectorService BuildService(out InMemoryConnectorRepository repo)
    {
        repo = new InMemoryConnectorRepository();
        return new ConnectorService(repo, MultiAdapterResolver(), OrqentraApi.Tests.Secrets.TestVaultConfig.Build(), NullLogger<ConnectorService>.Instance, new OrqentraApi.Tests.Connectors.EventTypeCoverage.InMemoryConnectorDeclarationReplacement(repo));
    }

    private ConnectorRecord SeedInstance(string orgId, string sourceSystem, string label)
    {
        var record = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = orgId,
            ConnectorType = "erp",
            SourceSystem = sourceSystem,
            AuthMethod = "api_key",
            // Each INSTANCE has its own credential reference — never shared by source system.
            CredentialRef = $"vault:secret/orqentra/{orgId}/connectors/{label}",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Version = "17.0",
            Enabled = true,
        };
        Repo().CreateAsync(record).GetAwaiter().GetResult();
        return record;
    }

    // ── 1. Many DIFFERENT source systems in one organization ──────────────────────────────────

    [Fact]
    public async Task OneOrganization_CanRegisterMultipleDifferentSourceSystems()
    {
        var svc = BuildService(out var repo);

        var odoo = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        var wincc = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("wincc", connectorType: "industrial"));

        repo.Count.Should().Be(2);
        odoo.ConnectorId.Should().NotBe(wincc.ConnectorId);

        var all = await svc.ListAsync(OrgA);
        all.Select(c => c.SourceSystem).Should().BeEquivalentTo("odoo", "wincc");
    }

    // ── 2/8. Many instances of the SAME source system ─────────────────────────────────────────

    [Fact]
    public async Task OneOrganization_CanRegisterMultipleInstancesOfTheSameSourceSystem()
    {
        var svc = BuildService(out var repo);

        // "Odoo Main" and "Odoo Subsidiary" — architecturally valid, not a duplicate.
        var main = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        var subsidiary = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));

        repo.Count.Should().Be(2, "source_system is an adapter TYPE, not an instance identifier");
        main.ConnectorId.Should().NotBe(subsidiary.ConnectorId);
        main.OrganizationId.Should().Be(subsidiary.OrganizationId);
        main.SourceSystem.Should().Be(subsidiary.SourceSystem).And.Be("odoo");
    }

    [Fact]
    public async Task NoUniquenessConstraintExists_OnOrganizationPlusSourceSystem()
    {
        var svc = BuildService(out var repo);

        // Four instances, two of them sharing a source system. None of this may be rejected.
        for (var i = 0; i < 3; i++)
            await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("wincc", connectorType: "industrial"));

        repo.Count.Should().Be(4);

        var all = await svc.ListAsync(OrgA);
        all.Count(c => c.SourceSystem == "odoo").Should().Be(3);
        all.Select(c => c.ConnectorId).Distinct().Should().HaveCount(4,
            "every instance carries its own identity");
    }

    [Fact]
    public async Task DifferentOrganizations_MayEachHaveTheirOwnInstancesOfTheSameSourceSystem()
    {
        var svc = BuildService(out var repo);

        await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        await svc.RegisterAsync(OrgB, ConnectorTestData.ValidPollingRequest("odoo"));

        repo.Count.Should().Be(3);
        (await svc.ListAsync(OrgA)).Should().HaveCount(2);
        (await svc.ListAsync(OrgB)).Should().HaveCount(1);
    }

    // ── 3/4. Same adapter, distinct instances ─────────────────────────────────────────────────

    [Fact]
    public void TwoOdooInstances_ResolveToTheSameAdapter_ButRemainDistinctInstances()
    {
        var resolver = MultiAdapterResolver();

        // Two Odoo instances in ONE organization, each with its OWN credential reference.
        var c1 = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(), OrganizationId = OrgA, SourceSystem = "odoo",
            CredentialRef = $"vault:secret/orqentra/{OrgA}/connectors/odoo-main",
        };
        var c2 = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(), OrganizationId = OrgA, SourceSystem = "odoo",
            CredentialRef = $"vault:secret/orqentra/{OrgA}/connectors/odoo-subsidiary",
        };
        var c3 = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(), OrganizationId = OrgA, SourceSystem = "wincc",
            CredentialRef = $"vault:secret/orqentra/{OrgA}/connectors/wincc-factory-1",
        };

        var a1 = resolver.ResolveFor(c1);
        var a2 = resolver.ResolveFor(c2);
        var a3 = resolver.ResolveFor(c3);

        // Shared IMPLEMENTATION...
        a1.Should().BeSameAs(a2, "both instances are served by the same adapter type");
        a3.Should().NotBeSameAs(a1);

        // ...but fully distinct INSTANCE identity and credentials.
        c1.ConnectorId.Should().NotBe(c2.ConnectorId);
        c1.CredentialRef.Should().NotBe(c2.CredentialRef,
            "instances sharing an adapter type must never share credentials");
    }

    // ── 6. The registry holds no tenant/instance state ────────────────────────────────────────

    [Fact]
    public void AdapterRegistry_IsGlobalMetadataOnly_WithNoTenantOrInstanceState()
    {
        var resolver = MultiAdapterResolver();

        resolver.RegisteredIdentities.Should().BeEquivalentTo("odoo", "wincc");

        // Descriptors describe an adapter TYPE. Nothing on them is instance- or tenant-shaped:
        // no connector id, no organization, no credential reference.
        foreach (var descriptor in resolver.RegisteredAdapters)
        {
            var names = descriptor.GetType().GetProperties().Select(p => p.Name).ToList();
            names.Should().NotContain(n => n.Contains("ConnectorId", StringComparison.OrdinalIgnoreCase));
            names.Should().NotContain(n => n.Contains("Organization", StringComparison.OrdinalIgnoreCase));
            names.Should().NotContain(n => n.Contains("Credential", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void ResolvingTheSameAdapterTwice_CarriesNothingBetweenInstances()
    {
        var resolver = MultiAdapterResolver();

        var a1 = resolver.Resolve("odoo");
        var a2 = resolver.Resolve("odoo");

        // The same stateless adapter object serves every instance; per-request tenant/instance
        // identity arrives in ConnectorExecutionContext, never on the adapter itself.
        a1.Should().BeSameAs(a2);
        a1.Descriptor.Should().BeSameAs(a2.Descriptor);
    }

    // ── 5/7. Instance-scoped capability lookup over HTTP ──────────────────────────────────────

    [Fact]
    public async Task EachInstance_IsAddressedByItsOwnConnectorId()
    {
        var main = SeedInstance(OrgA, "odoo", "odoo-main");
        var subsidiary = SeedInstance(OrgA, "odoo", "odoo-subsidiary");
        var client = factory.CreateClientForOrg(OrgA);

        var mainResp = await client.GetAsync($"/v1/connectors/{main.ConnectorId}/capabilities");
        var subResp = await client.GetAsync($"/v1/connectors/{subsidiary.ConnectorId}/capabilities");

        mainResp.StatusCode.Should().Be(HttpStatusCode.OK);
        subResp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Each response is about ITS OWN instance — the connectorId decides, not source_system.
        (await ConnectorIdOf(mainResp)).Should().Be(main.ConnectorId);
        (await ConnectorIdOf(subResp)).Should().Be(subsidiary.ConnectorId);

        // Both are served by the same adapter type, so the capability set is identical.
        (await CapabilitiesOf(mainResp)).Should().BeEquivalentTo(await CapabilitiesOf(subResp));
    }

    [Fact]
    public async Task CapabilityLookupForOneInstance_CannotExposeAnother()
    {
        var main = SeedInstance(OrgA, "odoo", "odoo-main-2");
        var subsidiary = SeedInstance(OrgA, "odoo", "odoo-subsidiary-2");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.GetAsync($"/v1/connectors/{main.ConnectorId}/capabilities");
        var body = await resp.Content.ReadAsStringAsync();

        body.Should().NotContain(subsidiary.ConnectorId.ToString(),
            "a capability response must describe exactly one connector instance");
        body.Should().NotContain("vault:", "no instance's credential reference is ever returned");
    }

    [Fact]
    public async Task CrossTenantInstanceIds_RemainInaccessible_EvenWithTheSameSourceSystem()
    {
        var orgAInstance = SeedInstance(OrgA, "odoo", "odoo-org-a");
        SeedInstance(OrgB, "odoo", "odoo-org-b");

        var clientB = factory.CreateClientForOrg(OrgB);

        // Org B also owns an odoo connector — sharing a source system grants no access to org A's.
        var resp = await clientB.GetAsync($"/v1/connectors/{orgAInstance.ConnectorId}/capabilities");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "ownership is decided by the connector INSTANCE, never by source system");
    }

    [Fact]
    public async Task ListReturnsEveryInstance_IncludingRepeatsOfOneSourceSystem()
    {
        var org = Guid.NewGuid().ToString();
        SeedInstance(org, "odoo", "multi-1");
        SeedInstance(org, "odoo", "multi-2");
        SeedInstance(org, "odoo", "multi-3");

        var client = factory.CreateClientForOrg(org);
        var resp = await client.GetAsync("/v1/connectors");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").GetArrayLength().Should().Be(3,
            "no instance may be collapsed or hidden because it shares a source system");
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────

    private static async Task<Guid> ConnectorIdOf(HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();
    }

    private static async Task<List<string?>> CapabilitiesOf(HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("capabilities")
            .EnumerateArray().Select(e => e.GetString()).ToList();
    }
}
