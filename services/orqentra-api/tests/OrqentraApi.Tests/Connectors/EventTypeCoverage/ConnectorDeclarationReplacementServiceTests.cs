using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Filters;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1c — THE DECLARATION REPLACEMENT GUARD, AS A UNIT.
///
/// <para>
/// The real <see cref="ConnectorDeclarationReplacementService"/>, the real H1a authority and the real plan-source
/// resolver, over doubles that COUNT: the ownership read, the plan observation and the store. A refusal must leave the
/// store untouched (no write, no generation, no history, no audit) and must never touch health. The transaction, CAS,
/// trigger verification and audit rollback are proved on real PostgreSQL by DeclarationReplacementPostgresTests.
/// </para>
/// </summary>
public sealed class ConnectorDeclarationReplacementServiceTests
{
    private const string OrgId = "0b1c0000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("0b1c0000-0000-4000-8000-0000000000c1");
    private const string TestSource = "h1c_test_source";

    private const string ConfigCanary = "CANARY-CONFIG-H1C-NOT-A-VALUE";
    private const string DeclarationCanary = "CANARY-DECLARATION-CATEGORY-H1C";
    private const string BasisCanaryModel = "x_canary_model_h1c";

    // ── covered replacements: the classification handed to the store ─────────────────────────────────────

    [Fact]
    public async Task Widening_IsHandedToTheStore_AsNoAdvance_WithTheAddedTypesOrdinalSorted()
    {
        var rig = Rig.Create(stored: Json("b_type", "a_type"), producible: ["a_type"]);

        var outcome = await rig.ReplaceAsync("a_type", "b_type", "d_type", "c_type");

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.Replaced);
        var command = rig.Store.Commands.Should().ContainSingle().Subject;
        command.ExpectGenerationAdvance.Should().BeFalse("a widening keeps the generation (V042: usable superset)");
        command.Audit.AddedEventTypes.Should().Equal("c_type", "d_type");
        command.Audit.RemovedEventTypes.Should().BeEmpty();
        command.Audit.OldEventTypeCount.Should().Be(2);
        command.Audit.NewEventTypeCount.Should().Be(4);
    }

    [Fact]
    public async Task TheCasToken_IsExactlyTheObservedTextAndGeneration_FromTheOneOwnershipRead()
    {
        var stored = Json("a_type");
        var rig = Rig.Create(stored: stored, producible: ["a_type"], generation: 7);

        await rig.ReplaceAsync("a_type", "b_type");

        var command = rig.Store.Commands.Single();
        command.ObservedDeclarationJson.Should().Be(stored);
        command.ObservedGeneration.Should().Be(7);
        command.OrganizationId.Should().Be(OrgId);
        command.ConnectorId.Should().Be(ConnectorId);
        rig.Ownership.Reads.Should().Be(1, "the observation is one ownership-row read, never re-read");
        rig.Plan.Observations.Should().Be(1, "the current plan is observed once");
    }

    [Fact]
    public async Task ASameSetMetadataChange_IsNoAdvance_WithZeroAddedAndRemoved()
    {
        var rig = Rig.Create(stored: Json("a_type", "b_type"), producible: ["a_type"]);

        await rig.ReplaceAsync(Definition("b_type", category: "other"), Definition("a_type"));

        var command = rig.Store.Commands.Single();
        command.ExpectGenerationAdvance.Should().BeFalse("the same effective set keeps the generation");
        command.Audit.AddedEventTypes.Should().BeEmpty();
        command.Audit.RemovedEventTypes.Should().BeEmpty();
    }

    [Fact]
    public async Task ACoveredNarrowing_AdvancesByOne_WithTheRemovedTypesOrdinalSorted()
    {
        var rig = Rig.Create(stored: Json("z_type", "a_type", "m_type"), producible: ["a_type"]);

        await rig.ReplaceAsync("a_type");

        var command = rig.Store.Commands.Single();
        command.ExpectGenerationAdvance.Should().BeTrue("any removal advances the fence");
        command.Audit.RemovedEventTypes.Should().Equal("m_type", "z_type");
        command.Audit.AddedEventTypes.Should().BeEmpty();
    }

    [Fact]
    public async Task AMixedChange_Advances()
    {
        var rig = Rig.Create(stored: Json("a_type", "b_type"), producible: ["a_type"]);

        await rig.ReplaceAsync("a_type", "c_type");

        var command = rig.Store.Commands.Single();
        command.ExpectGenerationAdvance.Should().BeTrue();
        command.Audit.AddedEventTypes.Should().Equal("c_type");
        command.Audit.RemovedEventTypes.Should().Equal("b_type");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("[]")]
    [InlineData("{\"event_type\":\"a_type\"}")]
    [InlineData("[{\"event_type\":\"a_type\"},{\"category\":\"x\"}]")]
    public async Task ReplacingAnUnusableStoredDeclaration_Advances_AndCountsEverythingAsAdded(string? stored)
    {
        var rig = Rig.Create(stored: stored, producible: ["a_type"]);

        await rig.ReplaceAsync("b_type", "a_type");

        var command = rig.Store.Commands.Single();
        command.ExpectGenerationAdvance.Should().BeTrue("an unusable old declaration is never a superset base");
        command.Audit.OldEventTypeCount.Should().BeNull();
        command.Audit.AddedEventTypes.Should().Equal("a_type", "b_type");
        command.Audit.RemovedEventTypes.Should().BeEmpty();
    }

    [Fact]
    public async Task TheSuppliedFieldsAndTheActor_ReachTheStoreUnchanged()
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type"]);
        var fields = new ConnectorSuppliedFieldUpdate { Version = "9.9.9", PollingIntervalSec = 600 };
        var actor = new ConnectorDeclarationActor("user-1", "req-1");

        await rig.Service.ReplaceAsync(OrgId, ConnectorId, [Definition("a_type")], fields, actor);

        var command = rig.Store.Commands.Single();
        command.OtherFields.Should().BeSameAs(fields);
        command.Audit.Actor.Should().Be(actor);
    }

    [Fact]
    public async Task ThePlanSource_IsGivenThePersistedIdentityAndConfiguration_NeverTheDeclaration()
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type"]);

        await rig.ReplaceAsync("a_type");

        var facts = rig.Plan.LastFacts!;
        facts.OrganizationId.Should().Be(OrgId);
        facts.ConnectorId.Should().Be(ConnectorId);
        facts.SourceSystem.Should().Be(TestSource);
        facts.Configuration.Should().BeSameAs(rig.Ownership.Row!.Configuration);
    }

    // ── refusals: no side effect at all ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnUnderCoveringCandidate_Is409_WithTheMissingTypesOrdinalSorted_AndNothingIsWritten()
    {
        var rig = Rig.Create(stored: Json("a_type", "z_type", "m_type"), producible: ["a_type", "z_type", "m_type"]);

        var act = () => rig.ReplaceAsync("a_type");
        var refusal = (await act.Should().ThrowAsync<ConnectorDeclarationCoverageIncompleteException>()).Which;

        refusal.ErrorCode.Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE");
        refusal.Reason.Should().Be(EventTypeCoverageRefusal.ReasonMissingTypes);
        refusal.Result.MissingEventTypes.Should().Equal("m_type", "z_type");
        refusal.Message.Should().EndWith("Missing event types: m_type, z_type.");
        rig.Store.Commands.Should().BeEmpty("a refused replacement writes nothing, so no generation, history or audit");
    }

    [Fact]
    public async Task AnUndeterminablePlan_RefusesClosed_AndNothingIsWritten()
    {
        var rig = Rig.Create(stored: Json("a_type"),
            plan: ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid));

        var act = () => rig.ReplaceAsync("a_type", "b_type");
        var refusal = (await act.Should().ThrowAsync<ConnectorDeclarationCoverageIncompleteException>()).Which;

        refusal.Reason.Should().Be(EventTypeCoverageRefusal.ReasonCoverageUndeterminable);
        refusal.Result.MissingEventTypes.Should().BeEmpty();
        rig.Store.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task ARefusal_LeaksNoConfigurationDeclarationOrPlanBasis_AndWritesNoHealth()
    {
        var logs = new CapturingLoggerProvider();
        var rig = Rig.Create(stored: Json("a_type", "b_type"), producible: ["a_type", "b_type"],
            basis: $"test:{BasisCanaryModel}", logger: logs.CreateLogger<ConnectorDeclarationReplacementService>(),
            configuration: ConnectorConfigurationDocument.Create(
                [new("endpoint", ConnectorConfigurationValue.FromString(ConfigCanary))]));

        var act = () => rig.ReplaceAsync(Definition("a_type", category: DeclarationCanary));
        var refusal = (await act.Should().ThrowAsync<ConnectorDeclarationCoverageIncompleteException>()).Which;

        var error = MapThroughTheFilter(refusal);
        error.StatusCode.Should().Be(409);
        error.Code.Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE");
        error.Message.Should().Contain("b_type").And.Contain("missing_types");

        var outputs = new[] { refusal.Message, error.Message }.Concat(logs.Messages).ToList();
        foreach (var canary in new[] { ConfigCanary, DeclarationCanary })
            outputs.Should().NotContain(o => o.Contains(canary, StringComparison.Ordinal), "{0} must never leak", canary);
        new[] { refusal.Message, error.Message }.Should().NotContain(o => o.Contains(BasisCanaryModel),
            "the internal observation basis is a log field only, never a response");
        refusal.Message.Should().NotContain("generation").And.NotContain("sha");
        // The service holds no health writer at all — the type cannot reach RecordConfigurationFaultAsync.
        typeof(ConnectorDeclarationReplacementService).GetConstructors().Single().GetParameters()
            .Should().NotContain(p => p.ParameterType == typeof(IConnectorHealthWriter));
    }

    [Fact]
    public async Task ASourceWithNoPlanSource_HasNoPlanToCover_AndReachesTheStore()
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type", "b_type"], sourceSystem: "no_plan_source");

        await rig.ReplaceAsync("a_type");

        rig.Plan.Observations.Should().Be(0);
        rig.Store.Commands.Should().ContainSingle();
    }

    [Fact]
    public async Task AStoreConflict_IsTheExistingConflict409()
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type"]);
        rig.Store.Next = ConnectorDeclarationReplacementOutcome.Conflicted();

        var act = () => rig.ReplaceAsync("a_type", "b_type");
        var conflict = (await act.Should().ThrowAsync<ConnectorDeclarationConflictException>()).Which;

        conflict.Should().BeAssignableTo<InvalidOperationException>();
        var error = MapThroughTheFilter(conflict);
        error.StatusCode.Should().Be(409);
        error.Code.Should().Be("CONFLICT");
        error.Message.Should().NotContain("a_type").And.NotContain("generation");
    }

    [Fact]
    public async Task AMissingOrForeignConnector_Is404_BeforeAnyPlanOrStoreWork()
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type"]);
        rig.Ownership.Row = null;

        var act = () => rig.ReplaceAsync("a_type");

        await act.Should().ThrowAsync<KeyNotFoundException>();
        rig.Plan.Observations.Should().Be(0);
        rig.Store.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task AConnectorDeletedBeforeTheLock_Is404()
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type"]);
        rig.Store.Next = ConnectorDeclarationReplacementOutcome.NotFound();

        var act = () => rig.ReplaceAsync("a_type");

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-1L)]
    public async Task AnImpossibleFenceGeneration_FailsClosed_BeforeAnyWrite(long? generation)
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type"], generation: generation);

        var act = () => rig.ReplaceAsync("a_type", "b_type");

        await act.Should().ThrowAsync<ConnectorDeclarationFenceInvariantException>();
        rig.Plan.Observations.Should().Be(0);
        rig.Store.Commands.Should().BeEmpty();
    }

    [Fact]
    public async Task ADeclarationUnchangedOutcome_IsReturned_NotAnError()
    {
        var rig = Rig.Create(stored: Json("a_type"), producible: ["a_type"]);
        rig.Store.Next = new(ConnectorDeclarationReplacementStatus.DeclarationUnchanged, 3, 3);

        var outcome = await rig.ReplaceAsync("a_type");

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.DeclarationUnchanged);
    }

    // ── the current-plan sources ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Odoo_WithNoSnapshot_IsExactlyTheSaleOrderFallback()
    {
        var source = new OdooCurrentPlanCoverageSource(new InMemoryOdooDiscoveryRepository());

        var observed = await source.ObserveCurrentNormalPlanAsync(Facts(OdooConnectorAdapter.OdooSourceSystem));

        observed.Producible.EventTypes.Should().BeEquivalentTo(
            ["sale_order_cancelled", "sale_order_confirmed", "sale_order_created"]);
        observed.ObservationBasis.Should().Be("odoo:no-snapshot:fallback");
    }

    [Fact]
    public async Task Odoo_WithAFailedSnapshot_FallsBackToSaleOrder()
    {
        var discovery = new InMemoryOdooDiscoveryRepository();
        discovery.SeedSnapshot(Snapshot("failed", "product.product"));
        var source = new OdooCurrentPlanCoverageSource(discovery);

        var observed = await source.ObserveCurrentNormalPlanAsync(Facts(OdooConnectorAdapter.OdooSourceSystem));

        observed.Producible.EventTypes.Should().BeEquivalentTo(
            OdooProducibleEventTypes.ForFrozenPlan(["sale.order"]).Producible.EventTypes);
        observed.ObservationBasis.Should().EndWith(":fallback");
    }

    [Fact]
    public async Task Odoo_WithADiscoveredPlan_IsThatPlansProducibleSet_AndAnUnsupportedModelContributesNothing()
    {
        var discovery = new InMemoryOdooDiscoveryRepository();
        discovery.SeedSnapshot(Snapshot("success", "sale.order", "product.product", BasisCanaryModel));
        var source = new OdooCurrentPlanCoverageSource(discovery);

        var observed = await source.ObserveCurrentNormalPlanAsync(Facts(OdooConnectorAdapter.OdooSourceSystem));

        observed.Producible.EventTypes.Should().BeEquivalentTo(
            OdooProducibleEventTypes.ForFrozenPlan(["sale.order", "product.product"]).Producible.EventTypes);
        observed.ObservationBasis.Should().NotContain(BasisCanaryModel, "the basis names a snapshot id, never a model");
    }

    [Theory]
    [InlineData(null, null, true, true)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    [InlineData(true, true, true, true)]
    public async Task BusinessCentral_IsTheStoredStreamToggles_WithServerDefaults(
        bool? sales, bool? ledger, bool expectSales, bool expectLedger)
    {
        var pairs = new List<KeyValuePair<string, ConnectorConfigurationValue>>();
        if (sales is { } s) pairs.Add(new(Keys.SyncSalesOrders, ConnectorConfigurationValue.FromBoolean(s)));
        if (ledger is { } l) pairs.Add(new(Keys.SyncInventoryLedgerEntries, ConnectorConfigurationValue.FromBoolean(l)));

        var observed = await new BusinessCentralCurrentPlanCoverageSource().ObserveCurrentNormalPlanAsync(
            Facts(BusinessCentralSourceIdentity.SourceSystem, ConnectorConfigurationDocument.Create(pairs)));

        var expected = new List<string>();
        if (expectSales) expected.Add(BusinessCentralEventTypes.SalesOrderUpserted);
        if (expectLedger) expected.Add(BusinessCentralEventTypes.InventoryLedgerEntryUpserted);
        observed.Producible.EventTypes.Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void TheResolver_IsExactAndOrdinal_AndRefusesADuplicateSource()
    {
        var resolver = new ConnectorCurrentPlanCoverageSourceResolver(
            [new OdooCurrentPlanCoverageSource(new InMemoryOdooDiscoveryRepository()), new BusinessCentralCurrentPlanCoverageSource()]);

        resolver.TryResolve(OdooConnectorAdapter.OdooSourceSystem, out var odoo).Should().BeTrue();
        odoo.Should().BeOfType<OdooCurrentPlanCoverageSource>();
        resolver.TryResolve(OdooConnectorAdapter.OdooSourceSystem.ToUpperInvariant(), out _).Should().BeFalse();

        var duplicate = () => new ConnectorCurrentPlanCoverageSourceResolver(
            [new BusinessCentralCurrentPlanCoverageSource(), new BusinessCentralCurrentPlanCoverageSource()]);
        duplicate.Should().Throw<InvalidOperationException>();
    }

    // ── the discovery wire mapping ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheDiscoveryCoverageReport_MapsEveryOutcome_AndOrdersMissingTypesOrdinally()
    {
        var declaration = StrictEventTypeDeclaration.Parse(Json("a_type"));

        ConnectorEventTypeCoverageResponse.From(null).Should().BeNull("no run, no fabricated report");

        Map(declaration, ProducibleEventTypes.Determined(["a_type"]))
            .Should().BeEquivalentTo(new { Status = "covered", MissingEventTypes = Array.Empty<string>() });
        Map(declaration, ProducibleEventTypes.Determined(["a_type", "Z_type", "b_type"]))
            .Should().BeEquivalentTo(new { Status = "incomplete", MissingEventTypes = new[] { "Z_type", "b_type" } },
                o => o.WithStrictOrdering());
        Map(StrictEventTypeDeclaration.Parse("[]"), ProducibleEventTypes.Determined(["a_type"]))
            .Status.Should().Be("declaration_unusable");
        Map(declaration, ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid))
            .Status.Should().Be("undeterminable");

        static ConnectorEventTypeCoverageResponse Map(StrictEventTypeDeclaration d, ProducibleEventTypes p)
            => ConnectorEventTypeCoverageResponse.From(EventTypeCoverageAuthority.Evaluate(d, p))!;
    }

    // ── ConnectorService routing ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task APutWithoutADeclaration_NeverReachesTheGuard()
    {
        var (svc, recorder, created) = await RoutingRigAsync();

        var updated = await svc.UpdateAsync(created.ConnectorId, RoutingOrg, new UpdateConnectorRequest { Version = "2.0.0" });

        updated.Version.Should().Be("2.0.0");
        recorder.Calls.Should().BeEmpty("an omitted declaration keeps the old path: no coverage, no audit");
    }

    [Fact]
    public async Task APutWithADeclaration_GoesThroughTheGuard_WithEverySuppliedFieldAndTheActor()
    {
        var (svc, recorder, created) = await RoutingRigAsync();
        var actor = new ConnectorDeclarationActor("user-9", "req-9");

        await svc.UpdateAsync(created.ConnectorId, RoutingOrg, new UpdateConnectorRequest
        {
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            Version = "3.0.0",
            PollingIntervalSec = 900,
        }, actor);

        var call = recorder.Calls.Should().ContainSingle().Subject;
        call.Org.Should().Be(RoutingOrg);
        call.ConnectorId.Should().Be(created.ConnectorId);
        call.Fields.Version.Should().Be("3.0.0");
        call.Fields.PollingIntervalSec.Should().Be(900);
        call.Fields.AuthMethod.Should().BeNull("an unsupplied field stays unsupplied");
        call.Actor.Should().Be(actor);
    }

    [Fact]
    public async Task The422Validation_RunsFirst_AndARejectedDeclarationNeverReachesTheGuard()
    {
        var (svc, recorder, created) = await RoutingRigAsync();

        var notInCatalog = () => svc.UpdateAsync(created.ConnectorId, RoutingOrg, new UpdateConnectorRequest
        {
            EventTypeDefinitions = [.. CoverageTestSupport.SaleOrderFallbackDefinitions(), Definition("not_in_catalog_h1c")],
        });
        var empty = () => svc.UpdateAsync(created.ConnectorId, RoutingOrg, new UpdateConnectorRequest { EventTypeDefinitions = [] });

        await notInCatalog.Should().ThrowAsync<ValidationException>();
        await empty.Should().ThrowAsync<ValidationException>();
        recorder.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task APutWithADeclaration_ForAnotherTenant_Is404_BeforeTheGuard()
    {
        var (svc, recorder, created) = await RoutingRigAsync();

        var act = () => svc.UpdateAsync(created.ConnectorId, "0b1c0000-0000-4000-8000-0000000000b2",
            new UpdateConnectorRequest { EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions() });

        await act.Should().ThrowAsync<KeyNotFoundException>();
        recorder.Calls.Should().BeEmpty();
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────

    private const string RoutingOrg = "0b1c0000-0000-4000-8000-0000000000b1";

    private static async Task<(ConnectorService Service, RecordingReplacement Recorder, ConnectorRecord Created)> RoutingRigAsync()
    {
        var repo = new InMemoryConnectorRepository();
        var recorder = new RecordingReplacement();
        var svc = new ConnectorService(
            repo,
            new ConnectorAdapterResolver([
                new OdooConnectorAdapter(
                    new RecordingOdooConnectorService(), new RecordingOdooDiscoveryService(),
                    new RecordingOdooBackfillService(), TestConnectionWiring.Unused()),
            ]),
            OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            NullLogger<ConnectorService>.Instance,
            recorder);
        var created = await svc.RegisterAsync(RoutingOrg, ConnectorTestData.ValidPollingRequest());
        return (svc, recorder, created);
    }

    private static (int StatusCode, string Code, string Message) MapThroughTheFilter(Exception exception)
    {
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        { Exception = exception };
        new GlobalExceptionFilter(NullLogger<GlobalExceptionFilter>.Instance).OnException(context);
        var result = (ObjectResult)context.Result!;
        var error = ((ApiResponse<object>)result.Value!).Errors!.Single();
        return (result.StatusCode!.Value, error.Code, error.Message);
    }

    private static string Json(params string[] eventTypes) => CoverageTestSupport.DeclarationJson(eventTypes);

    private static EventTypeDefinition Definition(string eventType, string category = "commercial") => new()
    {
        EventType = eventType, DefaultCategory = category, DefaultSubcategory = "sales", DefaultSeverity = "info",
    };

    private static ConnectorCurrentPlanFacts Facts(string source, ConnectorConfigurationDocument? configuration = null) => new()
    {
        OrganizationId = OrgId,
        ConnectorId = ConnectorId,
        SourceSystem = source,
        Configuration = configuration ?? ConnectorConfigurationDocument.Empty,
    };

    private static OdooDiscoverySnapshot Snapshot(string status, params string[] models) => new()
    {
        SnapshotId = Guid.NewGuid(),
        OrganizationId = OrgId,
        ConnectorId = ConnectorId.ToString(),
        Status = status,
        DiscoveredAt = DateTimeOffset.UtcNow,
        SyncPlan = new OdooSyncPlanResponse
        {
            Domains =
            [
                new OdooDiscoveryDomain
                {
                    Domain = ModelDomain.Sales,
                    Models = models.Select(m => new OdooDiscoveryModelResult
                    {
                        Model = m, Available = true, Accessible = true, SyncEnabledRecommended = true,
                        AvailableFields = ["id", "name", "write_date"],
                    }).ToList(),
                },
            ],
        },
    };

    private sealed class Rig
    {
        public required OwnershipReader Ownership { get; init; }
        public required ScriptedPlanSource Plan { get; init; }
        public required RecordingStore Store { get; init; }
        public required ConnectorDeclarationReplacementService Service { get; init; }

        public static Rig Create(
            string? stored,
            string[]? producible = null,
            ProducibleEventTypes? plan = null,
            long? generation = 1,
            string sourceSystem = TestSource,
            string basis = "test:basis",
            ConnectorConfigurationDocument? configuration = null,
            ILogger<ConnectorDeclarationReplacementService>? logger = null)
        {
            var ownership = new OwnershipReader
            {
                Row = new ConnectorOwnershipRow
                {
                    ConnectorId = ConnectorId,
                    OrganizationId = OrgId,
                    SourceSystem = sourceSystem,
                    CredentialRef = null,
                    Configuration = configuration ?? ConnectorConfigurationDocument.Empty,
                    ConfigurationSchemaVersion = null,
                    ConfigurationRevision = 0,
                    VerifiedConfigurationRevision = null,
                    PendingSecretMutationId = null,
                    PendingSecretMutationStartedAt = null,
                    LegacySnapshot = null,
                    LegacyRuntimeHint = null,
                    GenericRuntimeHint = null,
                    EventTypeDefinitionsJson = stored,
                    EventTypeFenceGeneration = generation,
                },
            };
            var planSource = new ScriptedPlanSource(plan ?? ProducibleEventTypes.Determined(producible ?? []), basis);
            var store = new RecordingStore();
            return new Rig
            {
                Ownership = ownership,
                Plan = planSource,
                Store = store,
                Service = new ConnectorDeclarationReplacementService(
                    ownership, new ConnectorCurrentPlanCoverageSourceResolver([planSource]), store,
                    logger ?? NullLogger<ConnectorDeclarationReplacementService>.Instance),
            };
        }

        public Task<ConnectorDeclarationReplacementOutcome> ReplaceAsync(params string[] eventTypes)
            => ReplaceAsync(eventTypes.Select(t => Definition(t)).ToArray());

        public Task<ConnectorDeclarationReplacementOutcome> ReplaceAsync(params EventTypeDefinition[] candidate)
            => Service.ReplaceAsync(OrgId, ConnectorId, candidate, new ConnectorSuppliedFieldUpdate(),
                new ConnectorDeclarationActor(null, "req-test"));
    }

    private sealed class ScriptedPlanSource(ProducibleEventTypes producible, string basis) : IConnectorCurrentPlanCoverageSource
    {
        public int Observations { get; private set; }
        public ConnectorCurrentPlanFacts? LastFacts { get; private set; }
        public string SourceSystem => TestSource;

        public Task<ConnectorCurrentPlanObservation> ObserveCurrentNormalPlanAsync(
            ConnectorCurrentPlanFacts facts, CancellationToken ct = default)
        {
            Observations++;
            LastFacts = facts;
            return Task.FromResult(new ConnectorCurrentPlanObservation(producible, basis));
        }
    }

    private sealed class RecordingStore : IConnectorDeclarationStore
    {
        public List<ConnectorDeclarationReplacementCommand> Commands { get; } = [];
        public ConnectorDeclarationReplacementOutcome Next { get; set; } = new(ConnectorDeclarationReplacementStatus.Replaced, 1, 1);

        public Task<ConnectorDeclarationReplacementOutcome> TryReplaceDeclarationAsync(
            ConnectorDeclarationReplacementCommand command, CancellationToken ct = default)
        {
            Commands.Add(command);
            return Task.FromResult(Next);
        }
    }

    private sealed class RecordingReplacement : IConnectorDeclarationReplacement
    {
        public List<(string Org, Guid ConnectorId, IReadOnlyList<EventTypeDefinition> Candidate, ConnectorSuppliedFieldUpdate Fields, ConnectorDeclarationActor Actor)> Calls { get; } = [];

        public Task<ConnectorDeclarationReplacementOutcome> ReplaceAsync(
            string organizationId, Guid connectorId, IReadOnlyList<EventTypeDefinition> candidate,
            ConnectorSuppliedFieldUpdate otherFields, ConnectorDeclarationActor actor, CancellationToken ct = default)
        {
            Calls.Add((organizationId, connectorId, candidate, otherFields, actor));
            return Task.FromResult(new ConnectorDeclarationReplacementOutcome(ConnectorDeclarationReplacementStatus.Replaced, 1, 1));
        }
    }

    /// <summary>Only the ownership read exists: every other configuration-repository member would be a write path this service must never take.</summary>
    private sealed class OwnershipReader : IConnectorConfigurationRepository
    {
        public ConnectorOwnershipRow? Row { get; set; }
        public int Reads { get; private set; }

        public Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult(Row is not null && Row.OrganizationId == organizationId && Row.ConnectorId == connectorId ? Row : null);
        }

        public Task<ConnectorConfigurationState?> GetConfigurationStateAsync(string organizationId, Guid connectorId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(string organizationId, Guid connectorId, long expectedRevision, int schemaVersion, ConnectorConfigurationDocument document, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(string organizationId, Guid connectorId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAndBeginSecretMutationAsync(string organizationId, Guid connectorId, long expectedRevision, int schemaVersion, ConnectorConfigurationDocument document, Guid? secretMutationOperationId, long? vaultBaseVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion, Guid operationId, long vaultBaseVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(string organizationId, Guid connectorId, long mutationRevision, Guid operationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(string organizationId, Guid connectorId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryPatchGenericRuntimeHintAsync(string organizationId, Guid connectorId, long testedRevision, IReadOnlyDictionary<string, string> hint, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryPatchLegacyRuntimeHintAsync(string organizationId, Guid connectorId, IReadOnlyDictionary<string, string> hint, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Capturing(Messages);
        public ILogger<T> CreateLogger<T>() => new Logger<T>(new LoggerFactory([this]));
        public void Dispose() { }

        private sealed class Capturing(ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => sink.Enqueue(formatter(state, exception));
        }
    }
}
