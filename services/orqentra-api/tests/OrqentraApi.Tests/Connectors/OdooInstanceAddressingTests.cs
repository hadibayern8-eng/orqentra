using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C1 — instance-safe execution addressing.
///
/// THE DEFECT THIS SUITE EXISTS TO PREVENT
/// Three execution paths used to resolve a tenant's connector as
/// <c>ListByOrgAsync(org).FirstOrDefault(c =&gt; c.SourceSystem == "odoo")</c> — by adapter TYPE,
/// arbitrarily taking the first row. For an organization owning "Odoo Lebanon" and "Odoo UAE" that
/// silently operates the wrong instance: wrong credentials, wrong sync state, wrong audit identity.
///
/// The rule these tests pin: <b>source_system selects CODE, connector_id selects DATA.</b>
///
/// Note what RLS can and cannot do here. RLS separates Organization A from Organization B; it has
/// nothing to say about C1 versus C2 INSIDE organization A, because both rows carry the same
/// organization_id and are equally visible. Same-tenant instance isolation is an application
/// property, so it is tested as one.
/// </summary>
public sealed class OdooInstanceAddressingTests
{
    private const string OrgA = "00000000-0000-0000-0000-0000000000a1";
    private const string OrgB = "00000000-0000-0000-0000-0000000000b1";

    private static readonly Guid C1 = new("c1111111-0000-4000-8000-000000000001"); // Odoo Main, org A
    private static readonly Guid C2 = new("c2222222-0000-4000-8000-000000000002"); // Odoo Subsidiary, org A
    private static readonly Guid C3 = new("c3333333-0000-4000-8000-000000000003"); // Odoo, org B
    private static readonly Guid CW = new("c4444444-0000-4000-8000-000000000004"); // WinCC, org A

    /// <summary>
    /// The canonical fixture from the phase brief: two Odoo instances in one organization with
    /// DISTINCT credential references, a third in another tenant, and a non-Odoo instance.
    /// </summary>
    private static InMemoryConnectorRepository BuildFixture()
    {
        var repo = new InMemoryConnectorRepository();
        Seed(repo, C1, OrgA, "odoo", "credential-C1");
        Seed(repo, C2, OrgA, "odoo", "credential-C2");
        Seed(repo, C3, OrgB, "odoo", "credential-C3");
        Seed(repo, CW, OrgA, "wincc", "credential-CW");
        return repo;
    }

    private static void Seed(
        InMemoryConnectorRepository repo, Guid id, string org, string sourceSystem, string credentialLabel)
        => repo.CreateAsync(new ConnectorRecord
        {
            ConnectorId = id,
            OrganizationId = org,
            ConnectorType = sourceSystem == "odoo" ? "erp" : "industrial",
            SourceSystem = sourceSystem,
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{org}/connectors/{credentialLabel}",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Enabled = true,
        }).GetAwaiter().GetResult();

    // ── 1/2. An explicit connector id addresses exactly that instance ─────────────────────────

    [Fact]
    public async Task AddressingC1_ResolvesC1_AndAddressingC2_ResolvesC2()
    {
        var repo = BuildFixture();

        var one = await OdooConnectorInstance.RequireAsync(repo, OrgA, C1);
        var two = await OdooConnectorInstance.RequireAsync(repo, OrgA, C2);

        one.ConnectorId.Should().Be(C1);
        two.ConnectorId.Should().Be(C2);
        one.ConnectorId.Should().NotBe(two.ConnectorId);
    }

    // ── 9/10. Credential references stay per-instance ─────────────────────────────────────────

    [Fact]
    public async Task EachInstanceCarriesItsOwnCredentialReference()
    {
        var repo = BuildFixture();

        var one = await OdooConnectorInstance.RequireAsync(repo, OrgA, C1);
        var two = await OdooConnectorInstance.RequireAsync(repo, OrgA, C2);

        one.CredentialRef.Should().Contain("credential-C1");
        two.CredentialRef.Should().Contain("credential-C2");

        // The property that matters: addressing C2 can never surface C1's credential path.
        one.CredentialRef.Should().NotBe(two.CredentialRef);
        two.CredentialRef.Should().NotContain("credential-C1");
    }

    // ── 18. Cross-tenant instance ids are unreachable ─────────────────────────────────────────

    [Fact]
    public async Task OrganizationA_CannotAddressOrganizationBsConnector()
    {
        var repo = BuildFixture();

        var act = async () => await OdooConnectorInstance.RequireAsync(repo, OrgA, C3);

        // Same signal as a connector that does not exist — existence must not be inferable.
        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task CrossTenantAndNonExistent_AreIndistinguishable()
    {
        var repo = BuildFixture();

        var crossTenant = await Record.ExceptionAsync(
            () => OdooConnectorInstance.RequireAsync(repo, OrgA, C3));
        var nonExistent = await Record.ExceptionAsync(
            () => OdooConnectorInstance.RequireAsync(repo, OrgA, Guid.NewGuid()));

        crossTenant.Should().BeOfType<KeyNotFoundException>();
        nonExistent.Should().BeOfType<KeyNotFoundException>();
        crossTenant!.GetType().Should().Be(nonExistent!.GetType());
    }

    // ── 19. The Odoo path refuses another adapter's instance ──────────────────────────────────

    [Fact]
    public async Task OdooExecution_RefusesANonOdooConnectorInstance()
    {
        var repo = BuildFixture();

        var act = async () => await OdooConnectorInstance.RequireAsync(repo, OrgA, CW);

        // Without this assertion, Odoo logic would read a WinCC connector's config, resolve ITS
        // credential_ref, and write Odoo state keyed to it.
        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*wincc*");
    }

    [Theory]
    [InlineData("Odoo")]
    [InlineData("ODOO")]
    [InlineData("odoo ")]
    public void SourceSystemAssertion_IsOrdinalAndCaseSensitive(string nonCanonical)
    {
        // Phase B's canonical identity rule, enforced at execution time too: no trimming, no case
        // folding. A row carrying a non-canonical value is not silently accepted as Odoo.
        var connector = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(), OrganizationId = OrgA, SourceSystem = nonCanonical,
        };

        var act = () => OdooConnectorInstance.AssertIsOdoo(connector);

        act.Should().Throw<InvalidOperationException>();
    }

    // ── 20/21. Legacy routes: never arbitrary, and single-instance tenants still work ─────────

    [Fact]
    public async Task LegacyResolution_FailsExplicitly_WhenTheOrganizationOwnsSeveralInstances()
    {
        var repo = BuildFixture();   // org A owns C1 AND C2

        var act = async () => await OdooConnectorInstance.ResolveSoleAsync(repo, OrgA);

        // The whole point: an arbitrary pick is never made.
        var ex = (await act.Should().ThrowAsync<AmbiguousConnectorInstanceException>()).Which;
        ex.CandidateConnectorIds.Should().BeEquivalentTo(new[] { C1, C2 });
    }

    [Fact]
    public async Task LegacyResolution_StillWorks_ForATenantWithExactlyOneOdooConnector()
    {
        var repo = BuildFixture();   // org B owns only C3

        var sole = await OdooConnectorInstance.ResolveSoleAsync(repo, OrgB);

        sole.ConnectorId.Should().Be(C3,
            "today's single-instance tenants must keep working unchanged");
    }

    [Fact]
    public async Task LegacyResolution_PreservesNotFound_WhenTheOrganizationHasNoOdooConnector()
    {
        var repo = new InMemoryConnectorRepository();
        Seed(repo, CW, OrgA, "wincc", "credential-CW");   // a connector, but not an Odoo one

        var act = async () => await OdooConnectorInstance.ResolveSoleAsync(repo, OrgA);

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Fact]
    public async Task LegacyResolution_IgnoresOtherSourceSystemsWhenCountingCandidates()
    {
        var repo = new InMemoryConnectorRepository();
        Seed(repo, C1, OrgA, "odoo", "credential-C1");
        Seed(repo, CW, OrgA, "wincc", "credential-CW");

        // One Odoo + one WinCC is NOT ambiguous: only Odoo instances are candidates.
        var sole = await OdooConnectorInstance.ResolveSoleAsync(repo, OrgA);

        sole.ConnectorId.Should().Be(C1);
    }

    [Fact]
    public async Task FindAll_ReturnsEveryOdooInstance_AndOnlyThisTenants()
    {
        var repo = BuildFixture();

        var found = await OdooConnectorInstance.FindAllAsync(repo, OrgA);

        found.Select(c => c.ConnectorId).Should().BeEquivalentTo(new[] { C1, C2 });
        found.Should().NotContain(c => c.ConnectorId == C3, "that belongs to another tenant");
        found.Should().NotContain(c => c.ConnectorId == CW, "that is not an Odoo instance");
    }

    // ── 17. Both instances share one adapter implementation ───────────────────────────────────

    [Fact]
    public void BothOdooInstances_ResolveToTheSameAdapterImplementation()
    {
        var resolver = new ConnectorAdapterResolver([
            new OdooConnectorAdapter(
                new RecordingOdooConnectorService(),
                new RecordingOdooDiscoveryService(),
                new RecordingOdooBackfillService(),
                TestConnectionWiring.Unused()),
        ]);

        var repo = BuildFixture();
        var c1 = repo.FindAsync(C1, OrgA).GetAwaiter().GetResult()!;
        var c2 = repo.FindAsync(C2, OrgA).GetAwaiter().GetResult()!;

        // Shared CODE, separate DATA — the phase's governing rule in one assertion pair.
        resolver.ResolveFor(c1).Should().BeSameAs(resolver.ResolveFor(c2));
        c1.CredentialRef.Should().NotBe(c2.CredentialRef);
    }

    // ── 20. Adapter threads ConnectorId through every delegated operation ─────────────────────

    [Fact]
    public async Task Adapter_DelegatesTheAddressedInstance_ForEveryOperation()
    {
        var odoo = new RecordingOdooConnectorService();
        var discovery = new RecordingOdooDiscoveryService();
        var backfill = new RecordingOdooBackfillService();

        // Test-connection now runs through the GENERIC orchestrator, so the addressed instance has
        // to be proven where it actually travels: into the connection tester. A recording Odoo
        // service can no longer observe it, and asserting on one would prove nothing.
        var rig = TestConnectionWiring.Build(OrgA, C2);
        var adapter = new OdooConnectorAdapter(odoo, discovery, backfill, rig.Orchestrator);

        var context = ConnectorExecutionContext.ForOrganization(OrgA, connectorId: C2);

        await adapter.TestConnectionAsync(context);
        await adapter.DiscoverAsync(context);
        await adapter.SyncAsync(context, new ConnectorSyncRequest());
        await adapter.BackfillAsync(context, new ConnectorBackfillRequest());
        await adapter.GetHealthAsync(context);

        // Every single delegated call must carry C2 — not null, and never re-derived from
        // organization + source_system.
        rig.Tester.Connectors.Should().ContainSingle().Which.Should().Be(C2);
        odoo.SyncCalls.Should().ContainSingle().Which.ConnectorId.Should().Be(C2);
        odoo.GetConnectorCalls.Should().ContainSingle().Which.ConnectorId.Should().Be(C2);
        discovery.RunDiscoveryCalls.Should().ContainSingle().Which.ConnectorId.Should().Be(C2);
        backfill.Calls.Should().ContainSingle().Which.ConnectorId.Should().Be(C2);
    }

    [Fact]
    public async Task Adapter_AddressingC1AndC2_DelegatesEachSeparately()
    {
        var odoo = new RecordingOdooConnectorService();
        var adapter = new OdooConnectorAdapter(
            odoo, new RecordingOdooDiscoveryService(), new RecordingOdooBackfillService(),
            TestConnectionWiring.Unused());

        await adapter.SyncAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: C1), new ConnectorSyncRequest());
        await adapter.SyncAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: C2), new ConnectorSyncRequest());

        // Two instances in one organization must produce two distinctly addressed executions —
        // in order, and neither collapsed onto the other.
        odoo.SyncCalls.Select(c => c.ConnectorId).Should().Equal(new[] { C1, C2 });
    }

    // ── DEFECT-REGRESSION GUARD ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Regression_AnInstanceAddressedOperationNeverFallsBackToArbitrarySelection()
    {
        // Behavioural guard for the exact defect: with TWO Odoo connectors present, addressing C2
        // must return C2. If anyone reintroduces FirstOrDefault(SourceSystem == "odoo") into the
        // resolution path, this returns C1 (insertion order) and the test fails.
        var repo = BuildFixture();

        for (var i = 0; i < 5; i++)
        {
            var resolved = await OdooConnectorInstance.RequireAsync(repo, OrgA, C2);
            resolved.ConnectorId.Should().Be(C2, "resolution must be by id, never by position");
            resolved.CredentialRef.Should().Contain("credential-C2");
        }
    }

    [Fact]
    public async Task Regression_AddressingTheSecondInstanceDoesNotReturnTheFirst()
    {
        var repo = BuildFixture();

        var addressed = await OdooConnectorInstance.RequireAsync(repo, OrgA, C2);

        // Stated as its own assertion because "returns C1" is precisely the historical bug.
        addressed.ConnectorId.Should().NotBe(C1);
        addressed.CredentialRef.Should().NotContain("credential-C1");
    }
}
