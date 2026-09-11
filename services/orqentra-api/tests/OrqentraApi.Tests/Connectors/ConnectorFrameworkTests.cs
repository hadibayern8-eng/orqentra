using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase A — generic connector execution contracts.
///
/// These prove the abstraction is REAL rather than a dead interface: that the Odoo adapter declares
/// only what Odoo implements, that resolution is deterministic and fails explicitly, and that every
/// operation genuinely reaches the existing Odoo service with the tenant intact.
///
/// Delegation is asserted against recording test doubles rather than a real database on purpose:
/// nothing here depends on RLS, row counts, RETURNING semantics or concurrency — it depends only on
/// "was the underlying service called with the right arguments, and was its result projected
/// faithfully". A real-PostgreSQL test would be slower and would prove nothing extra. The behaviour
/// that DOES depend on the database is already covered by the existing Odoo suites, which this
/// phase leaves untouched.
/// </summary>
public sealed class ConnectorFrameworkTests
{
    private const string OrgA = "00000000-0000-0000-0000-000000000001";

    /// <summary>
    /// Phase C1 made Odoo execution instance-addressed, so every adapter call needs an explicit
    /// connector id. This is the id RecordingOdooConnectorService models as the tenant's connector.
    /// </summary>
    private static readonly Guid AdapterConnectorId = new("a1b2c3d4-e5f6-7890-abcd-ef1234567890");

    // ── 1. Capabilities are honest ────────────────────────────────────────────────────────────

    [Fact]
    public void OdooAdapter_DeclaresOnlyCapabilitiesOdooActuallyImplements()
    {
        var adapter = BuildAdapter();

        adapter.Descriptor.SourceSystem.Should().Be("odoo");
        adapter.Descriptor.ConnectorType.Should().Be("erp");

        adapter.Descriptor.Supports(ConnectorCapabilities.TestConnection).Should().BeTrue();
        adapter.Descriptor.Supports(ConnectorCapabilities.Discovery).Should().BeTrue();
        adapter.Descriptor.Supports(ConnectorCapabilities.Sync).Should().BeTrue();
        adapter.Descriptor.Supports(ConnectorCapabilities.IncrementalSync).Should().BeTrue();
        adapter.Descriptor.Supports(ConnectorCapabilities.Backfill).Should().BeTrue();
        adapter.Descriptor.Supports(ConnectorCapabilities.Polling).Should().BeTrue();

        // Odoo has no webhook receiver and no streaming transport here. Declaring either would be
        // a claim the implementation cannot honour.
        adapter.Descriptor.Supports(ConnectorCapabilities.Webhook).Should().BeFalse();
        adapter.Descriptor.Supports(ConnectorCapabilities.GrpcStreaming).Should().BeFalse();
    }

    [Fact]
    public void UndeclaredCapability_ThrowsExplicitly_RatherThanReturningEmptySuccess()
    {
        var adapter = new CapabilityStarvedAdapter();

        var act = () => adapter.SyncAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId), new ConnectorSyncRequest());

        act.Should().ThrowAsync<ConnectorOperationNotSupportedException>();
    }

    [Fact]
    public void DeclaredButUnimplementedCapability_FailsLoudly_AsAWiringError()
    {
        // Declares Backfill but never overrides BackfillCoreAsync — the drift the base class exists
        // to make impossible to ship silently.
        var adapter = new DeclaresBackfillButDoesNotImplementItAdapter();

        var act = async () => await adapter.BackfillAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId), new ConnectorBackfillRequest());

        act.Should().ThrowAsync<ConnectorOperationNotSupportedException>()
            .WithMessage("*declares the Backfill capability but does not implement it*");
    }

    // ── 2/3/4. Resolution ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Resolver_ReturnsOdooAdapter_ForTheCanonicalPersistedIdentity()
    {
        var adapter = BuildAdapter();
        var resolver = new ConnectorAdapterResolver([adapter]);

        resolver.Resolve("odoo").Should().BeSameAs(adapter);

        // And via the persisted record, which is how real callers will reach it.
        var record = new ConnectorRecord { OrganizationId = OrgA, SourceSystem = "odoo" };
        resolver.ResolveFor(record).Should().BeSameAs(adapter);
    }

    [Theory]
    [InlineData("sap")]
    [InlineData("")]
    [InlineData("  ")]
    // Exact ordinal matching: these are NOT silently coerced to "odoo". A looser match would
    // resolve an adapter for a record that OdooConnectorService/OdooBackfillService/
    // OdooSchedulerService would then fail to find, since all three use == "odoo".
    [InlineData("Odoo")]
    [InlineData("ODOO")]
    [InlineData("odoo ")]
    public void Resolver_FailsExplicitly_ForAnythingThatIsNotTheExactIdentity(string sourceSystem)
    {
        var resolver = new ConnectorAdapterResolver([BuildAdapter()]);

        var act = () => resolver.Resolve(sourceSystem);

        act.Should().Throw<ConnectorAdapterNotFoundException>();
        resolver.TryResolve(sourceSystem, out var adapter).Should().BeFalse();
        adapter.Should().BeNull();
    }

    [Fact]
    public void Resolver_NeverFallsBackToADefaultAdapter()
    {
        var resolver = new ConnectorAdapterResolver([BuildAdapter()]);

        // Exactly one adapter is registered, so a naive implementation might "helpfully" return it.
        var act = () => resolver.Resolve("some_other_erp");

        act.Should().Throw<ConnectorAdapterNotFoundException>();
    }

    [Fact]
    public void DuplicateAdapterIdentities_FailDeterministically()
    {
        var act = () => new ConnectorAdapterResolver([BuildAdapter(), BuildAdapter()]);

        act.Should().Throw<ConnectorAdapterRegistrationException>()
            .WithMessage("*claim source system 'odoo'*");
    }

    [Fact]
    public void AdapterWithEmptyIdentity_IsRejectedAtRegistration()
    {
        var act = () => new ConnectorAdapterResolver([new EmptyIdentityAdapter()]);

        act.Should().Throw<ConnectorAdapterRegistrationException>()
            .WithMessage("*empty SourceSystem*");
    }

    [Fact]
    public void Registry_ExposesDescriptors_AndHoldsNoTenantState()
    {
        var resolver = new ConnectorAdapterResolver([BuildAdapter()]);

        resolver.RegisteredAdapters.Should().ContainSingle()
            .Which.SourceSystem.Should().Be("odoo");

        // Nothing on the registry surface is tenant-shaped: the organization only ever arrives
        // per-call in a ConnectorExecutionContext.
        typeof(IConnectorAdapterResolver).GetProperties()
            .Should().NotContain(p => p.Name.Contains("Organization", StringComparison.OrdinalIgnoreCase));
    }

    // ── 6. Tenant context ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ExecutionContext_FailsClosed_WithoutAnOrganization(string? organizationId)
    {
        var act = () => ConnectorExecutionContext.ForOrganization(organizationId!);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task OrganizationContext_FlowsIntoEveryDelegatedOperation()
    {
        var odoo = new RecordingOdooConnectorService();
        var discovery = new RecordingOdooDiscoveryService();
        var backfill = new RecordingOdooBackfillService();
        // Test-connection is live on the generic orchestrator, so the tenant is proven where it
        // now travels — into the connection tester — rather than against a service the adapter no
        // longer calls for this operation.
        var rig = TestConnectionWiring.Build(OrgA, AdapterConnectorId);
        var adapter = new OdooConnectorAdapter(odoo, discovery, backfill, rig.Orchestrator);
        var context = ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId);

        await adapter.TestConnectionAsync(context);
        await adapter.DiscoverAsync(context);
        await adapter.SyncAsync(context, new ConnectorSyncRequest());
        await adapter.BackfillAsync(context, new ConnectorBackfillRequest());
        await adapter.GetHealthAsync(context);

        rig.Tester.Organizations.Should().Equal(OrgA);
        odoo.SyncCalls.Should().ContainSingle().Which.OrgId.Should().Be(OrgA);
        odoo.GetConnectorOrgs.Should().Equal(OrgA);
        discovery.RunDiscoveryOrgs.Should().Equal(OrgA);
        backfill.Calls.Should().ContainSingle().Which.OrgId.Should().Be(OrgA);
    }

    [Fact]
    public async Task ActorUserId_IsPassedThroughForAuditableOperations()
    {
        var backfill = new RecordingOdooBackfillService();
        var adapter = new OdooConnectorAdapter(
            new RecordingOdooConnectorService(), new RecordingOdooDiscoveryService(), backfill,
            TestConnectionWiring.Unused());

        var context = ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId, actorUserId: "user-123");
        await adapter.BackfillAsync(context, new ConnectorBackfillRequest());

        backfill.Calls.Should().ContainSingle().Which.ActorUserId.Should().Be("user-123");
    }

    // ── 7–11. Delegation and faithful projection ──────────────────────────────────────────────

    [Fact]
    public async Task TestConnection_ProjectsASuccessfulSourceTest()
    {
        var rig = TestConnectionWiring.Build(OrgA, AdapterConnectorId);
        var adapter = BuildAdapter(testConnection: rig.Orchestrator);

        var outcome = await adapter.TestConnectionAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId));

        outcome.Operation.Should().Be(ConnectorOperation.TestConnection);
        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.SourceVersion.Should().Be("17.0");
        outcome.Message.Should().Be("Connection successful");
        outcome.Warnings.Should().BeEmpty();
    }

    /// <summary>
    /// MOCK MODE IS NOW AN ADAPTER-LEVEL COMPATIBILITY TRANSLATION, NOT A SOURCE RESULT.
    ///
    /// The generic layer blocks an unconfigured connector, invokes no tester and certifies nothing.
    /// Odoo's long-standing local-development mock success is reconstructed HERE, in Odoo's own
    /// mapper, so the wire behaviour is unchanged and a future connector inherits nothing.
    /// </summary>
    [Fact]
    public async Task TestConnection_UnconfiguredConnector_StillAnswersWithTheOdooMockSuccess()
    {
        // revision 0 with no legacy snapshot is UnconfiguredGeneric.
        var rig = TestConnectionWiring.Build(OrgA, AdapterConnectorId, revision: 0L, verified: null);
        var adapter = BuildAdapter(testConnection: rig.Orchestrator);

        var outcome = await adapter.TestConnectionAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId));

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.Message.Should().Contain("LOCAL DEV MOCK");
        outcome.Warnings.Should().ContainSingle().Which.Should().Contain("mock mode");
        rig.Tester.Invocations.Should().Be(0, "an unconfigured connector never contacts the source");
    }

    [Fact]
    public async Task TestConnection_FailureIsProjectedAsFailure()
    {
        var rig = TestConnectionWiring.Build(
            OrgA, AdapterConnectorId,
            tester: new TestConnectionWiring.FakeTester
            {
                Succeeds = false, Message = "Authentication failed",
            });

        var outcome = await BuildAdapter(testConnection: rig.Orchestrator).TestConnectionAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId));

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Discovery_DelegatesAndFlattensDomainsIntoGenericEntities()
    {
        var adapter = BuildAdapter();

        var outcome = await adapter.DiscoverAsync(ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId));

        outcome.Operation.Should().Be(ConnectorOperation.Discovery);
        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.SourceVersion.Should().Be("17.0");

        outcome.Entities.Should().HaveCount(2);
        outcome.EntitiesDiscovered.Should().Be(2);
        outcome.EntitiesRecommendedForSync.Should().Be(1);

        var saleOrder = outcome.Entities.Single(e => e.Name == "sale.order");
        saleOrder.Group.Should().Be("sales");              // Odoo's domain, kept as generic grouping
        saleOrder.RecommendedForSync.Should().BeTrue();
        saleOrder.Accessible.Should().BeTrue();
        saleOrder.FieldCount.Should().Be(3);
    }

    [Fact]
    public async Task Sync_DelegatesWithTriggerAndProjectsCounts()
    {
        var odoo = new RecordingOdooConnectorService();
        var adapter = BuildAdapter(odoo);

        var outcome = await adapter.SyncAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId),
            new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Scheduled });

        // THE CLOSED ENUM REACHES THE SERVICE, NOT A STRING. The adapter used to convert
        // Scheduled to the text "scheduled" before calling the service, which meant sync history's
        // trigger column was ultimately fed by a string a caller could have spelled anything.
        odoo.SyncCalls.Should().ContainSingle().Which.Trigger
            .Should().Be(ConnectorSyncTrigger.Scheduled);

        outcome.Operation.Should().Be(ConnectorOperation.Sync);
        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.RecordsFetched.Should().Be(10);
        outcome.EventsPublished.Should().Be(7);
        outcome.DuplicatesSkipped.Should().Be(2);
        outcome.FailedRecords.Should().Be(1);
        outcome.RunId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Sync_DefaultTriggerIsManual()
    {
        var odoo = new RecordingOdooConnectorService();

        await BuildAdapter(odoo).SyncAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId), new ConnectorSyncRequest());

        odoo.SyncCalls.Should().ContainSingle().Which.Trigger
            .Should().Be(ConnectorSyncTrigger.Manual);
    }

    [Theory]
    [InlineData("success", ConnectorOperationStatus.Succeeded)]
    [InlineData("partial_success", ConnectorOperationStatus.PartiallySucceeded)]
    [InlineData("failed", ConnectorOperationStatus.Failed)]
    [InlineData("skipped", ConnectorOperationStatus.Skipped)]
    // An Odoo status this layer has not been taught must never read as success.
    [InlineData("some_future_status", ConnectorOperationStatus.Failed)]
    public async Task SyncStatusVocabulary_IsProjectedFailClosed(string odooStatus, ConnectorOperationStatus expected)
    {
        var odoo = new RecordingOdooConnectorService { SyncStatus = odooStatus };

        var outcome = await BuildAdapter(odoo).SyncAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId), new ConnectorSyncRequest());

        outcome.Status.Should().Be(expected);
    }

    [Theory]
    [InlineData(ConnectorBackfillMode.RebuildMissing, "rebuild_missing_events")]
    [InlineData(ConnectorBackfillMode.ForceRepublish, "force_republish")]
    [InlineData(ConnectorBackfillMode.ResetSyncState, "reset_sync_state")]
    public async Task Backfill_TranslatesGenericModeToTheOdooVocabulary(
        ConnectorBackfillMode mode, string expectedOdooMode)
    {
        var backfill = new RecordingOdooBackfillService();
        var adapter = BuildAdapter(backfillService: backfill);

        await adapter.BackfillAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId),
            new ConnectorBackfillRequest { Mode = mode, ConfirmForceRepublish = true });

        backfill.Calls.Should().ContainSingle().Which.Request.Mode
            .Should().Be(OdooBackfillModes.FromWire(expectedOdooMode));
    }

    [Fact]
    public async Task Backfill_PassesScopeSafetyFlagsAndProjectsTotals()
    {
        var backfill = new RecordingOdooBackfillService();
        var adapter = BuildAdapter(backfillService: backfill);

        var outcome = await adapter.BackfillAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId),
            new ConnectorBackfillRequest
            {
                Mode = ConnectorBackfillMode.RebuildMissing,
                Entities = ["sale.order", "account.move"],
                From = new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero),
                To = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
                DryRun = true,
            });

        var call = backfill.Calls.Should().ContainSingle().Subject;
        call.Request.Entities.Should().Equal("sale.order", "account.move");
        call.Request.From.Should().Be(DateTimeOffset.Parse("2026-01-15"));
        call.Request.To.Should().Be(DateTimeOffset.Parse("2026-06-01"));
        call.Request.DryRun.Should().BeTrue();

        outcome.Operation.Should().Be(ConnectorOperation.Backfill);
        outcome.Mode.Should().Be(ConnectorBackfillMode.RebuildMissing);
        outcome.DryRun.Should().BeTrue();
        outcome.RecordsScanned.Should().Be(20);
        outcome.EventsMissing.Should().Be(5);
        outcome.EventsPublished.Should().Be(4);
        outcome.EventsAlreadyPresent.Should().Be(15);
        outcome.FailedRecords.Should().Be(1);
        outcome.Warnings.Should().Contain("fallback to sale.order");
    }

    [Fact]
    public async Task ConfirmForceRepublish_IsNotSilentlyDroppedInTranslation()
    {
        var backfill = new RecordingOdooBackfillService();

        await BuildAdapter(backfillService: backfill).BackfillAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId),
            new ConnectorBackfillRequest
            {
                Mode = ConnectorBackfillMode.ForceRepublish,
                ConfirmForceRepublish = true,
            });

        backfill.Calls.Should().ContainSingle()
            .Which.Request.ConfirmForceRepublish.Should().BeTrue();
    }

    [Fact]
    public async Task Health_DelegatesAndProjectsConnectorHealth()
    {
        var odoo = new RecordingOdooConnectorService();
        var adapter = BuildAdapter(odoo);

        var snapshot = await adapter.GetHealthAsync(ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId));

        snapshot.Operation.Should().Be(ConnectorOperation.Health);
        snapshot.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        snapshot.HealthStatus.Should().Be("degraded");
        snapshot.ConsecutiveFailures.Should().Be(4);
        snapshot.EventsIngestedToday.Should().Be(42);
        snapshot.LastErrorMessage.Should().Be("upstream timeout");
        snapshot.LastSuccessfulSyncAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Health_ForATenantWithNoConnector_SignalsNotFound()
    {
        var odoo = new RecordingOdooConnectorService { Connector = null };

        var act = async () => await BuildAdapter(odoo).GetHealthAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, connectorId: AdapterConnectorId));

        // Same signal the Odoo services already raise, so existing 404 translation keeps working.
        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── helpers and doubles ───────────────────────────────────────────────────────────────────

    private static OdooConnectorAdapter BuildAdapter(
        RecordingOdooConnectorService? odooService = null,
        RecordingOdooDiscoveryService? discoveryService = null,
        RecordingOdooBackfillService? backfillService = null,
        IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>? testConnection = null)
        => new(
            odooService ?? new RecordingOdooConnectorService(),
            discoveryService ?? new RecordingOdooDiscoveryService(),
            backfillService ?? new RecordingOdooBackfillService(),
            testConnection ?? TestConnectionWiring.Unused());

    private sealed class CapabilityStarvedAdapter : ConnectorAdapterBase
    {
        public override ConnectorAdapterDescriptor Descriptor { get; } = new()
        {
            SourceSystem = "capability_starved",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.TestConnection,
        };
    }

    private sealed class DeclaresBackfillButDoesNotImplementItAdapter : ConnectorAdapterBase
    {
        public override ConnectorAdapterDescriptor Descriptor { get; } = new()
        {
            SourceSystem = "declares_too_much",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.Backfill,
        };
    }

    private sealed class EmptyIdentityAdapter : ConnectorAdapterBase
    {
        public override ConnectorAdapterDescriptor Descriptor { get; } = new()
        {
            SourceSystem = "   ",
            ConnectorType = "erp",
            Capabilities = ConnectorCapabilities.None,
        };
    }
}
