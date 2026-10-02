using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraTools.EventTypeDeclarationPreflight;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// RUNTIME EVENT-TYPE H1d — THE FLEET COVERAGE PREFLIGHT, WITHOUT A DATABASE.
///
/// <para>
/// The real classifier, the real production plan sources (Odoo over an in-memory snapshot store, Business Central over
/// a configuration document) and the real H1a authority — the per-row decision, the code-evolution proofs (an adapter
/// that gains an emittable type, a discovered model that becomes adapter-backed), the safe report, the exit codes and
/// the CLI. The one-snapshot read-only scan, the projection SQL and the fleet identity are proved on real PostgreSQL by
/// FleetCoveragePreflightRlsTests (scripts/test-fleet-coverage-preflight-harness.ps1).
/// </para>
/// </summary>
public sealed class FleetCoveragePreflightTests
{
    private static readonly DeclarationClassifier Classifier = DeclarationClassifier.ForRegisteredAdapters();
    private static readonly string Odoo = OdooConnectorAdapter.OdooSourceSystem;
    private static readonly string Bc = BusinessCentralSourceIdentity.SourceSystem;
    private static readonly string[] Fallback = ["sale_order_cancelled", "sale_order_confirmed", "sale_order_created"];
    private static readonly string SalesUpserted = BusinessCentralEventTypes.SalesOrderUpserted;
    private static readonly string InventoryUpserted = BusinessCentralEventTypes.InventoryLedgerEntryUpserted;

    private const string ModelCanary = "x_canary_model_h1d";
    private const string ConfigCanary = "https://canary-config-h1d.example.com";
    private const string MetadataCanary = "CANARY-H1D-DECLARATION-METADATA";

    // ── Odoo: the current normal plan, exactly as H1b/H1c ──────────────────────────────────────────────

    [Fact]
    public async Task OdooWithNoSnapshot_IsJudgedAgainstExactlyTheSaleOrderFallback()
    {
        var rig = new Rig();
        var covered = await rig.EvaluateAsync(Odoo, Decl(Fallback));
        var under = await rig.EvaluateAsync(Odoo, Decl("sale_order_created"));

        covered.CoverageStatus.Should().Be(CoverageStatus.Covered);
        covered.ProducibleEventTypeCount.Should().Be(3, "the fallback plan, never the whole 32-type catalog");
        under.CoverageStatus.Should().Be(CoverageStatus.CoverageIncomplete);
        under.MissingEventTypes.Should().Equal("sale_order_cancelled", "sale_order_confirmed");
    }

    [Fact]
    public async Task AFailedLatestSnapshot_FallsBackToSaleOrder_NeverPlanUndeterminable()
    {
        var rig = new Rig();
        rig.Snapshot("failed", "product.product");

        var row = await rig.EvaluateAsync(Odoo, Decl(Fallback));

        row.CoverageStatus.Should().Be(CoverageStatus.Covered);
        row.ProducibleEventTypeCount.Should().Be(3);
    }

    [Fact]
    public async Task ADiscoveredPlan_IsJudged_AndAnyMissingTypeFails_OrdinalSorted()
    {
        var rig = new Rig();
        rig.Snapshot("success", "sale.order", "product.product", "res.partner");
        var plan = Producible("sale.order", "product.product", "res.partner");

        (await rig.EvaluateAsync(Odoo, Decl(plan))).CoverageStatus.Should().Be(CoverageStatus.Covered);

        var under = await rig.EvaluateAsync(Odoo, Decl(Fallback));
        under.CoverageStatus.Should().Be(CoverageStatus.CoverageIncomplete);
        under.MissingEventTypes.Should().BeEquivalentTo(plan.Except(Fallback));
        under.MissingEventTypes.Should().BeInAscendingOrder(StringComparer.Ordinal);
        under.ProducibleEventTypeCount.Should().Be(plan.Length);
    }

    [Fact]
    public async Task AnUnsupportedDiscoveredModel_ContributesNothing()
    {
        var rig = new Rig();
        rig.Snapshot("success", "sale.order", ModelCanary);

        var row = await rig.EvaluateAsync(Odoo, Decl(Fallback));

        row.CoverageStatus.Should().Be(CoverageStatus.Covered);
        row.ProducibleEventTypeCount.Should().Be(3);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task OnlyRecommendedAndAccessibleModels_AreInThePlan(bool recommended, bool accessible)
    {
        var rig = new Rig();
        rig.Snapshot("success", [("sale.order", true, true), ("product.product", recommended, accessible)]);

        var row = await rig.EvaluateAsync(Odoo, Decl(Fallback));

        row.CoverageStatus.Should().Be(CoverageStatus.Covered, "a model that is not recommended AND accessible is not planned");
    }

    // ── Business Central: the stored stream toggles ────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 1)]
    [InlineData(true, true, 2)]
    public async Task BusinessCentral_IsJudgedAgainstItsEnabledStreams(bool sales, bool ledger, int producible)
    {
        var rig = new Rig();
        var row = await rig.EvaluateAsync(Bc, Decl(SalesUpserted, InventoryUpserted), BcConfig(sales, ledger));

        row.CoverageStatus.Should().Be(CoverageStatus.Covered);
        row.ProducibleEventTypeCount.Should().Be(producible, "the producible set is toggle-specific");
    }

    [Fact]
    public async Task BusinessCentral_WithNoStoredToggles_TakesTheServerDefaults()
    {
        var row = await new Rig().EvaluateAsync(Bc, Decl(SalesUpserted, InventoryUpserted), "{}");
        row.ProducibleEventTypeCount.Should().Be(2);
    }

    [Fact]
    public async Task BusinessCentral_ADeclarationThatOmitsAnEnabledStream_IsNeverCovered()
    {
        // Business Central REQUIRES both families, so a declaration missing an enabled stream's type is not VALID and
        // fails before coverage: a toggle can never be enabled into an uncovered state that passes this gate.
        var row = await new Rig().EvaluateAsync(Bc, Decl(SalesUpserted), BcConfig(true, true));

        row.DeclarationStatus.Should().Be(DeclarationStatus.LegacyMissingRequired);
        row.CoverageStatus.Should().Be(CoverageStatus.DeclarationUnusable);
    }

    // ── Declaration evolution and precedence ───────────────────────────────────────────────────────────

    [Fact]
    public async Task WideningFixes_AndNarrowingBelowThePlanFails()
    {
        var rig = new Rig();
        rig.Snapshot("success", "sale.order", "product.product");
        var plan = Producible("sale.order", "product.product");

        (await rig.EvaluateAsync(Odoo, Decl(Fallback))).CoverageStatus.Should().Be(CoverageStatus.CoverageIncomplete);
        (await rig.EvaluateAsync(Odoo, Decl([.. plan, "invoice_paid"]))).CoverageStatus.Should().Be(CoverageStatus.Covered);
        (await rig.EvaluateAsync(Odoo, Decl(plan.Skip(1).ToArray()))).CoverageStatus.Should().Be(CoverageStatus.CoverageIncomplete);
    }

    public static TheoryData<string?, string> NeverCovered() => new()
    {
        { null, "MALFORMED" },
        { ContractFixtures.ObjectDefault, "MALFORMED" },
        { ContractFixtures.EmptyArray, "LEGACY_EMPTY" },
        { ContractFixtures.StringEntry, "MALFORMED" },
        { ContractFixtures.BlankType, "MALFORMED" },
        { ContractFixtures.Declaration("sale_order_created", "sale_order_confirmed", "sale_order_cancelled", "Sale_order_created"), "LEGACY_UNKNOWN" },
    };

    [Theory]
    [MemberData(nameof(NeverCovered))]
    public async Task AnUnusableOrCatalogInvalidDeclaration_IsNeverCovered_AndKeepsItsDeclarationStatus(string? json, string status)
    {
        var row = await new Rig().EvaluateAsync(Odoo, json);

        row.CoverageStatus.Should().Be(CoverageStatus.DeclarationUnusable);
        row.DeclarationStatus.ToWireName().Should().Be(status);
        row.MissingEventTypes.Should().BeEmpty();
        row.ProducibleEventTypeCount.Should().BeNull("an unusable declaration is not evaluated");
    }

    [Fact]
    public async Task AnUnknownAdapter_IsUnknownAdapter_FirstOfAll()
    {
        var row = await new Rig().EvaluateAsync("d4test", ContractFixtures.EmptyArray);
        row.CoverageStatus.Should().Be(CoverageStatus.UnknownAdapter);
    }

    [Fact]
    public async Task UnreadableStoredConfiguration_IsPlanUndeterminable()
    {
        var row = await new Rig().EvaluateAsync(Bc, Decl(SalesUpserted, InventoryUpserted), "{not json");
        row.CoverageStatus.Should().Be(CoverageStatus.PlanUndeterminable);
    }

    [Fact]
    public async Task AnUndeterminablePlan_OrAMissingPlanSource_IsPlanUndeterminable()
    {
        var undeterminable = new FixedPlanSource(Odoo,
            ProducibleEventTypes.Undeterminable(ProducibleEventTypesUndeterminableReason.PlanInvalid));
        var row = await FleetCoveragePreflight.EvaluateAsync(
            Input(Odoo, Decl(Fallback)), Classifier, new ConnectorCurrentPlanCoverageSourceResolver([undeterminable]));
        row.CoverageStatus.Should().Be(CoverageStatus.PlanUndeterminable);

        var none = await FleetCoveragePreflight.EvaluateAsync(
            Input(Odoo, Decl(Fallback)), Classifier, new ConnectorCurrentPlanCoverageSourceResolver([]));
        none.CoverageStatus.Should().Be(CoverageStatus.PlanUndeterminable, "no plan source never passes silently");
    }

    // ── Code evolution: current executable code, never a stored catalog ──────────────────────────────

    [Fact]
    public async Task AnAdapterThatGainsAnEmittableType_FailsTheSameStoredDeclaration()
    {
        var before = new Rig();
        (await before.EvaluateAsync(Odoo, Decl(Fallback))).CoverageStatus.Should().Be(CoverageStatus.Covered);

        var evolved = new Rig(OdooAdapterEvolution.Widened("sale.order", "invoice_paid"));
        var row = await evolved.EvaluateAsync(Odoo, Decl(Fallback));

        row.CoverageStatus.Should().Be(CoverageStatus.CoverageIncomplete);
        row.MissingEventTypes.Should().Equal("invoice_paid");
    }

    [Fact]
    public async Task ADiscoveredModelThatBecomesAdapterBacked_FailsTheSameStoredDeclaration()
    {
        const string newlySupported = "x_newly_supported.model";
        var before = new Rig();
        before.Snapshot("success", "sale.order", newlySupported);
        (await before.EvaluateAsync(Odoo, Decl(Fallback))).CoverageStatus.Should().Be(CoverageStatus.Covered,
            "today the model has no adapter and contributes nothing");

        var evolved = new Rig(OdooAdapterEvolution.NewlySupported(newlySupported, "product.product"));
        evolved.Snapshot("success", "sale.order", newlySupported);
        var row = await evolved.EvaluateAsync(Odoo, Decl(Fallback));

        row.CoverageStatus.Should().Be(CoverageStatus.CoverageIncomplete);
        row.MissingEventTypes.Should().Equal(OdooAdapterRegistry.All["product.product"].EmittableEventTypes
            .Select(e => e.EventType).Order(StringComparer.Ordinal));
    }

    // ── Report, exit code, privacy ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheReport_IsSafe_Deterministic_AndSummarisesEveryStatus()
    {
        var rig = new Rig();
        rig.Snapshot("success", "sale.order", "product.product", ModelCanary);
        var metadataDecl = $"[{{\"event_type\":\"sale_order_created\",\"default_category\":\"{MetadataCanary}\"}}]";
        var rows = new List<CoverageRow>
        {
            await rig.EvaluateAsync(Odoo, Decl(Producible("sale.order", "product.product"))),
            await rig.EvaluateAsync(Odoo, metadataDecl),
            await rig.EvaluateAsync(Bc, Decl(SalesUpserted, InventoryUpserted), $"{{\"environment_name\":\"{ConfigCanary}\"}}"),
            await rig.EvaluateAsync(Odoo, ContractFixtures.EmptyArray),
            await rig.EvaluateAsync("d4test", ContractFixtures.EmptyArray, enabled: false),
        };

        var output = new StringWriter();
        FleetCoveragePreflight.WriteReport(output, rows);
        var text = output.ToString();

        text.Should().Contain("connector_id\torganization_id\tsource_system\tenabled\tdeclaration_status\tcoverage_status\t" +
                              "declared_entry_count\tproducible_event_type_count\tmissing_event_type_count\tmissing_event_types");
        text.Should().Contain("\tVALID\tCOVERAGE_INCOMPLETE\t1\t");
        text.Should().Contain("\tLEGACY_EMPTY\tDECLARATION_UNUSABLE\t0\tn/a\tn/a\tn/a");
        text.Should().Contain("\tfalse\tUNKNOWN_ADAPTER\tUNKNOWN_ADAPTER\t");
        text.Should().Contain("summary rows_examined=5 COVERED=2 COVERAGE_INCOMPLETE=1 DECLARATION_UNUSABLE=1 PLAN_UNDETERMINABLE=0 UNKNOWN_ADAPTER=1");
        text.Should().Contain("result: NOT COVERED (3 row(s) not COVERED)");
        text.Should().NotContainAny(ModelCanary, ConfigCanary, MetadataCanary, "product.product", "sale.order\t",
            "default_category", "event_type_definitions", "generation");

        var incomplete = rows[1];
        text.Should().Contain(string.Join(',', incomplete.MissingEventTypes));
        incomplete.MissingEventTypes.Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    [Fact]
    public void OnlyAllCovered_ExitsZero_IncludingZeroRows()
    {
        FleetCoveragePreflight.ExitCodeFor([]).Should().Be(0);
        FleetCoveragePreflight.ExitCodeFor([Row(CoverageStatus.Covered)]).Should().Be(0);
        foreach (var bad in Enum.GetValues<CoverageStatus>().Where(s => s != CoverageStatus.Covered))
            FleetCoveragePreflight.ExitCodeFor([Row(CoverageStatus.Covered), Row(bad)]).Should().Be(1, bad.ToWireName());
    }

    [Fact]
    public void TheWireVocabulary_IsClosed()
        => Enum.GetValues<CoverageStatus>().Select(s => s.ToWireName()).Should().Equal(
            "COVERED", "COVERAGE_INCOMPLETE", "DECLARATION_UNUSABLE", "PLAN_UNDETERMINABLE", "UNKNOWN_ADAPTER");

    // ── CLI ─────────────────────────────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> BadCoverageInvocations() =>
    [
        [new[] { "fleet-coverage", "--fix" }],
        [new[] { "fleet-coverage", "--repair" }],
        [new[] { "fleet-coverage", "--yes" }],
        [new[] { "fleet-coverage", "--apply" }],
        [new[] { "fleet-coverage", "--widen" }],
        [new[] { "fleet-coverage", "--refresh" }],
        [new[] { "fleet-coverage", "--org", Guid.NewGuid().ToString() }],
        [new[] { "coverage" }],
        [new[] { "FLEET-COVERAGE" }],
    ];

    [Theory]
    [MemberData(nameof(BadCoverageInvocations))]
    public async Task EveryOtherCoverageSpelling_IsAUsageFailure(string[] args)
    {
        var read = new List<string>();
        var (exit, stdout, stderr) = await RunAsync(args, v => { read.Add(v); return "Host=unused"; });

        exit.Should().Be(PreflightCommand.ExitFailure);
        stdout.Should().BeEmpty();
        // A USAGE refusal, decided before any connection variable is read — not a database failure that happens to
        // also exit 2 (which would let an accepted --fix or --repair pass this test).
        stderr.Should().StartWith("usage:");
        read.Should().BeEmpty();
    }

    [Fact]
    public async Task FleetCoverage_WithoutTheOperatorVariable_IsExitTwo_AndNamesOnlyThatVariable()
    {
        var (exit, stdout, stderr) = await RunAsync(["fleet-coverage"], v =>
            v == PreflightCommand.TenantConnectionVariable ? "Host=tenant-only" : null);

        exit.Should().Be(PreflightCommand.ExitFailure);
        stderr.Should().Contain(PreflightCommand.FleetConnectionVariable).And.NotContain("tenant-only");
        stdout.Should().BeEmpty();
    }

    [Fact]
    public async Task FleetCoverage_OnAnUnreachableDatabase_IsExitTwo_AndLeaksNoConnectionDetail()
    {
        const string secret = "CANARY-COVERAGE-PASSWORD-1d4e";
        var connection = $"Host=127.0.0.1;Port=1;Database=canary_db_1d4e;Username=canary_user_1d4e;Password={secret};Timeout=3";

        var (exit, stdout, stderr) = await RunAsync(["fleet-coverage"], _ => connection);

        exit.Should().Be(PreflightCommand.ExitFailure);
        (stdout + stderr).Should().NotContainAny(secret, "canary_db_1d4e", "canary_user_1d4e");
        stdout.Should().BeEmpty();
    }

    // ── Structural guards ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheCoverageScan_SelectsOnlyItsInputs()
    {
        var columns = Regex.Match(FleetCoveragePreflight.SelectCoverageInputsSql, @"^SELECT (.+?) FROM connectors\b")
            .Groups[1].Value.Split(',', StringSplitOptions.TrimEntries);

        columns.Should().Equal("id", "organization_id", "source_system", "enabled", "event_type_definitions::text",
            "configuration::text");
        FleetCoveragePreflight.SelectCoverageInputsSql.Should().EndWith("ORDER BY organization_id, id")
            .And.NotContainAny("*", "credential_ref", "ues_mapping", "health", "event_type_fence_generation", "WHERE",
                "LIMIT");   // every row, disabled ones included
    }

    [Fact]
    public void TheOdooScanRead_UsesTheProductionLatest_AndLoadsOnlyThePlanKeys()
    {
        var sql = OdooDiscoveryReadOnlyScanReader.LatestPlanInputsSql;
        sql.Should().Contain("e.key IN ('model', 'accessible', 'sync_enabled_recommended')");
        Regex.Replace(sql, @"\s+", " ").Should().Contain(
            "FROM odoo_discovery_snapshots s WHERE organization_id = @org_id AND connector_id = @connector_id ORDER BY discovered_at DESC LIMIT 1");
        sql.Should().NotContainAny("available_fields", "missing_fields", "modules", "warnings", "error", "set_config",
            "INSERT", "UPDATE", "DELETE");
    }

    [Fact]
    public void TheCoverageToolSource_NamesNoSource_AndReachesNoNetworkVaultOrDispatch()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "tools", "OrqentraEventTypeDeclarationPreflight", "FleetCoveragePreflight.cs"));
        var code = Regex.Replace(text, @"^\s*///.*$|//.*$", "", RegexOptions.Multiline);

        code.Should().NotContainAny("\"odoo\"", "business_central", "OdooSourceSystem", "BusinessCentralSourceIdentity",
            "SecretStore", "Vault", "HttpClient", "ApiClient", "Dispatcher", "Kafka", "Producer", "Discover", "SyncAsync",
            "Backfill", "pg_advisory", "audit_log", "event_type_fence_generation", "connector_event_type_declaration_generations");
        Regex.Matches(code, @"new NpgsqlConnection\(").Count.Should().Be(1, "one connection, one snapshot");
        code.Should().Contain("PostgresDeclarationReader.BeginReadOnlyTransactionAsync(connection, ct)")
            .And.Contain("planSources(connection, transaction)", "the plan sources read through the scan transaction")
            .And.Contain("EventTypeCoverageAuthority.Evaluate(").And.Contain("StrictEventTypeDeclaration.Parse(");
        code.Should().NotContainAny("--fix", "--repair", "--apply", "--widen", "--yes");
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────────────

    private static string[] Producible(params string[] models)
        => [.. OdooProducibleEventTypes.ForFrozenPlan(models).Producible.EventTypes!.Order(StringComparer.Ordinal)];

    private static string Decl(params string[] types) => ContractFixtures.Declaration(types);

    private static string BcConfig(bool sales, bool ledger)
        => $"{{\"{Keys.SyncSalesOrders}\":{(sales ? "true" : "false")},\"{Keys.SyncInventoryLedgerEntries}\":{(ledger ? "true" : "false")}}}";

    private static StoredCoverageInput Input(string source, string? declaration, string? configuration = "{}", bool enabled = true)
        => new(Guid.NewGuid(), Guid.Parse("0d1d0000-0000-4000-8000-0000000000a1"), source, enabled, declaration, configuration);

    private static CoverageRow Row(CoverageStatus status)
        => new(Guid.NewGuid(), Guid.NewGuid(), "odoo", true, DeclarationStatus.Valid, 1, status, 1, []);

    private sealed class Rig(IReadOnlyDictionary<string, IOdooModelSyncAdapter>? registry = null)
    {
        private static readonly Guid Org = Guid.Parse("0d1d0000-0000-4000-8000-0000000000a1");
        private readonly InMemoryOdooDiscoveryRepository _discovery = new();
        private readonly Guid _connector = Guid.NewGuid();

        public void Snapshot(string status, params string[] models)
            => Snapshot(status, models.Select(m => (m, true, true)).ToArray());

        public void Snapshot(string status, (string Model, bool Recommended, bool Accessible)[] models)
            => _discovery.SeedSnapshot(new OdooDiscoverySnapshot
            {
                SnapshotId = Guid.NewGuid(),
                OrganizationId = Org.ToString(),
                ConnectorId = _connector.ToString(),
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
                                Model = m.Model, Available = true, Accessible = m.Accessible,
                                SyncEnabledRecommended = m.Recommended, AvailableFields = ["id", "name"],
                            }).ToList(),
                        },
                    ],
                },
            });

        public Task<CoverageRow> EvaluateAsync(string source, string? declaration, string? configuration = "{}", bool enabled = true)
            => FleetCoveragePreflight.EvaluateAsync(
                new StoredCoverageInput(_connector, Org, source, enabled, declaration, configuration),
                Classifier,
                new ConnectorCurrentPlanCoverageSourceResolver(
                [
                    new OdooCurrentPlanCoverageSource(_discovery, registry),
                    new BusinessCentralCurrentPlanCoverageSource(),
                ]));
    }

    private sealed class FixedPlanSource(string sourceSystem, ProducibleEventTypes producible) : IConnectorCurrentPlanCoverageSource
    {
        public string SourceSystem => sourceSystem;
        public Task<ConnectorCurrentPlanObservation> ObserveCurrentNormalPlanAsync(ConnectorCurrentPlanFacts facts, CancellationToken ct = default)
            => Task.FromResult(new ConnectorCurrentPlanObservation(producible, "test"));
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(string[] args, Func<string, string?> environment)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await PreflightCommand.RunAsync(args, environment, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tools", "OrqentraEventTypeDeclarationPreflight")))
            dir = dir.Parent;
        return dir!.FullName;
    }
}
