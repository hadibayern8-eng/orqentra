using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Tests.Connectors;
using OrqentraTools.EventTypeDeclarationPreflight;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// RUNTIME EVENT-TYPE H1d — THE FLEET COVERAGE PREFLIGHT ON REAL POSTGRESQL (disposable V042 cluster,
/// scripts/test-fleet-coverage-preflight-harness.ps1).
///
/// <para>
/// THIS SUITE OWNS THE WHOLE FLEET. A fleet scan sees every connector in the database, so exit codes are only
/// meaningful when the suite controls every row: it runs ONLY against a database whose name ends in
/// <c>fleet_coverage_rls_test</c> and resets the connector fleet (and its discovery snapshots and declaration history)
/// before each test. The rows below include deliberately unusable declarations, spelled through
/// <see cref="ContractFixtures"/>.
/// </para>
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class FleetCoveragePreflightRlsTests
{
    private static readonly Guid OrgA = new("0d1d0000-0000-4000-8000-0000000000a1");
    private static readonly Guid OrgB = new("0d1d0000-0000-4000-8000-0000000000b2");

    private const string CredentialCanary = "CANARY-H1D-CREDENTIAL-REF";
    private const string ConfigurationCanary = "https://canary-h1d-config.example.com";
    private const string MappingCanary = "CANARY-H1D-UES-MAPPING";
    private const string MetadataCanary = "CANARY-H1D-DECLARATION-METADATA";
    private const string ModelCanary = "x_canary_model_h1d";
    private const string FieldCanary = "x_canary_field_h1d";
    private static readonly string[] Canaries =
        [CredentialCanary, ConfigurationCanary, MappingCanary, MetadataCanary, ModelCanary, FieldCanary, "product.product", "sale.order"];

    private static readonly string Odoo = OdooConnectorAdapter.OdooSourceSystem;
    private static readonly string Bc = BusinessCentralSourceIdentity.SourceSystem;
    private static readonly string[] Fallback = ["sale_order_created", "sale_order_confirmed", "sale_order_cancelled"];
    private static readonly string[] BcBoth = [BusinessCentralEventTypes.SalesOrderUpserted, BusinessCentralEventTypes.InventoryLedgerEntryUpserted];

    private static Guid Id(int n) => new($"0d1dc000-0000-4000-8000-0000000000{n:x2}");

    // ── The mixed fleet ────────────────────────────────────────────────────────────

    [RequiresFleetCoverageDatabaseFact]
    public async Task AMixedFleet_ExitsOne_WithEveryRowsStatus_InOrganizationThenConnectorOrder()
    {
        await ResetFleetAsync();
        await SeedMixedFleetAsync();

        var run = await RunAsync(["fleet-coverage"], fleet: AdminCs);

        run.Exit.Should().Be(PreflightCommand.ExitNonValidFound, run.Stderr);
        var rows = Rows(run.Stdout);
        rows.Keys.Should().Equal(rows.Keys.OrderBy(k => k.Org).ThenBy(k => k.Id), "deterministic, diffable order");

        Status(rows, 0xa1).Should().Equal("odoo", "true", "VALID", "COVERED", "3", "3", "0", "n/a");
        Status(rows, 0xa2)[3].Should().Be("COVERED", "the discovered plan is declared");
        var a3 = Status(rows, 0xa3);
        a3[3].Should().Be("COVERAGE_INCOMPLETE");
        a3[7].Split(',').Should().Equal(ProductTypes(), "only the missing identifiers, ordinal-sorted");
        Status(rows, 0xa4)[3].Should().Be("COVERED", "an unsupported discovered model contributes nothing");
        Status(rows, 0xa5).Should().Equal("odoo", "true", "VALID", "COVERED", "3", "3", "0", "n/a");   // latest is failed -> fallback
        Status(rows, 0xa6)[3].Should().Be("COVERED", "the LATEST snapshot decides, not an older one");
        Status(rows, 0xa7)[3].Should().Be("COVERED", "an inaccessible model is not planned");

        Status(rows, 0xb1).Should().Equal(Bc, "true", "VALID", "COVERED", "2", "1", "0", "n/a");
        Status(rows, 0xb2).Should().Equal(Bc, "true", "VALID", "COVERED", "2", "1", "0", "n/a");
        Status(rows, 0xb3).Should().Equal(Bc, "true", "VALID", "COVERED", "2", "2", "0", "n/a");
        Status(rows, 0xb4).Should().Equal("odoo", "true", "MALFORMED", "DECLARATION_UNUSABLE", "1", "n/a", "n/a", "n/a");
        Status(rows, 0xb5).Should().Equal("d4test", "false", "UNKNOWN_ADAPTER", "UNKNOWN_ADAPTER", "0", "n/a", "n/a", "n/a");
        Status(rows, 0xb6).Should().Equal("odoo", "false", "VALID", "COVERAGE_INCOMPLETE", "1", "3", "2",
            "sale_order_cancelled,sale_order_confirmed");   // DISABLED, still scanned and still failing

        run.Stdout.Should().Contain("summary rows_examined=13 COVERED=9 COVERAGE_INCOMPLETE=2 DECLARATION_UNUSABLE=1 PLAN_UNDETERMINABLE=0 UNKNOWN_ADAPTER=1");
        (run.Stdout + run.Stderr).Should().NotContainAny(Canaries);
        (run.Stdout + run.Stderr).Should().NotContainAny(AdminCs, "Password=", "event_type_fence_generation");
    }

    [RequiresFleetCoverageDatabaseFact]
    public async Task AFullyCoveredFleet_ExitsZero_AndAnEmptyFleetToo()
    {
        await ResetFleetAsync();
        (await RunAsync(["fleet-coverage"], fleet: AdminCs)).Exit.Should().Be(PreflightCommand.ExitAllValid, "zero rows: existing policy");

        await SeedOrgsAsync();
        await SeedConnectorAsync(Id(0xc1), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SeedConnectorAsync(Id(0xc2), OrgB, Bc, ContractFixtures.Declaration(BcBoth), configuration: BcConfig(true, false));

        var run = await RunAsync(["fleet-coverage"], fleet: AdminCs);

        run.Exit.Should().Be(PreflightCommand.ExitAllValid, run.Stdout + run.Stderr);
        run.Stdout.Should().Contain("result: COVERED");
    }

    [RequiresFleetCoverageDatabaseFact]
    public async Task EnablingABusinessCentralStream_OrDiscoveringAnAdapterBackedModel_IsCaughtWithoutAnyDeclarationChange()
    {
        await ResetFleetAsync();
        await SeedOrgsAsync();
        await SeedConnectorAsync(Id(0xd1), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        (await RunAsync(["fleet-coverage"], fleet: AdminCs)).Exit.Should().Be(0);

        await SaveSnapshotAsync(Id(0xd1), OrgA, "success", ("sale.order", true, true), ("product.product", true, true));

        var run = await RunAsync(["fleet-coverage"], fleet: AdminCs);
        run.Exit.Should().Be(PreflightCommand.ExitNonValidFound);
        Status(Rows(run.Stdout), 0xd1)[7].Split(',').Should().Equal(ProductTypes());
    }

    [RequiresFleetCoverageDatabaseFact]
    public async Task TheHistoricalFleetGate_KeepsItsMeaning_AndIsDistinctFromCoverage()
    {
        await ResetFleetAsync();
        await SeedOrgsAsync();
        await SeedConnectorAsync(Id(0xd2), OrgA, Odoo, ContractFixtures.Declaration("sale_order_created"));

        var declarations = await RunAsync(["fleet"], fleet: AdminCs);
        var coverage = await RunAsync(["fleet-coverage"], fleet: AdminCs);

        declarations.Exit.Should().Be(PreflightCommand.ExitAllValid, "a VALID declaration passes the declaration-validity gate");
        declarations.Stdout.Should().Contain("result: COMPATIBLE").And.NotContain("coverage_status");
        coverage.Exit.Should().Be(PreflightCommand.ExitNonValidFound, "the same row does not cover its current plan");
    }

    // ── Authority ──────────────────────────────────────────────────────────────────

    [RequiresFleetCoverageDatabaseFact]
    public async Task ARestrictedIdentity_IsRefused_RatherThanReportAFalseAllCovered()
    {
        await ResetFleetAsync();
        await SeedMixedFleetAsync();

        await using (var conn = new NpgsqlConnection(ApiCs))
        {
            await conn.OpenAsync();
            await using var count = new NpgsqlCommand("SELECT count(*) FROM connectors", conn);
            ((long)(await count.ExecuteScalarAsync())!).Should().Be(0, "non-vacuity: the restricted role sees no rows");
        }

        var run = await RunAsync(["fleet-coverage"], fleet: ApiCs);

        run.Exit.Should().Be(PreflightCommand.ExitFailure);
        run.Stdout.Should().BeEmpty();
        run.Stderr.Should().Contain("bypasses Row-Level Security");
    }

    [RequiresFleetCoverageDatabaseFact]
    public async Task TheTenantVariableAlone_NeverRunsAFleetCoverageScan()
    {
        var run = await RunAsync(["fleet-coverage"], tenant: AdminCs);
        run.Exit.Should().Be(PreflightCommand.ExitFailure);
        run.Stdout.Should().BeEmpty();
    }

    // ── One read-only, coherent snapshot ───────────────────────────────────────────

    [RequiresFleetCoverageDatabaseFact]
    public async Task TheScan_IsOneRepeatableReadReadOnlySnapshot_ThatRefusesEveryWrite()
    {
        await ResetFleetAsync();
        await SeedMixedFleetAsync();

        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();
        await using var tx = await PostgresDeclarationReader.BeginReadOnlyTransactionAsync(conn);

        (await ScalarAsync<string>(conn, tx, "SHOW transaction_read_only")).Should().Be("on");
        (await ScalarAsync<string>(conn, tx, "SHOW transaction_isolation")).Should().Be("repeatable read");

        foreach (var write in new[]
                 {
                     $"UPDATE connectors SET enabled = NOT enabled WHERE id = '{Id(0xa1)}'",
                     $"DELETE FROM connectors WHERE id = '{Id(0xa1)}'",
                     $"INSERT INTO audit_log (organization_id, action, resource_type, resource_id) VALUES ('{OrgA}', 'x', 'y', 'z')",
                 })
        {
            await using var sp = new NpgsqlCommand("SAVEPOINT w", conn, tx);
            await sp.ExecuteNonQueryAsync();
            var act = () => ScalarAsync<object>(conn, tx, write);
            (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.ReadOnlySqlTransaction);
            await using var rb = new NpgsqlCommand("ROLLBACK TO SAVEPOINT w", conn, tx);
            await rb.ExecuteNonQueryAsync();
        }

        var reader = new OdooDiscoveryReadOnlyScanReader(conn, tx);
        await FluentActions.Awaiting(() => reader.SaveSnapshotAsync(new OdooDiscoverySnapshot()))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [RequiresFleetCoverageDatabaseFact]
    public async Task AChangeCommittedMidScan_IsInvisible_BecauseDeclarationAndPlanAreOneSnapshot()
    {
        await ResetFleetAsync();
        await SeedOrgsAsync();
        await SeedConnectorAsync(Id(0xe1), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        var advisoryLocksSeen = -1L;

        var rows = await FleetCoveragePreflight.ScanFleetAsync(AdminCs, DeclarationClassifier.ForRegisteredAdapters(),
            (connection, transaction) => new ConnectorCurrentPlanCoverageSourceResolver(
            [
                new InterleavingSource(
                    new OdooCurrentPlanCoverageSource(new OdooDiscoveryReadOnlyScanReader(connection, transaction)),
                    async () =>
                    {
                        // Another session commits a discovery that would make the connector under-covered, AFTER the
                        // scan read the declaration and BEFORE it reads the plan input.
                        await SaveSnapshotAsync(Id(0xe1), OrgA, "success", ("sale.order", true, true), ("product.product", true, true));
                        advisoryLocksSeen = await AdminCountAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory'");
                    }),
                new BusinessCentralCurrentPlanCoverageSource(),
            ]));

        rows.Single(r => r.ConnectorId == Id(0xe1)).CoverageStatus.Should().Be(CoverageStatus.Covered,
            "the plan input is read from the SAME snapshot as the declaration; READ COMMITTED would see the new discovery");
        advisoryLocksSeen.Should().Be(0, "the scan takes no advisory lock");

        var next = await RunAsync(["fleet-coverage"], fleet: AdminCs);
        Status(Rows(next.Stdout), 0xe1)[3].Should().Be("COVERAGE_INCOMPLETE", "positive control: a NEW scan sees the commit");
    }

    [RequiresFleetCoverageDatabaseFact]
    public async Task TheScanWritesNothing_NoAudit_NoHistory_NoGeneration_NoUpdatedAt()
    {
        await ResetFleetAsync();
        await SeedMixedFleetAsync();
        var before = await FingerprintAsync();

        await RunAsync(["fleet-coverage"], fleet: AdminCs);
        await RunAsync(["fleet-coverage"], fleet: ApiCs);

        (await FingerprintAsync()).Should().Be(before);
    }

    // ── Projection privacy and code evolution, on real serialized snapshots ─────────

    [RequiresFleetCoverageDatabaseFact]
    public async Task TheOdooScanRead_LoadsOnlyThePlanKeys_OfTheLatestSnapshot()
    {
        await ResetFleetAsync();
        await SeedOrgsAsync();
        await SeedConnectorAsync(Id(0xf1), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SaveSnapshotAsync(Id(0xf1), OrgA, "success", ("sale.order", true, true), (ModelCanary, false, true));

        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();
        await using var tx = await PostgresDeclarationReader.BeginReadOnlyTransactionAsync(conn);
        var snapshot = await new OdooDiscoveryReadOnlyScanReader(conn, tx).GetLatestSnapshotAsync(OrgA.ToString(), Id(0xf1));

        var models = snapshot!.SyncPlan.Domains.SelectMany(d => d.Models).ToList();
        models.Select(m => (m.Model, m.SyncEnabledRecommended, m.Accessible))
            .Should().Equal(("sale.order", true, true), (ModelCanary, false, true));
        models.Should().OnlyContain(m => m.AvailableFields.Count == 0 && m.MissingFields.Count == 0, "field lists never leave the database");
        snapshot.Modules.Should().BeEmpty();
        (await new OdooDiscoveryReadOnlyScanReader(conn, tx).GetLatestSnapshotAsync(OrgB.ToString(), Id(0xf1)))
            .Should().BeNull("the explicit organization predicate binds the row (RLS is bypassed by this identity)");
    }

    [RequiresFleetCoverageDatabaseFact]
    public async Task AnAdapterThatGainsAnEmittableType_FailsTheStoredFleet()
    {
        await ResetFleetAsync();
        await SeedOrgsAsync();
        await SeedConnectorAsync(Id(0xf2), OrgA, Odoo, ContractFixtures.Declaration(Fallback));

        var today = await FleetCoveragePreflight.ScanFleetAsync(AdminCs, DeclarationClassifier.ForRegisteredAdapters(),
            FleetCoveragePreflight.ProductionPlanSources);
        var evolved = await FleetCoveragePreflight.ScanFleetAsync(AdminCs, DeclarationClassifier.ForRegisteredAdapters(),
            (connection, transaction) => new ConnectorCurrentPlanCoverageSourceResolver(
            [
                new OdooCurrentPlanCoverageSource(new OdooDiscoveryReadOnlyScanReader(connection, transaction),
                    OdooAdapterEvolution.Widened("sale.order", "invoice_paid")),
                new BusinessCentralCurrentPlanCoverageSource(),
            ]));

        today.Single().CoverageStatus.Should().Be(CoverageStatus.Covered);
        evolved.Single().CoverageStatus.Should().Be(CoverageStatus.CoverageIncomplete);
        evolved.Single().MissingEventTypes.Should().Equal("invoice_paid");
    }

    // ── fixture ─────────────────────────────────────────────────────────────────────

    private static string ApiCs => RlsHarnessEnvironment.ApiConnectionString!;
    private static string AdminCs => RlsHarnessEnvironment.AdminConnectionString!;

    private static string[] ProductTypes()
        => [.. OdooProducibleEventTypes.ForFrozenPlan(["product.product"]).Producible.EventTypes!.Order(StringComparer.Ordinal)];

    private static string BcConfig(bool sales, bool ledger)
        => $"{{\"sync_sales_orders\":{(sales ? "true" : "false")},\"sync_inventory_ledger_entries\":{(ledger ? "true" : "false")},\"environment_name\":\"{ConfigurationCanary}\"}}";

    private static async Task SeedMixedFleetAsync()
    {
        await SeedOrgsAsync();
        var both = OdooProducibleEventTypes.ForFrozenPlan(["sale.order", "product.product"]).Producible.EventTypes!.ToArray();

        await SeedConnectorAsync(Id(0xa1), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SeedConnectorAsync(Id(0xa2), OrgA, Odoo, ContractFixtures.Declaration(both));
        await SaveSnapshotAsync(Id(0xa2), OrgA, "success", ("sale.order", true, true), ("product.product", true, true));
        await SeedConnectorAsync(Id(0xa3), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SaveSnapshotAsync(Id(0xa3), OrgA, "success", ("sale.order", true, true), ("product.product", true, true));
        await SeedConnectorAsync(Id(0xa4), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SaveSnapshotAsync(Id(0xa4), OrgA, "success", ("sale.order", true, true), (ModelCanary, true, true));
        await SeedConnectorAsync(Id(0xa5), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SaveSnapshotAsync(Id(0xa5), OrgA, "success", ("product.product", true, true));
        await SaveSnapshotAsync(Id(0xa5), OrgA, "failed", ("product.product", true, true));
        await SeedConnectorAsync(Id(0xa6), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SaveSnapshotAsync(Id(0xa6), OrgA, "success", ("sale.order", true, true), ("product.product", true, true));
        await SaveSnapshotAsync(Id(0xa6), OrgA, "success", ("sale.order", true, true));
        await SeedConnectorAsync(Id(0xa7), OrgA, Odoo, ContractFixtures.Declaration(Fallback));
        await SaveSnapshotAsync(Id(0xa7), OrgA, "success", ("sale.order", true, true), ("product.product", true, false));

        await SeedConnectorAsync(Id(0xb1), OrgB, Bc, ContractFixtures.Declaration(BcBoth), configuration: BcConfig(true, false));
        await SeedConnectorAsync(Id(0xb2), OrgB, Bc, ContractFixtures.Declaration(BcBoth), configuration: BcConfig(false, true));
        await SeedConnectorAsync(Id(0xb3), OrgB, Bc, ContractFixtures.Declaration(BcBoth), configuration: BcConfig(true, true));
        await SeedConnectorAsync(Id(0xb4), OrgB, Odoo, ContractFixtures.StringEntry);
        await SeedConnectorAsync(Id(0xb5), OrgB, "d4test", ContractFixtures.EmptyArray, enabled: false);
        await SeedConnectorAsync(Id(0xb6), OrgB, Odoo,
            $"[{{\"event_type\":\"sale_order_created\",\"default_category\":\"{MetadataCanary}\"}}]", enabled: false);
    }

    private static async Task SeedOrgsAsync()
    {
        foreach (var org in new[] { OrgA, OrgB })
        {
            await AdminExecAsync(@"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', p.id FROM tenant_plans p ORDER BY p.id LIMIT 1
                ON CONFLICT (id) DO NOTHING",
                ("id", org), ("name", $"Fleet Coverage Org {org.ToString()[^2..]}"), ("slug", $"fleet-coverage-{org.ToString()[^2..]}"));
        }
    }

    private static Task SeedConnectorAsync(Guid id, Guid org, string source, string declaration,
        bool enabled = true, string configuration = "{}")
        => AdminExecAsync(@"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref, auth_method, transport_mode,
                 polling_interval_sec, event_type_definitions, configuration, configuration_schema_version,
                 configuration_revision, ues_mapping, retry_policy, rate_limit_policy, version, enabled)
            VALUES
                (@id, @org, 'erp', @source, @cref, 'api_key', 'polling', 300, @decl::jsonb, @config::jsonb,
                 CASE WHEN @config::jsonb = '{}'::jsonb THEN NULL ELSE @schema END,
                 CASE WHEN @config::jsonb = '{}'::jsonb THEN 0 ELSE 1 END,
                 @mapping::jsonb, '{}'::jsonb, '{}'::jsonb, '1.0', @enabled)",
            ("id", id), ("org", org), ("source", source), ("cref", $"vault:secret/{CredentialCanary}/{id}"),
            ("decl", declaration), ("config", configuration),
            ("schema", BusinessCentralConfigurationProvider.CurrentSchemaVersion),
            ("mapping", $"{{\"{MappingCanary}\":{{\"k\":\"v\"}}}}"), ("enabled", enabled));

    /// <summary>A real snapshot, serialized by the production repository (so the projection reads the real shape).</summary>
    private static async Task SaveSnapshotAsync(Guid connector, Guid org, string status,
        params (string Model, bool Recommended, bool Accessible)[] models)
    {
        await Task.Delay(5);   // strictly increasing discovered_at
        await new PostgresOdooDiscoveryRepository(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Postgres"] = AdminCs }).Build())
            .SaveSnapshotAsync(new OdooDiscoverySnapshot
            {
                SnapshotId = Guid.NewGuid(),
                OrganizationId = org.ToString(),
                ConnectorId = connector.ToString(),
                Status = status,
                DiscoveredAt = DateTimeOffset.UtcNow,
                Modules = [ModelCanary],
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
                                SyncEnabledRecommended = m.Recommended, AvailableFields = ["id", FieldCanary],
                                MissingFields = [FieldCanary],
                            }).ToList(),
                        },
                    ],
                },
            });
    }

    /// <summary>The disposable fleet is reset wholesale — only ever in the dedicated database (see the attribute).</summary>
    private static Task ResetFleetAsync()
        => AdminExecAsync("TRUNCATE connector_event_type_declaration_generations, odoo_discovery_snapshots, connectors CASCADE");

    private static Task<string> FingerprintAsync()
        => AdminScalarAsync<string>(@"
            SELECT (SELECT count(*) FROM audit_log)::text
                || '|' || (SELECT count(*) FROM connector_event_type_declaration_generations)::text
                || '|' || (SELECT count(*) FROM odoo_discovery_snapshots)::text
                || '|' || (SELECT string_agg(id::text || ':' || event_type_fence_generation || ':' || updated_at::text
                                             || ':' || enabled || ':' || health_status, ',' ORDER BY id) FROM connectors)");

    /// <summary>A plan source that runs <paramref name="interleave"/> once, before its first observation.</summary>
    private sealed class InterleavingSource(IConnectorCurrentPlanCoverageSource inner, Func<Task> interleave) : IConnectorCurrentPlanCoverageSource
    {
        private bool _done;
        public string SourceSystem => inner.SourceSystem;

        public async Task<ConnectorCurrentPlanObservation> ObserveCurrentNormalPlanAsync(ConnectorCurrentPlanFacts facts, CancellationToken ct = default)
        {
            if (!_done) { _done = true; await interleave(); }
            return await inner.ObserveCurrentNormalPlanAsync(facts, ct);
        }
    }

    private sealed record Run(int Exit, string Stdout, string Stderr);

    private static async Task<Run> RunAsync(string[] args, string? tenant = null, string? fleet = null)
    {
        var environment = new Dictionary<string, string?>
        {
            [PreflightCommand.TenantConnectionVariable] = tenant,
            [PreflightCommand.FleetConnectionVariable] = fleet,
        };
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await PreflightCommand.RunAsync(args, v => environment.GetValueOrDefault(v), stdout, stderr);
        return new Run(exit, stdout.ToString(), stderr.ToString());
    }

    private static SortedDictionary<(Guid Org, Guid Id), string[]> Rows(string stdout)
    {
        var rows = new SortedDictionary<(Guid, Guid), string[]>();
        var order = new List<(Guid, Guid)>();
        foreach (var f in stdout.Split('\n', StringSplitOptions.TrimEntries).Select(l => l.Split('\t'))
                     .Where(f => f.Length == 10 && Guid.TryParse(f[0], out _)))
        {
            var key = (Guid.Parse(f[1]), Guid.Parse(f[0]));
            order.Add(key);
            rows[key] = f;
        }
        order.Should().Equal(order.OrderBy(k => k.Item1).ThenBy(k => k.Item2), "the report is ordered by organization, then connector");
        return rows;
    }

    /// <summary>source_system, enabled, declaration_status, coverage_status, declared, producible, missing count, missing.</summary>
    private static string[] Status(SortedDictionary<(Guid Org, Guid Id), string[]> rows, int n)
        => rows.Single(r => r.Key.Id == Id(n)).Value[2..];

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<long> AdminCountAsync(string sql) => await AdminScalarAsync<long>(sql);

    private static async Task<T> AdminScalarAsync<T>(string sql)
    {
        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task AdminExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }
}

/// <summary>
/// Runs only when BOTH real-RLS connections are set AND they target a database dedicated to the fleet coverage suite
/// (name ending in <c>fleet_coverage_rls_test</c>), because that suite resets the whole connector fleet.
/// </summary>
public sealed class RequiresFleetCoverageDatabaseFactAttribute : FactAttribute
{
    public const string RequiredDatabaseSuffix = "fleet_coverage_rls_test";

    public RequiresFleetCoverageDatabaseFactAttribute()
    {
        var reason = RlsHarnessEnvironment.ApiSkipReason ?? RlsHarnessEnvironment.AdminSkipReason;
        if (reason is null)
        {
            foreach (var cs in new[] { RlsHarnessEnvironment.ApiConnectionString, RlsHarnessEnvironment.AdminConnectionString })
            {
                var db = new NpgsqlConnectionStringBuilder(cs).Database ?? "";
                if (!db.EndsWith(RequiredDatabaseSuffix, StringComparison.Ordinal))
                    reason = $"The fleet coverage suite resets the whole fleet and runs only in a database ending in '{RequiredDatabaseSuffix}'.";
            }
        }
        if (reason is not null) Skip = reason;
    }
}
