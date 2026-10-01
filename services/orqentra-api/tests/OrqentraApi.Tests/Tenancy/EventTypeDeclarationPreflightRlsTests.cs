using FluentAssertions;
using Npgsql;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Tests.Connectors;
using OrqentraTools.EventTypeDeclarationPreflight;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// The event-type declaration preflight tool against a REAL disposable PostgreSQL: tenant mode as the
/// restricted API role under Row-Level Security, fleet mode as the disposable admin identity, the
/// explicitly READ ONLY transaction both run inside, and zero leakage of anything stored.
///
/// The rows below are malformed ON PURPOSE, spelled through <see cref="ContractFixtures"/>: this suite
/// is the one place connector rows with broken event-type contracts are meant to exist.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class EventTypeDeclarationPreflightRlsTests
{
    private static readonly Guid OrgA = new("e7e70000-0000-4000-8000-0000000000a1");       // every status
    private static readonly Guid OrgB = new("e7e70000-0000-4000-8000-0000000000b2");       // all VALID, canaries
    private static readonly Guid OrgEmpty = new("e7e70000-0000-4000-8000-0000000000c3");   // no connectors

    private const string CredentialCanary = "CANARY-CREDENTIAL-REF-9d41";
    private const string ConfigurationCanary = "CANARY-CONFIGURATION-9d41";
    private const string MappingCanary = "CANARY-UES-MAPPING-9d41";
    private const string RawCanary = "CANARY-RAW-DECLARATION-9d41";
    private const string TypeCanary = "CANARY_UNKNOWN_TYPE_9d41";

    private static readonly string[] Canaries = [CredentialCanary, ConfigurationCanary, MappingCanary, RawCanary, TypeCanary];

    private sealed record Seed(Guid Id, Guid Org, string Source, string? Declaration, bool Enabled,
                               string Status, string Entries, string UnknownTypes, string MissingRequired);

    private static readonly string Odoo = OdooConnectorAdapter.OdooSourceSystem;
    private static readonly string Bc = BusinessCentralSourceIdentity.SourceSystem;
    private static readonly string SaleOrderCreated = OdooEventTypes.SaleOrderCreated.EventType;
    private static readonly string SalesOrderUpserted = BusinessCentralEventTypes.SalesOrderUpsertedDefinition.EventType;
    private static readonly string InventoryUpserted = BusinessCentralEventTypes.InventoryLedgerEntryUpsertedDefinition.EventType;
    private static readonly string WrongCase = char.ToUpperInvariant(SaleOrderCreated[0]) + SaleOrderCreated[1..];

    private static readonly Seed[] Rows =
    [
        new(Id(0xa1), OrgA, Odoo, ContractFixtures.Declaration(SaleOrderCreated), true, "VALID", "1", "0", "0"),
        new(Id(0xa2), OrgA, Odoo, ContractFixtures.EmptyArray, true, "LEGACY_EMPTY", "0", "0", "0"),
        new(Id(0xa3), OrgA, Odoo, null /* column omitted: the '{}' default */, true, "MALFORMED", "n/a", "n/a", "n/a"),
        new(Id(0xa4), OrgA, Odoo, ContractFixtures.Declaration(WrongCase), true, "LEGACY_UNKNOWN", "1", "1", "0"),
        new(Id(0xa5), OrgA, Bc, ContractFixtures.Declaration(SalesOrderUpserted, InventoryUpserted), true, "VALID", "2", "0", "0"),
        new(Id(0xa6), OrgA, Bc, ContractFixtures.Declaration(SalesOrderUpserted), true, "LEGACY_MISSING_REQUIRED", "1", "0", "1"),
        new(Id(0xa7), OrgA, "d4test", ContractFixtures.EmptyArray, false, "UNKNOWN_ADAPTER", "0", "n/a", "n/a"),
        new(Id(0xa8), OrgA, "rehearsal_fixture", ContractFixtures.Declaration(SaleOrderCreated), false, "UNKNOWN_ADAPTER", "1", "n/a", "n/a"),
        new(Id(0xa9), OrgA, Odoo, $"[{{\"event_type\":\"{TypeCanary}\"}},\"{RawCanary}\"]", true, "MALFORMED", "2", "1", "0"),
        new(Id(0xb1), OrgB, Odoo, ContractFixtures.Declaration(SaleOrderCreated), true, "VALID", "1", "0", "0"),
        new(Id(0xb2), OrgB, Bc, ContractFixtures.Declaration(InventoryUpserted, SalesOrderUpserted), true, "VALID", "2", "0", "0"),
    ];

    private static Guid Id(int n) => new($"e7e7c000-0000-4000-8000-0000000000{n:x2}");

    // ── Tenant mode ────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TenantMode_SeesOnlyItsOwnTenant_AndClassifiesEveryRow()
    {
        await WithSeedAsync(async () =>
        {
            (await AdminCountAsync(OrgB)).Should().Be(2, "non-vacuity: the other tenant's rows exist");

            var run = await RunAsync(["--org", OrgA.ToString()], tenant: ApiCs);

            run.Exit.Should().Be(PreflightCommand.ExitNonValidFound);
            AssertRows(run.Stdout, Rows.Where(r => r.Org == OrgA), exact: true);
            run.Stdout.Should().NotContain(OrgB.ToString(), "Row-Level Security confines tenant mode to one tenant");
            AssertNoLeak(run);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TenantMode_OnAnAllValidTenant_ExitsZero_WithoutLeakingAnyCanary()
    {
        await WithSeedAsync(async () =>
        {
            var run = await RunAsync(["--org", OrgB.ToString()], tenant: ApiCs);

            run.Exit.Should().Be(PreflightCommand.ExitAllValid);
            AssertRows(run.Stdout, Rows.Where(r => r.Org == OrgB), exact: true);
            run.Stdout.Should().Contain("result: COMPATIBLE");
            AssertNoLeak(run);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TenantMode_OnATenantWithNoConnectors_CompletesWithZeroRows_AndExitsZero()
    {
        await WithSeedAsync(async () =>
        {
            var run = await RunAsync(["--org", OrgEmpty.ToString()], tenant: ApiCs);

            run.Exit.Should().Be(PreflightCommand.ExitAllValid);
            ParseRows(run.Stdout).Should().BeEmpty();
            run.Stdout.Should().Contain("summary rows=0 ").And.Contain("result: COMPATIBLE");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TenantMode_RunsAsTheRestrictedApiRole()
    {
        await using var conn = new NpgsqlConnection(ApiCs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT session_user::text, current_user::text, r.rolsuper, r.rolbypassrls " +
            "FROM pg_roles r WHERE r.rolname = current_user", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        reader.GetString(0).Should().Be("orqentra_api");
        reader.GetString(1).Should().Be("orqentra_api");
        reader.GetBoolean(2).Should().BeFalse("rolsuper");
        reader.GetBoolean(3).Should().BeFalse("rolbypassrls");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TenantMode_RefusesAPrivilegedIdentity()
    {
        await WithSeedAsync(async () =>
        {
            var run = await RunAsync(["--org", OrgA.ToString()], tenant: AdminCs);

            run.Exit.Should().Be(PreflightCommand.ExitFailure,
                "a privileged identity is not scoped by Row-Level Security, so its tenant scan proves nothing");
            run.Stdout.Should().BeEmpty();
            AssertNoLeak(run);
        });
    }

    // ── Fleet mode ─────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task FleetMode_ScansEveryTenant_AndNeverInterpretsAnUnknownAdapter()
    {
        await WithSeedAsync(async () =>
        {
            var run = await RunAsync(["fleet"], fleet: AdminCs);

            run.Exit.Should().Be(PreflightCommand.ExitNonValidFound);
            // The disposable database may hold other rows; every seeded one must be present and right.
            AssertRows(run.Stdout, Rows, exact: false);
            AssertNoLeak(run);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task FleetMode_RefusesARestrictedIdentity_RatherThanReportAFalseAllValid()
    {
        await WithSeedAsync(async () =>
        {
            // Non-vacuity: without a tenant context the restricted role sees no connector at all — which
            // is exactly the empty scan fleet mode must never report as COMPATIBLE.
            await using (var conn = new NpgsqlConnection(ApiCs))
            {
                await conn.OpenAsync();
                await using var count = new NpgsqlCommand("SELECT count(*) FROM connectors", conn);
                ((long)(await count.ExecuteScalarAsync())!).Should().Be(0);
            }

            var run = await RunAsync(["fleet"], fleet: ApiCs);

            run.Exit.Should().Be(PreflightCommand.ExitFailure);
            run.Stdout.Should().BeEmpty();
        });
    }

    // ── READ ONLY ──────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData("api")]
    [InlineData("admin")]
    public async Task TheScanTransaction_IsReadOnly_AndPostgresRefusesAWriteInsideIt(string identity)
    {
        await WithSeedAsync(async () =>
        {
            await using var conn = new NpgsqlConnection(identity == "api" ? ApiCs : AdminCs);
            await conn.OpenAsync();

            await using (var tx = await PostgresDeclarationReader.BeginReadOnlyTransactionAsync(conn))
            {
                await using (var show = new NpgsqlCommand("SHOW transaction_read_only", conn, tx))
                    ((string)(await show.ExecuteScalarAsync())!).Should().Be("on");

                await using (var context = new NpgsqlCommand(
                    "SELECT set_config('app.current_organization_id', @org, true)", conn, tx))
                {
                    context.Parameters.AddWithValue("org", OrgA.ToString());
                    await context.ExecuteNonQueryAsync();
                }

                await using var write = new NpgsqlCommand(
                    "UPDATE connectors SET enabled = NOT enabled WHERE id = @id", conn, tx);
                write.Parameters.AddWithValue("id", Id(0xa1));
                var act = () => write.ExecuteNonQueryAsync();

                (await act.Should().ThrowAsync<PostgresException>())
                    .Which.SqlState.Should().Be(PostgresErrorCodes.ReadOnlySqlTransaction);
            }

            await using var check = new NpgsqlConnection(AdminCs);
            await check.OpenAsync();
            await using var enabled = new NpgsqlCommand("SELECT enabled FROM connectors WHERE id = @id", check);
            enabled.Parameters.AddWithValue("id", Id(0xa1));
            ((bool)(await enabled.ExecuteScalarAsync())!).Should().BeTrue("the refused write changed nothing");
        });
    }

    // ── helpers ────────────────────────────────────────────────────────────────────

    private static string ApiCs => RlsHarnessEnvironment.ApiConnectionString!;
    private static string AdminCs => RlsHarnessEnvironment.AdminConnectionString!;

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

    private static Dictionary<Guid, string[]> ParseRows(string stdout)
        => stdout.Split('\n', StringSplitOptions.TrimEntries)
            .Select(l => l.Split('\t'))
            .Where(f => f.Length == 10 && Guid.TryParse(f[0], out _))
            .ToDictionary(f => Guid.Parse(f[0]));

    private static void AssertRows(string stdout, IEnumerable<Seed> expected, bool exact)
    {
        var rows = ParseRows(stdout);
        var seeds = expected.ToList();

        foreach (var s in seeds)
        {
            rows.Should().ContainKey(s.Id);
            var f = rows[s.Id];
            var because = $"{s.Source} row {s.Id}";
            f[1].Should().Be(s.Org.ToString(), because);
            f[2].Should().Be(s.Source, because);
            f[3].Should().Be(s.Enabled ? "true" : "false", because);
            f[5].Should().Be(s.Entries, because);
            f[7].Should().Be(s.UnknownTypes, because);
            f[8].Should().Be(s.MissingRequired, because);
            f[9].Should().Be(s.Status, because);
        }

        if (exact) rows.Keys.Should().BeEquivalentTo(seeds.Select(s => s.Id));
    }

    private static void AssertNoLeak(Run run)
    {
        var output = run.Stdout + run.Stderr;
        output.Should().NotContainAny(Canaries);
        output.Should().NotContainAny(ApiCs, AdminCs, "Password=");
    }

    private static async Task<long> AdminCountAsync(Guid org)
    {
        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM connectors WHERE organization_id = @org", conn);
        cmd.Parameters.AddWithValue("org", org);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task WithSeedAsync(Func<Task> body)
    {
        await CleanupAsync();
        await SeedAsync();
        try
        {
            await body();
        }
        finally
        {
            await CleanupAsync();
        }
    }

    private static async Task SeedAsync()
    {
        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();

        foreach (var org in new[] { OrgA, OrgB, OrgEmpty })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id FROM organizations o LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            cmd.Parameters.AddWithValue("id", org);
            cmd.Parameters.AddWithValue("name", $"Preflight Fixture {org.ToString()[..8]}-{org.ToString()[^2..]}");
            cmd.Parameters.AddWithValue("slug", $"preflight-fixture-{org.ToString()[^2..]}");
            await cmd.ExecuteNonQueryAsync();
        }

        foreach (var row in Rows)
        {
            var declared = row.Declaration is not null;
            var canaried = row.Org == OrgB;
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                INSERT INTO connectors
                    (id, organization_id, connector_type, source_system, credential_ref, auth_method,
                     transport_mode, polling_interval_sec, {(declared ? "event_type_definitions, " : "")}
                     ues_mapping, retry_policy, rate_limit_policy, version, enabled,
                     configuration, configuration_schema_version)
                VALUES
                    (@id, @org, 'erp', @source, @cref, 'api_key',
                     'polling', 300, {(declared ? "@declaration::jsonb, " : "")}
                     @mapping::jsonb, '{{}}'::jsonb, '{{}}'::jsonb, '1.0', @enabled,
                     @configuration::jsonb, @schema)";
            cmd.Parameters.AddWithValue("id", row.Id);
            cmd.Parameters.AddWithValue("org", row.Org);
            cmd.Parameters.AddWithValue("source", row.Source);
            // A reference-shaped value, never a credential — and in the B rows a canary.
            cmd.Parameters.AddWithValue("cref", canaried
                ? $"vault:secret/orqentra/test/{CredentialCanary}/{row.Id}"
                : $"vault:secret/orqentra/test/organizations/{row.Org}/connectors/{row.Id}");
            if (declared) cmd.Parameters.AddWithValue("declaration", row.Declaration!);
            cmd.Parameters.AddWithValue("mapping", canaried ? $"{{\"{MappingCanary}\":{{\"a\":\"b\"}}}}" : "{}");
            cmd.Parameters.AddWithValue("enabled", row.Enabled);
            cmd.Parameters.AddWithValue("configuration", canaried ? $"{{\"note\":\"{ConfigurationCanary}\"}}" : "{}");
            cmd.Parameters.AddWithValue("schema", canaried ? 1 : (object)DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync()
    {
        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();

        await using (var cmd = new NpgsqlCommand("DELETE FROM connector_event_type_declaration_generations WHERE organization_id = ANY(@orgs); DELETE FROM connectors WHERE organization_id = ANY(@orgs)", conn))
        {
            cmd.Parameters.AddWithValue("orgs", new[] { OrgA, OrgB, OrgEmpty });
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = new NpgsqlCommand("DELETE FROM organizations WHERE id = ANY(@orgs)", conn))
        {
            cmd.Parameters.AddWithValue("orgs", new[] { OrgA, OrgB, OrgEmpty });
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
