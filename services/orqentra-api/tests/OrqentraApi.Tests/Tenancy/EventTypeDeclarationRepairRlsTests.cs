using System.Text.Json;
using FluentAssertions;
using Npgsql;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Tests.Connectors;
using OrqentraTools.EventTypeDeclarationPreflight;
using OrqentraTools.EventTypeDeclarationRepair;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// The event-type declaration repair tool against a REAL disposable PostgreSQL, as the restricted
/// <c>orqentra_api</c> role: dry run writes nothing, the repair writes exactly one column of exactly one
/// row under RLS, the expected-state fence refuses a moved discovery snapshot / revision / declaration,
/// privileged identities (including a SET ROLE from a superuser) are refused, another tenant's connector
/// is unreachable, and the repair never outlives its audit row.
///
/// The target rows start with the legacy '[]' declaration ON PURPOSE, spelled through
/// <see cref="ContractFixtures"/>.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class EventTypeDeclarationRepairRlsTests
{
    private static readonly Guid OrgA = new("e8e80000-0000-4000-8000-0000000000a1");
    private static readonly Guid OrgB = new("e8e80000-0000-4000-8000-0000000000b2");
    private static readonly Guid Target = new("e8e8c000-0000-4000-8000-0000000000a1");       // GenericActive, '[]'
    private static readonly Guid Pending = new("e8e8c000-0000-4000-8000-0000000000a2");      // RecoveryRequired, '[]'
    private static readonly Guid Foreign = new("e8e8c000-0000-4000-8000-0000000000b1");      // org B, '[]'
    private static readonly Guid SnapshotOld = new("e8e85000-0000-4000-8000-0000000000a1");

    private const string CredentialCanary = "CANARY-REPAIR-CREDENTIAL-7c2d";
    private const string ConfigurationCanary = "CANARY-REPAIR-CONFIGURATION-7c2d";
    private const string MappingCanary = "CANARY-REPAIR-UES-MAPPING-7c2d";
    private static readonly string[] Canaries = [CredentialCanary, ConfigurationCanary, MappingCanary];

    private static readonly string[] Approved =
    [
        OdooEventTypes.SaleOrderCreated.EventType,
        OdooEventTypes.SaleOrderConfirmed.EventType,
        OdooEventTypes.InvoicePaid.EventType,
    ];

    // ── Posture ────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public Task TheRepairIdentity_IsTheRestrictedApiRole() => GenericPersistenceRlsFixture.AssertRestrictedRoleAsync();

    // ── Dry run ────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ADryRun_ReportsTheFence_AndWritesNothing()
    {
        await WithSeedAsync(async () =>
        {
            var before = await RowAsync(Target);

            var run = await RunAsync(["dry-run", .. Base(Target, OrgA)], ApiCs);

            run.Exit.Should().Be(RepairCommand.ExitSuccess, run.Stdout + run.Stderr);
            Field(run.Stdout, "outcome").Should().Be("ELIGIBLE");
            Field(run.Stdout, "current_status").Should().Be("LEGACY_EMPTY");
            Field(run.Stdout, "latest_discovery_snapshot").Should().Be(SnapshotOld.ToString());
            Field(run.Stdout, "ownership_state").Should().Be("GenericActive");
            (await RowAsync(Target)).Should().Be(before, "a dry run writes nothing");
            (await AuditCountAsync(Target)).Should().Be(0);
            AssertNoLeak(run);
        });
    }

    // ── The repair ─────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TheRepair_WritesOnlyTheDeclaration_WithCatalogMetadata_AndExactlyOneAuditRow()
    {
        await WithSeedAsync(async () =>
        {
            var before = await RowAsync(Target);
            var generationBefore = await AdminScalarAsync<long>("SELECT event_type_fence_generation FROM connectors WHERE id = @id", ("id", Target));
            var fence = await FenceFromDryRunAsync(Target, OrgA);

            var run = await RunAsync(["repair", "--yes", .. Base(Target, OrgA), .. fence], ApiCs);

            run.Exit.Should().Be(RepairCommand.ExitSuccess, run.Stdout + run.Stderr);
            Field(run.Stdout, "outcome").Should().Be("REPAIRED");
            (await RowAsync(Target)).Should().Be(before, "every column except event_type_definitions is untouched");

            // V042 (H1c-F2): the database fences every writer, the repair tool included. Replacing an unusable
            // declaration is never a widening, so the generation advances by exactly one and the new generation's
            // history row carries the repaired declaration.
            (await AdminScalarAsync<long>("SELECT event_type_fence_generation FROM connectors WHERE id = @id", ("id", Target)))
                .Should().Be(generationBefore + 1);
            (await AdminScalarAsync<bool>(
                "SELECT h.event_type_definitions = c.event_type_definitions FROM connectors c JOIN connector_event_type_declaration_generations h " +
                "ON h.organization_id = c.organization_id AND h.connector_id = c.id AND h.fence_generation = c.event_type_fence_generation " +
                "AND h.superseded_at IS NULL WHERE c.id = @id", ("id", Target))).Should().BeTrue();

            var stored = await DeclarationAsync(Target);
            DeclarationClassifier.ForRegisteredAdapters().Classify("odoo", stored).Status.Should().Be(DeclarationStatus.Valid);
            var expected = RepairPlanner.BuildDeclaration(OdooEventTypes.All, Approved);
            (await JsonbEqualAsync(stored!, expected)).Should().BeTrue("the stored value is exactly the catalog-built declaration");

            (await AuditCountAsync(Target)).Should().Be(1);
            var audit = await AuditChangesAsync(Target);
            audit.Should().NotContainAny(Canaries);
            using var changes = JsonDocument.Parse(audit);
            changes.RootElement.GetProperty("discovery_snapshot_id").GetString().Should().Be(SnapshotOld.ToString());
            AssertNoLeak(run);

            // A second repair of the now-VALID row is refused — replacing a valid contract is registration's job.
            var again = await RunAsync(["repair", "--yes", .. Base(Target, OrgA), .. await FenceFromDryRunAsync(Target, OrgA, expectEligible: false)], ApiCs);
            again.Exit.Should().Be(RepairCommand.ExitRefused);
            (await AuditCountAsync(Target)).Should().Be(1);
        });
    }

    // ── The expected-state fence under a real database ─────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ANewerDiscoverySnapshot_AfterTheDryRun_RefusesTheRepair()
    {
        await WithSeedAsync(async () =>
        {
            var fence = await FenceFromDryRunAsync(Target, OrgA);
            await AdminAsync(
                "INSERT INTO odoo_discovery_snapshots (organization_id, connector_id, status, discovered_at) " +
                "VALUES (@org, @id, 'success', now())", ("org", OrgA), ("id", Target));
            var before = await RowAsync(Target);

            var run = await RunAsync(["repair", "--yes", .. Base(Target, OrgA), .. fence], ApiCs);

            run.Exit.Should().Be(RepairCommand.ExitRefused);
            Field(run.Stdout, "fence.discovery_snapshot").Should().Be("MISMATCH");
            (await DeclarationAsync(Target)).Should().Be("[]");
            (await RowAsync(Target)).Should().Be(before);
            (await AuditCountAsync(Target)).Should().Be(0);
        });
    }

    [RequiresBothRlsConnectionsTheory]
    [InlineData("--expect-configuration-revision", "9")]
    [InlineData("--expect-declaration-sha256", "0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("--expect-snapshot", "none")]
    public async Task AnyOtherFenceMismatch_RefusesTheRepair(string option, string value)
    {
        await WithSeedAsync(async () =>
        {
            var fence = await FenceFromDryRunAsync(Target, OrgA);
            var index = Array.IndexOf(fence, option);
            fence[index + 1] = value;

            var run = await RunAsync(["repair", "--yes", .. Base(Target, OrgA), .. fence], ApiCs);

            run.Exit.Should().Be(RepairCommand.ExitRefused, option);
            (await DeclarationAsync(Target)).Should().Be("[]");
            (await AuditCountAsync(Target)).Should().Be(0);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task APendingSecretMutation_IsRefused()
    {
        await WithSeedAsync(async () =>
        {
            var fence = await FenceFromDryRunAsync(Pending, OrgA, expectEligible: false);
            var run = await RunAsync(["repair", "--yes", .. Base(Pending, OrgA), .. fence], ApiCs);

            run.Exit.Should().Be(RepairCommand.ExitRefused);
            Field(run.Stdout, "ownership_state").Should().Be("RecoveryRequired");
            (await DeclarationAsync(Pending)).Should().Be("[]");
            (await AuditCountAsync(Pending)).Should().Be(0);
        });
    }

    // ── Tenant isolation ───────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenantsConnector_IsUnreachable_AndIndistinguishableFromAbsent()
    {
        await WithSeedAsync(async () =>
        {
            var fence = await FenceFromDryRunAsync(Foreign, OrgB);

            var crossTenant = await RunAsync(["repair", "--yes", .. Base(Foreign, OrgA), .. fence], ApiCs);
            var absent = await RunAsync(["repair", "--yes", .. Base(Guid.NewGuid(), OrgA), .. fence], ApiCs);

            crossTenant.Exit.Should().Be(RepairCommand.ExitRefused);
            Field(crossTenant.Stdout, "outcome").Should().Be("NOT_FOUND");
            Field(crossTenant.Stdout, "reason").Should().Be(Field(absent.Stdout, "reason"),
                "another tenant's connector must be indistinguishable from one that does not exist");
            (await DeclarationAsync(Foreign)).Should().Be("[]");
            (await AuditCountAsync(Foreign)).Should().Be(0);

            // Inside its own tenant the same connector is repairable — non-vacuity for the refusal above.
            var ownTenant = await RunAsync(["repair", "--yes", .. Base(Foreign, OrgB), .. fence], ApiCs);
            ownTenant.Exit.Should().Be(RepairCommand.ExitSuccess, ownTenant.Stdout + ownTenant.Stderr);
        });
    }

    // ── Identity ───────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData("owner")]
    [InlineData("set-role")]
    public async Task APrivilegedIdentity_IsRefused_EvenBehindSetRole(string identity)
    {
        await WithSeedAsync(async () =>
        {
            var fence = await FenceFromDryRunAsync(Target, OrgA);
            var cs = identity == "owner" ? AdminCs : AdminCs.TrimEnd(';') + ";Options=-c role=orqentra_api";

            var run = await RunAsync(["repair", "--yes", .. Base(Target, OrgA), .. fence], cs);

            run.Exit.Should().Be(RepairCommand.ExitFailure, identity);
            run.Stdout.Should().BeEmpty();
            (await DeclarationAsync(Target)).Should().Be("[]");
            (await AuditCountAsync(Target)).Should().Be(0);
            AssertNoLeak(run);
        });
    }

    // ── Audit atomicity ────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsTheory]
    [InlineData("raise")]
    [InlineData("swallow")]
    public async Task ARepairNeverOutlivesItsAuditRow(string failure)
    {
        await WithSeedAsync(async () =>
        {
            var fence = await FenceFromDryRunAsync(Target, OrgA);
            var body = failure == "raise"
                ? "RAISE EXCEPTION 'audit blocked by test';"
                : "RETURN NULL;";   // silently skips the row: zero rows, no exception
            await AdminAsync($@"
                CREATE FUNCTION repair_test_audit_block() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF NEW.resource_id = '{Target}' THEN {body} END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER repair_audit_block BEFORE INSERT ON audit_log
                    FOR EACH ROW EXECUTE FUNCTION repair_test_audit_block();");
            try
            {
                var run = await RunAsync(["repair", "--yes", .. Base(Target, OrgA), .. fence], ApiCs);

                run.Exit.Should().Be(RepairCommand.ExitFailure, failure);
                (await DeclarationAsync(Target)).Should().Be("[]", "{0}: the declaration update rolled back", failure);
            }
            finally
            {
                await AdminAsync("DROP TRIGGER IF EXISTS repair_audit_block ON audit_log; DROP FUNCTION IF EXISTS repair_test_audit_block();");
            }
        });
    }

    // ── helpers ────────────────────────────────────────────────────────────────────

    private static string ApiCs => RlsHarnessEnvironment.ApiConnectionString!;
    private static string AdminCs => RlsHarnessEnvironment.AdminConnectionString!;

    private sealed record Run(int Exit, string Stdout, string Stderr);

    private static string[] Base(Guid connector, Guid org) =>
        ["--org", org.ToString(), "--connector", connector.ToString(), "--event-types", string.Join(',', Approved)];

    private static async Task<Run> RunAsync(string[] args, string connectionString)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await RepairCommand.RunAsync(
            args, v => v == RepairCommand.ConnectionVariable ? connectionString : null, stdout, stderr);
        return new Run(exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>The fence exactly as an operator would take it: from a fresh dry run's report.</summary>
    private static async Task<string[]> FenceFromDryRunAsync(Guid connector, Guid org, bool expectEligible = true)
    {
        var dry = await RunAsync(["dry-run", .. Base(connector, org)], ApiCs);
        if (expectEligible)
            dry.Exit.Should().Be(RepairCommand.ExitSuccess, dry.Stdout + dry.Stderr);
        return
        [
            "--expect-snapshot", Field(dry.Stdout, "latest_discovery_snapshot"),
            "--expect-configuration-revision", Field(dry.Stdout, "configuration_revision"),
            "--expect-declaration-sha256", Field(dry.Stdout, "current_declaration_sha256"),
        ];
    }

    private static string Field(string stdout, string name)
        => stdout.Split('\n', StringSplitOptions.TrimEntries)
            .Single(l => l.StartsWith(name + ": ", StringComparison.Ordinal))[(name.Length + 2)..];

    private static void AssertNoLeak(Run run)
    {
        (run.Stdout + run.Stderr).Should().NotContainAny(Canaries);
        (run.Stdout + run.Stderr).Should().NotContainAny(ApiCs, AdminCs, "Password=");
    }

    /// <summary>Every column EXCEPT the declaration and the trigger-maintained updated_at.</summary>
    private static Task<string?> RowAsync(Guid id) => AdminScalarAsync<string>(
        "SELECT (to_jsonb(c) - 'event_type_definitions' - 'updated_at' - 'event_type_fence_generation')::text FROM connectors c WHERE id = @id", ("id", id));

    private static Task<string?> DeclarationAsync(Guid id) => AdminScalarAsync<string>(
        "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", id));

    private static async Task<bool> JsonbEqualAsync(string a, string b)
        => (await AdminScalarAsync<bool>("SELECT @a::jsonb = @b::jsonb", ("a", a), ("b", b)));

    private static async Task<long> AuditCountAsync(Guid id)
        => await AdminScalarAsync<long>(
            "SELECT count(*) FROM audit_log WHERE resource_id = @id AND action = @action",
            ("id", id.ToString()), ("action", DeclarationRepairer.AuditAction));

    private static async Task<string> AuditChangesAsync(Guid id)
        => (await AdminScalarAsync<string>(
            "SELECT changes::text FROM audit_log WHERE resource_id = @id AND action = @action",
            ("id", id.ToString()), ("action", DeclarationRepairer.AuditAction)))!;

    private static async Task<T?> AdminScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        var result = await cmd.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    private static async Task AdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(AdminCs);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task WithSeedAsync(Func<Task> body)
    {
        await CleanupAsync();
        await SeedAsync();
        try { await body(); }
        finally { await CleanupAsync(); }
    }

    private static async Task SeedAsync()
    {
        foreach (var org in new[] { OrgA, OrgB })
        {
            await AdminAsync(@"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id FROM organizations o LIMIT 1
                ON CONFLICT (id) DO NOTHING",
                ("id", org), ("name", $"Repair Fixture {org.ToString()[^2..]}"), ("slug", $"repair-fixture-{org.ToString()[^2..]}"));
        }

        // GenericActive: verified current revision, current schema, no pending mutation.
        await InsertConnectorAsync(Target, OrgA, revision: 1, verified: 1, pending: false);
        // RecoveryRequired: a pending secret mutation (V036/V037 pairing constraints satisfied).
        await InsertConnectorAsync(Pending, OrgA, revision: 2, verified: 1, pending: true);
        await InsertConnectorAsync(Foreign, OrgB, revision: 1, verified: 1, pending: false);

        foreach (var (id, org) in new[] { (Target, OrgA), (Pending, OrgA), (Foreign, OrgB) })
        {
            await AdminAsync(
                "INSERT INTO odoo_discovery_snapshots (snapshot_id, organization_id, connector_id, status, discovered_at) " +
                "VALUES (@snapshot, @org, @id, 'success', now() - interval '1 day')",
                ("snapshot", id == Target ? SnapshotOld : Guid.NewGuid()), ("org", org), ("id", id));
        }
    }

    private static Task InsertConnectorAsync(Guid id, Guid org, long revision, long verified, bool pending)
        => AdminAsync($@"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref, auth_method, transport_mode,
                 polling_interval_sec, event_type_definitions, ues_mapping, retry_policy, rate_limit_policy,
                 version, enabled, configuration, configuration_schema_version, configuration_revision,
                 verified_configuration_revision, pending_secret_mutation_id, pending_secret_mutation_started_at)
            VALUES
                (@id, @org, 'erp', 'odoo', @cref, 'api_key', 'polling', 300, @declaration::jsonb,
                 @mapping::jsonb, '{{}}'::jsonb, '{{}}'::jsonb, '17.0', true, @configuration::jsonb, 1, @revision,
                 @verified, {(pending ? "gen_random_uuid(), now()" : "NULL, NULL")})",
            ("id", id), ("org", org), ("cref", $"vault:secret/orqentra/test/{CredentialCanary}/{id}"),
            ("declaration", ContractFixtures.EmptyArray),
            ("mapping", $"{{\"_odoo_runtime_generic\":{{\"detected_api_mode\":\"{MappingCanary}\"}}}}"),
            ("configuration", $"{{\"note\":\"{ConfigurationCanary}\"}}"),
            ("revision", revision), ("verified", verified));

    private static async Task CleanupAsync()
    {
        await AdminAsync("DROP TRIGGER IF EXISTS repair_audit_block ON audit_log; DROP FUNCTION IF EXISTS repair_test_audit_block();");
        await AdminAsync("DELETE FROM odoo_discovery_snapshots WHERE organization_id = ANY(@orgs)", ("orgs", new[] { OrgA, OrgB }));
        await AdminAsync("DELETE FROM audit_log WHERE organization_id = ANY(@orgs)", ("orgs", new[] { OrgA, OrgB }));
        await AdminAsync("DELETE FROM connector_event_type_declaration_generations WHERE organization_id = ANY(@orgs); DELETE FROM connectors WHERE organization_id = ANY(@orgs)", ("orgs", new[] { OrgA, OrgB }));
        await AdminAsync("DELETE FROM organizations WHERE id = ANY(@orgs)", ("orgs", new[] { OrgA, OrgB }));
    }
}
