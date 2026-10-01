using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Npgsql;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Tenancy;
using OrqentraTools.EventTypeDeclarationPreflight;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// V041 — the event-type declaration repair for the UNTOUCHED V018 development seed.
///
/// File level: the bytes are pinned, the file is data-only, it owns exactly the seed identity V018
/// creates, and its three definitions are pinned against the production <see cref="OdooEventTypes"/>
/// catalog so the SQL literal cannot drift from application truth.
///
/// Real PostgreSQL (disposable <c>orqentra_rls_test</c>, admin identity — Flyway's): the fresh chain leaves
/// the seed VALID; every other scenario runs the migration body inside a transaction that is ALWAYS rolled
/// back, so the disposable database is never left altered.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class V041MigrationTests
{
    private const string FileName = "V041__event_type_declaration_seed_repair.sql";

    /// <summary>The approved bytes. V041 is not yet applied to real development; once it is, this pin is FROZEN.</summary>
    private const string PinnedSha256 = "b28eac281beea31689aa7a8caa21b36f68e50d643cbf1296398ab91608883f38";

    private static readonly Guid SeedOrganization = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid SeedConnector = Guid.Parse("a1b2c3d4-e5f6-7890-abcd-ef1234567890");

    // ── File level ─────────────────────────────────────────────────────────────────

    [Fact]
    public void V041_IsPinnedAtItsApprovedHash()
        => HashOf(FileName).Should().Be(PinnedSha256, "V041's approved bytes are pinned; a correction is V042 or higher");

    [Fact]
    public void V040_RemainsFrozen()
        => HashOf("V040__odoo_rls_policy_normalisation.sql")
            .Should().Be("b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440");

    [Fact]
    public void V041_IsDataOnly_WithOneNarrowUpdateOfTheDeclarationColumn()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        foreach (var verb in new[] { "CREATE", "ALTER", "DROP", "GRANT", "REVOKE", "INSERT", "DELETE", "TRUNCATE", "MERGE", "COPY" })
            Regex.IsMatch(sql, $@"\b{verb}\b", RegexOptions.IgnoreCase).Should().BeFalse("V041 is data-only ({0} found)", verb);

        var updates = Regex.Matches(sql, @"\bUPDATE\s+(\w+)\s+SET\s+(\w+)\s*=", RegexOptions.IgnoreCase);
        updates.Should().ContainSingle();
        updates[0].Groups[1].Value.Should().Be("connectors");
        updates[0].Groups[2].Value.Should().Be("event_type_definitions");

        // The owned-row predicate: seed id, seed organization, source, untouched credential, empty declaration.
        var text = Normalize(File.ReadAllText(MigrationPath(FileName)));
        text.Should().Contain("WHERE id = seed_connector AND organization_id = seed_organization AND source_system = 'odoo' "
                              + "AND credential_ref = '' AND event_type_definitions = '[]'::jsonb;");
        text.Should().Contain("RAISE EXCEPTION 'V041 refuses to repair connector %");
    }

    [Fact]
    public void V041_OwnsExactlyTheSeedIdentityV018Creates()
    {
        var v018 = File.ReadAllText(MigrationPath("V018__local_dev_seed.sql"));
        v018.Should().Contain($"'{SeedOrganization}'::uuid").And.Contain($"'{SeedConnector}'::uuid");

        var v041 = File.ReadAllText(MigrationPath(FileName));
        v041.Should().Contain($"seed_organization CONSTANT uuid  := '{SeedOrganization}'");
        v041.Should().Contain($"seed_connector    CONSTANT uuid  := '{SeedConnector}'");
    }

    [Fact]
    public void V041_Definitions_AreExactlyTheSaleOrderCatalogEntries_WithCatalogMetadata()
    {
        var definitions = V041Definitions();
        var catalog = new[] { OdooEventTypes.SaleOrderCancelled, OdooEventTypes.SaleOrderConfirmed, OdooEventTypes.SaleOrderCreated };

        definitions.Select(d => d.EventType).Should().BeEquivalentTo(catalog.Select(c => c.EventType),
            "the untouched seed has no discovery snapshot, so its sync falls back to sale.order only");
        foreach (var c in catalog)
        {
            var d = definitions.Single(x => x.EventType == c.EventType);
            d.DefaultCategory.Should().Be(c.DefaultCategory, c.EventType);
            d.DefaultSubcategory.Should().Be(c.DefaultSubcategory, c.EventType);
            d.DefaultSeverity.Should().Be(c.DefaultSeverity, c.EventType);
            d.DefaultAiTags.Should().Equal(c.DefaultAiTags, c.EventType);
        }

        DeclarationClassifier.ForRegisteredAdapters().Classify("odoo", V041DeclarationJson()).Status
            .Should().Be(DeclarationStatus.Valid);
    }

    // ── Real PostgreSQL ────────────────────────────────────────────────────────────

    [RequiresRlsAdminConnectionFact]
    public async Task TheFreshChain_AppliedV041_AndLeftTheSeedValid()
    {
        (await ScalarAsync<long>("SELECT count(*) FROM flyway_schema_history WHERE version = '041' AND success"))
            .Should().Be(1, "the disposable database is rebuilt V001 -> head by scripts/test-connector-config-migration.ps1");
        var seed = await ScalarAsync<string>("SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", SeedConnector));
        (await JsonbEqualAsync(seed!, V041DeclarationJson())).Should().BeTrue("V041 repaired the V018 seed on the fresh chain");
        DeclarationClassifier.ForRegisteredAdapters().Classify("odoo", seed).Status.Should().Be(DeclarationStatus.Valid);
    }

    [RequiresRlsAdminConnectionFact]
    public async Task AnUntouchedSeed_IsRepaired_AndASecondRunChangesNothing()
    {
        await InRolledBackTransactionAsync(async (conn, tx) =>
        {
            await ExecAsync(conn, tx, "UPDATE connectors SET event_type_definitions = '[]'::jsonb, credential_ref = '' WHERE id = @id", ("id", SeedConnector));

            await ExecAsync(conn, tx, V041Sql());
            var first = await ScalarAsync<string>(conn, tx, "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", SeedConnector));
            (await JsonbEqualAsync(first!, V041DeclarationJson())).Should().BeTrue();

            await ExecAsync(conn, tx, V041Sql());
            (await ScalarAsync<string>(conn, tx, "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", SeedConnector)))
                .Should().Be(first, "re-running V041 is a no-op");
        });
    }

    [RequiresRlsAdminConnectionFact]
    public async Task AConfiguredSeed_StillEmpty_MakesV041Raise_AndLeavesTheRowUnchanged()
    {
        await InRolledBackTransactionAsync(async (conn, tx) =>
        {
            await ExecAsync(conn, tx,
                "UPDATE connectors SET event_type_definitions = '[]'::jsonb, credential_ref = 'vault:secret/orqentra/test/configured' WHERE id = @id",
                ("id", SeedConnector));
            await tx.SaveAsync("before_v041");

            var act = () => ExecAsync(conn, tx, V041Sql());
            (await act.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().StartWith("V041 refuses to repair connector");

            await tx.RollbackAsync("before_v041");
            (await ScalarAsync<string>(conn, tx, "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", SeedConnector)))
                .Should().Be("[]");
        });
    }

    [RequiresRlsAdminConnectionTheory]
    [InlineData("organization")]
    [InlineData("source_system")]
    public async Task ARehomedOrResourcedSeed_StillEmpty_MakesV041Raise(string drift)
    {
        await InRolledBackTransactionAsync(async (conn, tx) =>
        {
            var otherOrg = await OtherOrganizationAsync(conn, tx);
            var set = drift == "source_system" ? "source_system = 'd4test'" : "organization_id = @other";
            // Since V042 a connector cannot be re-homed: its fence lineage (trigger and composite FK) binds the
            // organization. This drift is simulated with triggers suspended, inside the rolled-back transaction only.
            if (drift == "organization")
                await ExecAsync(conn, tx, "SET LOCAL session_replication_role = replica");
            await ExecAsync(conn, tx, $"UPDATE connectors SET event_type_definitions = '[]'::jsonb, credential_ref = '', {set} WHERE id = @id",
                ("id", SeedConnector), ("other", otherOrg));

            var act = () => ExecAsync(conn, tx, V041Sql());
            (await act.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().StartWith("V041 refuses", drift);
        });
    }

    [RequiresRlsAdminConnectionFact]
    public async Task AnAlreadyRepairedSeed_IsLeftExactlyAsItIs()
    {
        await InRolledBackTransactionAsync(async (conn, tx) =>
        {
            var other = ContractFixtures.Declaration(OdooEventTypes.InvoicePaid.EventType);
            await ExecAsync(conn, tx, "UPDATE connectors SET event_type_definitions = @d::jsonb WHERE id = @id", ("d", other), ("id", SeedConnector));
            var before = await ScalarAsync<string>(conn, tx, "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", SeedConnector));

            await ExecAsync(conn, tx, V041Sql());

            (await ScalarAsync<string>(conn, tx, "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", SeedConnector)))
                .Should().Be(before);
        });
    }

    [RequiresRlsAdminConnectionFact]
    public async Task AnAbsentSeed_IsANoOp()
    {
        await InRolledBackTransactionAsync(async (conn, tx) =>
        {
            await ExecAsync(conn, tx, "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = @id; DELETE FROM connectors WHERE id = @id", ("id", SeedConnector));
            var before = await ScalarAsync<string>(conn, tx, "SELECT md5(string_agg(id::text || event_type_definitions::text, ',' ORDER BY id)) FROM connectors");

            await ExecAsync(conn, tx, V041Sql());

            (await ScalarAsync<string>(conn, tx, "SELECT md5(string_agg(id::text || event_type_definitions::text, ',' ORDER BY id)) FROM connectors"))
                .Should().Be(before, "with no seed there is nothing V041 owns");
        });
    }

    [RequiresRlsAdminConnectionFact]
    public async Task SimilarLookingRows_AreNeverTouched()
    {
        await InRolledBackTransactionAsync(async (conn, tx) =>
        {
            await ExecAsync(conn, tx, "UPDATE connectors SET event_type_definitions = '[]'::jsonb, credential_ref = '' WHERE id = @id", ("id", SeedConnector));
            var otherOrg = await OtherOrganizationAsync(conn, tx);
            var lookalikes = new (Guid Id, Guid Org, string Source)[]
            {
                (Guid.NewGuid(), SeedOrganization, "odoo"),   // same org, same source, empty, unconfigured
                (Guid.NewGuid(), otherOrg, "odoo"),           // another org
                (Guid.NewGuid(), SeedOrganization, "d4test"), // another source
            };
            foreach (var (id, org, source) in lookalikes)
            {
                await ExecAsync(conn, tx, @"
                    INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions)
                    VALUES (@id, @org, 'erp', @source, '', 'polling', @d::jsonb)",
                    ("id", id), ("org", org), ("source", source), ("d", ContractFixtures.EmptyArray));
            }

            await ExecAsync(conn, tx, V041Sql());

            foreach (var (id, _, source) in lookalikes)
                (await ScalarAsync<string>(conn, tx, "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", id)))
                    .Should().Be("[]", "V041 owns the seed only, never another empty {0} row", source);
            (await JsonbEqualAsync((await ScalarAsync<string>(conn, tx,
                "SELECT event_type_definitions::text FROM connectors WHERE id = @id", ("id", SeedConnector)))!, V041DeclarationJson()))
                .Should().BeTrue("non-vacuity: the seed itself was repaired in the same run");
        });
    }

    // ── helpers ────────────────────────────────────────────────────────────────────

    private static string V041Sql() => File.ReadAllText(MigrationPath(FileName));

    /// <summary>A second organization, created inside the caller's rolled-back transaction.</summary>
    private static async Task<Guid> OtherOrganizationAsync(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        var id = Guid.Parse("e9e90000-0000-4000-8000-0000000000c1");
        await ExecAsync(conn, tx, @"
            INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
            SELECT @id, 'V041 Lookalike Org', 'v041-lookalike-org', 'UTC', 'us-east', o.plan_id FROM organizations o LIMIT 1",
            ("id", id));
        return id;
    }

    private static string V041DeclarationJson()
    {
        var match = Regex.Match(V041Sql(), @"seed_declaration\s+CONSTANT jsonb := '(.*?)'::jsonb;", RegexOptions.Singleline);
        match.Success.Should().BeTrue("V041 declares its definitions in one seed_declaration constant");
        return match.Groups[1].Value;
    }

    private static List<EventTypeDefinition> V041Definitions()
        => JsonSerializer.Deserialize<List<EventTypeDefinition>>(V041DeclarationJson())!;

    private static async Task InRolledBackTransactionAsync(Func<NpgsqlConnection, NpgsqlTransaction, Task> body)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        try { await body(conn, tx); }
        finally { await tx.RollbackAsync(); }
    }

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<T?> ScalarAsync<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        var result = await cmd.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    private static async Task<T?> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        var value = await ScalarAsync<T>(conn, tx, sql, parameters);
        await tx.RollbackAsync();
        return value;
    }

    private static Task<bool> JsonbEqualAsync(string a, string b)
        => ScalarAsync<bool>("SELECT @a::jsonb = @b::jsonb", ("a", a), ("b", b));

    private static string Normalize(string sql) => Regex.Replace(sql, @"\s+", " ");

    private static string StripCommentsAndLiterals(string sql)
    {
        var text = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"--[^\r\n]*", " ");
        return Regex.Replace(text, @"'(?:[^']|'')*'", "''", RegexOptions.Singleline);
    }

    private static string HashOf(string fileName)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(MigrationPath(fileName)))).ToLowerInvariant();

    private static string MigrationPath(string fileName)
        => Path.Combine(RepoRoot(), "migrations", "postgresql", fileName);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
