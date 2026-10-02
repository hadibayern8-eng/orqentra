using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.EventTypeFence;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using Xunit;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1c — DISCOVERY'S OBSERVATIONAL COVERAGE REPORT.
///
/// <para>
/// The real orchestrator over the real eligibility gate and the real H1b admission, with a reporting executor double;
/// and the two real discovery executors' <see cref="IConnectorNextRunPlanReporter{TConfiguration, TResult}"/> members.
/// A report is judged against the declaration the gate already read. It never refuses the discovery, never writes
/// health, never changes the stored declaration, the fence generation or <c>enabled</c>.
/// </para>
/// </summary>
public sealed class DiscoveryCoverageReportTests
{
    private const string OrgId = "0b1d0000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("0b1d0000-0000-4000-8000-0000000000c1");

    // ── through the orchestrator ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACoveredNextPlan_IsReportedCovered()
    {
        var rig = Rig.Build(declared: ["sale_order_created", "sale_order_confirmed", "sale_order_cancelled"],
            nextPlan: ProducibleEventTypes.Determined(["sale_order_created"]));

        var run = await rig.RunAsync();

        run.Ran.Should().BeTrue();
        run.EventTypeCoverage!.IsCovered.Should().BeTrue();
    }

    [Fact]
    public async Task AnUnderCoveredNextPlan_IsReportedIncomplete_ButTheDiscoverySucceeds_AndNothingIsMutated()
    {
        var rig = Rig.Build(declared: ["sale_order_created"],
            nextPlan: ProducibleEventTypes.Determined(["sale_order_created", "product_snapshot", "invoice_posted"]));
        var before = await rig.Repository.FindAsync(ConnectorId, OrgId);
        var beforeJson = CoverageTestSupport.DeclarationJson(before!.EventTypeDefinitions);

        var run = await rig.RunAsync();

        run.Ran.Should().BeTrue("a coverage report never refuses the discovery itself");
        run.Result.Should().BeSameAs(rig.Executor.Result);
        run.EventTypeCoverage!.Outcome.Should().Be(EventTypeCoverageOutcome.MissingDeclarationTypes);
        run.EventTypeCoverage.MissingEventTypes.Should().Equal("invoice_posted", "product_snapshot");

        var after = await rig.Repository.FindAsync(ConnectorId, OrgId);
        CoverageTestSupport.DeclarationJson(after!.EventTypeDefinitions).Should().Be(beforeJson, "discovery never widens the declaration");
        after.Enabled.Should().BeTrue();
        rig.Configuration.EventTypeFenceGeneration.Should().Be(1, "a report never touches the fence");
        rig.Health.Calls.Should().BeEmpty("a report is not a run fault and writes no health");
    }

    [Fact]
    public async Task AnUnusableDeclaration_IsReportedAsSuch()
    {
        var rig = Rig.Build(declared: [], nextPlan: ProducibleEventTypes.Determined(["sale_order_created"]));

        var run = await rig.RunAsync();

        run.Ran.Should().BeTrue("discovery is non-emitting and is admitted whatever the declaration");
        run.EventTypeCoverage!.Outcome.Should().Be(EventTypeCoverageOutcome.UnusableDeclaration);
        rig.Health.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUndeterminableNextPlan_IsReportedAsSuch()
    {
        var rig = Rig.Build(declared: ["sale_order_created"],
            nextPlan: ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid));

        var run = await rig.RunAsync();

        run.EventTypeCoverage!.Outcome.Should().Be(EventTypeCoverageOutcome.UnableToDetermineCoverage);
    }

    [Fact]
    public async Task AReporterWithNothingToReport_GivesNoReport()
    {
        var rig = Rig.Build(declared: ["sale_order_created"], nextPlan: null);

        var run = await rig.RunAsync();

        run.Ran.Should().BeTrue();
        run.EventTypeCoverage.Should().BeNull("no coverage answer is fabricated");
        rig.Executor.ReportCalls.Should().Be(1);
    }

    [Fact]
    public async Task ARefusedDiscovery_NeverAsksForAReport()
    {
        var rig = Rig.Build(declared: ["sale_order_created"], nextPlan: ProducibleEventTypes.Determined(["x"]), verified: null);

        var run = await rig.RunAsync();

        run.Ran.Should().BeFalse();
        run.EventTypeCoverage.Should().BeNull();
        rig.Executor.ReportCalls.Should().Be(0);
    }

    // ── the real discovery executors ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void OdooDiscovery_ReportsThePlanItsSnapshotGivesTheNextSync_AndNothingWhenItFailed()
    {
        var executor = new OdooDiscoveryExecutor(null!, null!, null!, null!);

        executor.NextNormalRunPlan(null!, Snapshot("failed", "product.product")).Should().BeNull();
        executor.NextNormalRunPlan(null!, Snapshot("success", "sale.order", "product.product", "x_unsupported.model"))!
            .EventTypes.Should().BeEquivalentTo(
                OdooProducibleEventTypes.ForFrozenPlan(["sale.order", "product.product"]).Producible.EventTypes);
        executor.NextNormalRunPlan(null!, Snapshot("success"))!.EventTypes.Should().BeEmpty(
            "a successful snapshot recommending nothing gives the next sync an empty plan, exactly as H1b freezes it");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void BusinessCentralDiscovery_ReportsTheEnabledStreams_AndNothingWhenItFailed(bool sales, bool ledger)
    {
        var executor = new BusinessCentralDiscoveryExecutor(null!, null!, null!, null!, null!);
        var configuration = BcConfiguration(sales, ledger);

        executor.NextNormalRunPlan(configuration, BcOutcome(ConnectorOperationStatus.Failed)).Should().BeNull();
        executor.NextNormalRunPlan(configuration, BcOutcome(ConnectorOperationStatus.Succeeded))!.EventTypes
            .Should().BeEquivalentTo(BusinessCentralProducibleEventTypes.ForStreamToggles(sales, ledger).EventTypes);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────

    private sealed class Request { }

    private sealed class Result { }

    private sealed class ReportingExecutor(ProducibleEventTypes? nextPlan)
        : IConnectorOperationExecutor<OdooRuntimeConfiguration, Request, Result>,
          IConnectorNextRunPlanReporter<OdooRuntimeConfiguration, Result>
    {
        public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;
        public Result Result { get; } = new();
        public int ReportCalls { get; private set; }

        public Task<ConnectorRunPlan<Request>> FreezePlanAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, Request request, CancellationToken ct = default)
            => Task.FromResult(ConnectorRunPlan<Request>.NonEmitting(request));

        public Task<Result> ExecuteAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, Request request,
            ConnectorEventTypeFence fence, CancellationToken ct = default)
            => Task.FromResult(Result);

        public ProducibleEventTypes? NextNormalRunPlan(OdooRuntimeConfiguration configuration, Result result)
        {
            ReportCalls++;
            return nextPlan;
        }
    }

    private sealed class Rig
    {
        public required InMemoryConnectorRepository Repository { get; init; }
        public required LegacyBackedConfigurationRepository Configuration { get; init; }
        public required ReportingExecutor Executor { get; init; }
        public required CoverageHealthRecorder Health { get; init; }
        public required ConnectorOperationOrchestrator<OdooRuntimeConfiguration, Request, Result> Orchestrator { get; init; }

        public Task<ConnectorOperationalRun<Result>> RunAsync()
            => Orchestrator.RunAsync(ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId), new Request());

        public static Rig Build(string[] declared, ProducibleEventTypes? nextPlan, long? verified = 5)
        {
            var repo = new InMemoryConnectorRepository();
            repo.CreateAsync(new ConnectorRecord
            {
                ConnectorId = ConnectorId,
                OrganizationId = OrgId,
                ConnectorType = "erp",
                SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
                AuthMethod = "api_key",
                TransportMode = "polling",
                PollingIntervalSec = 300,
                CredentialRef = $"vault:secret/orqentra/development/organizations/{OrgId}/connectors/{ConnectorId}",
                Version = "17.0",
                Enabled = true,
                EventTypeDefinitions = declared.Select(t => new EventTypeDefinition
                {
                    EventType = t, DefaultCategory = "commercial", DefaultSubcategory = "sales", DefaultSeverity = "info",
                }).ToList(),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            }).GetAwaiter().GetResult();

            var configuration = new LegacyBackedConfigurationRepository(repo);
            configuration.SetColumns(
                ConnectorId, 5,
                schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
                verifiedRevision: verified,
                pending: null,
                document: ConnectorConfigurationDocument.Create(
                [
                    new(OdooConfigurationProvider.Keys.Url, ConnectorConfigurationValue.FromString("https://generic.example.com")),
                    new(OdooConfigurationProvider.Keys.Database, ConnectorConfigurationValue.FromString("generic_db")),
                    new(OdooConfigurationProvider.Keys.Username, ConnectorConfigurationValue.FromString("generic_user")),
                    new(OdooConfigurationProvider.Keys.ApiMode, ConnectorConfigurationValue.FromString(OdooApiMode.Auto)),
                ]));

            var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
                configuration, D5TestWiring.Providers, OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
                new OdooRuntimeConfigurationBuilder());
            var health = new CoverageHealthRecorder();
            var executor = new ReportingExecutor(nextPlan);

            return new Rig
            {
                Repository = repo,
                Configuration = configuration,
                Executor = executor,
                Health = health,
                Orchestrator = new ConnectorOperationOrchestrator<OdooRuntimeConfiguration, Request, Result>(
                    eligibility, executor, CoverageTestSupport.Admission(health)),
            };
        }
    }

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

    private static BusinessCentralRuntimeConfiguration BcConfiguration(bool sales, bool ledger) => new()
    {
        OrganizationId = OrgId,
        ConnectorId = ConnectorId,
        EntraTenantId = Guid.Parse("00000000-0000-4000-8000-0000000000e1"),
        ClientId = Guid.Parse("00000000-0000-4000-8000-0000000000e2"),
        EnvironmentName = "Sandbox",
        CompanyId = Guid.Parse("00000000-0000-4000-8000-0000000000e3"),
        SyncSalesOrders = sales,
        SyncInventoryLedgerEntries = ledger,
        InitialLookbackDays = 30,
        CredentialReference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId),
        ConfigurationRevision = 7,
    };

    private static ConnectorDiscoveryOutcome BcOutcome(ConnectorOperationStatus status) => new()
    {
        Operation = ConnectorOperation.Discovery,
        Status = status,
        StartedAt = DateTimeOffset.UtcNow,
        CompletedAt = DateTimeOffset.UtcNow,
    };
}
