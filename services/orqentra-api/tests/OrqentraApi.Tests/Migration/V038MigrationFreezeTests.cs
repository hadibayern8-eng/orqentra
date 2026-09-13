using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// V038's file-level guards: what the migration may contain, what it may not, and what it may never
/// touch.
///
/// The hash pin here is APPLIED HISTORY. V038 was applied to the real development database, so it is
/// FROZEN exactly like V033-V037: a database already recorded its checksum, and editing the text would
/// break every future `flyway validate`. The file must never be edited again; any later correction is
/// V039 or higher. This test makes an unnoticed edit impossible.
/// </summary>
public sealed class V038MigrationFreezeTests
{
    private const string FileName = "V038__connector_generic_persistence.sql";

    /// <summary>
    /// FROZEN pin. V038 is applied to real development; this value never changes.
    /// </summary>
    private const string FrozenSha256 =
        "c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565";

    [Fact]
    public void V038_Exists()
        => File.Exists(MigrationPath(FileName)).Should().BeTrue(
            $"the S3 migration must exist at {MigrationPath(FileName)}");

    [Fact]
    public void V038_RemainsFrozenAtItsAppliedHash()
    {
        HashOf(FileName).Should().Be(FrozenSha256,
            "V038 is applied history on real development and is frozen forever. The file must never be " +
            "edited; any database correction is V039 or higher.");
    }

    [Fact]
    public void V033ThroughV037_RemainFrozenAtTheirAppliedHashes()
    {
        // Repeated here deliberately. The applied-history hashes live in another suite, but S3 is the
        // slice that adds a migration, so S3 is where "and nothing older moved" has to be asserted too.
        var applied = new Dictionary<string, string>
        {
            ["V035__connector_configuration_persistence.sql"] =
                "8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d",
            ["V036__connector_secret_mutation_state.sql"] =
                "1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c",
            ["V037__connector_secret_mutation_vault_baseline.sql"] =
                "55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521",
        };

        foreach (var (file, expected) in applied)
        {
            HashOf(file).Should().Be(expected,
                "{0} is applied history and is never edited, least of all by a migration that comes " +
                "after it", file);
        }
    }

    // ── What V038 may contain ─────────────────────────────────────────────────

    [Fact]
    public void V038_ContainsOnlyApprovedTopLevelStatements()
    {
        var violations = MigrationStatementGuard.Inspect(File.ReadAllText(MigrationPath(FileName)));

        violations.Should().BeEmpty(
            "V038 must be purely the approved DDL. Offending statements: {0}",
            string.Join(" | ", violations.Select(v => v.ToString())));
    }

    [Fact]
    public void V038_ContainsNoGrantOrRevoke()
    {
        // Also covered by the allowlist, asserted separately because "no privilege change in Flyway" is
        // its own durable rule: grants live only in the operator script.
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        foreach (var verb in new[] { "GRANT", "REVOKE" })
        {
            Regex.IsMatch(sql, $@"\b{verb}\b", RegexOptions.IgnoreCase).Should().BeFalse(
                "runtime privileges are applied by infra/docker/postgres/operator/" +
                "orqentra_api_grants.sql, never by a migration ({0} found)", verb);
        }
    }

    [Fact]
    public void V038_TouchesNoOdooTable()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        // Comments are stripped first on purpose: the migration's own prose explains at length WHY the
        // Odoo tables are left alone, and naming them there is the point.
        foreach (var table in new[]
                 {
                     "odoo_sync_runs", "odoo_synced_records", "odoo_sync_run_models",
                     "odoo_model_sync_state", "odoo_discovery_snapshots",
                 })
        {
            sql.Should().NotContain(table,
                "Business Central persistence is additive; Odoo convergence is a separate, separately " +
                "approved decision and must not happen as a side effect");
        }
    }

    /// <summary>
    /// PURELY ADDITIVE: no DROP of any kind — not a table, column, index, constraint or policy, guarded
    /// or not. V038 creates only new objects, so there is nothing it could legitimately remove or
    /// replace, and no policy exists on the expected V037 schema for it to drop first.
    /// </summary>
    [Fact]
    public void V038_ContainsNoDropOfAnyKind()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        Regex.Matches(sql, @"\bDROP\b", RegexOptions.IgnoreCase).Count.Should().Be(0,
            "V038 is additive; a DROP would make it destructive, and a DROP ... IF EXISTS would exist only " +
            "to survive a replay a versioned migration never has");

        sql.Should().NotContainEquivalentOf("CASCADE",
            "no statement in V038 may reach beyond the objects it creates");
    }

    /// <summary>
    /// FAIL-LOUDLY OBJECT OWNERSHIP. V038 is a versioned Flyway migration: it runs exactly once, against
    /// the expected V037 schema, and Flyway's schema history and checksum prevent any later execution.
    /// Every object it names is therefore one it OWNS and that cannot legitimately pre-exist. If one
    /// does, that is schema drift and the migration must stop.
    ///
    /// IF NOT EXISTS would hide exactly that. It compares names only, so it would accept a same-named
    /// object with a different definition — most dangerously connectors_organization_id_id_key, where
    /// PostgreSQL would skip creation without checking that the existing index is unique, non-partial,
    /// expression-free and keyed exactly on (organization_id, id), and every composite foreign key built
    /// afterwards would rest on whatever happened to be there.
    /// </summary>
    [Fact]
    public void V038_FailsLoudly_OnAnyPreExistingObjectItOwns()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        Regex.Matches(sql, @"\bIF\s+NOT\s+EXISTS\b", RegexOptions.IgnoreCase).Count.Should().Be(0,
            "no V038-owned object may be created conditionally");
        Regex.Matches(sql, @"\bIF\s+EXISTS\b", RegexOptions.IgnoreCase).Count.Should().Be(0,
            "IF EXISTS is a replay idiom with no place in a versioned migration");

        // Every owned object is created unconditionally, and the counts are exact so a conditional form
        // cannot be swapped in for one of them unnoticed.
        Regex.Matches(sql, @"\bCREATE\s+TABLE\s+(?!IF\b)\w+\s*\(", RegexOptions.IgnoreCase)
            .Count.Should().Be(4, "four tables, each an unconditional CREATE TABLE");
        Regex.Matches(sql, @"\bCREATE\s+TABLE\b", RegexOptions.IgnoreCase)
            .Count.Should().Be(4, "and no other table creation of any form");

        Regex.Matches(sql, @"\bCREATE\s+INDEX\s+(?!IF\b)\w+\s+ON\b", RegexOptions.IgnoreCase)
            .Count.Should().Be(2, "two secondary indexes, each an unconditional CREATE INDEX");
        Regex.Matches(sql, @"\bCREATE\s+INDEX\b", RegexOptions.IgnoreCase)
            .Count.Should().Be(2);

        Regex.Matches(sql,
                @"\bCREATE\s+UNIQUE\s+INDEX\s+connectors_organization_id_id_key\s+ON\s+connectors\s*\(\s*organization_id\s*,\s*id\s*\)\s*;",
                RegexOptions.IgnoreCase)
            .Count.Should().Be(1,
                "the tenant-safe FK target is created unconditionally, unique, non-partial, on exactly " +
                "(organization_id, id) — so a same-named index of any other shape stops the migration");
        Regex.Matches(sql, @"\bCREATE\s+UNIQUE\s+INDEX\b", RegexOptions.IgnoreCase)
            .Count.Should().Be(1, "and it is the only unique index this migration creates");

        Regex.Matches(sql, @"\bCREATE\s+POLICY\s+tenant_isolation\s+ON\s+\w+", RegexOptions.IgnoreCase)
            .Count.Should().Be(4, "one policy per new table, created once and never replaced");

        // The approved decision: a standalone unique index, not a constraint.
        Regex.IsMatch(sql, @"\bADD\s+CONSTRAINT\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "the connectors composite key is a standalone unique index, which PostgreSQL accepts as a " +
            "foreign-key target; no ALTER TABLE ... ADD CONSTRAINT is part of this migration");
    }

    [Fact]
    public void V038_BuildsTheConnectorsIndexInsideTheMigrationTransaction()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        // CONCURRENTLY cannot run inside a transaction block, and Flyway wraps this migration in one.
        // The ordinary build blocks writes to the low-volume connectors table while it runs and permits
        // reads; the SET LOCAL lock_timeout bounds how long it may wait to start.
        Regex.IsMatch(sql, @"\bCONCURRENTLY\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "an index build with CONCURRENTLY would fail inside Flyway's migration transaction");
    }

    [Fact]
    public void V038_ScopesItsLockTimeoutToTheTransaction()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        Regex.IsMatch(sql, @"\bSET\s+LOCAL\s+lock_timeout\b", RegexOptions.IgnoreCase).Should().BeTrue(
            "the one statement that locks connectors must fail fast rather than queue behind a stuck " +
            "session");

        // A session-level SET would survive the migration and silently change the lock behaviour of
        // every later migration Flyway runs on the same connection.
        Regex.IsMatch(sql, @"\bSET\s+lock_timeout\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "a session-level SET lock_timeout would bleed into later migrations on the same connection");
    }

    [Fact]
    public void V038_CreatesExactlyTheFourApprovedTables()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        var created = Regex.Matches(
                sql, @"CREATE\s+TABLE\s+(\w+)", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        created.Should().Equal(
            "connector_discovery_snapshots",
            "connector_dispatch_claims",
            "connector_sync_checkpoints",
            "connector_sync_runs");
    }

    [Fact]
    public void V038_EnablesAndForcesRowLevelSecurityOnAllFour()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        Regex.Matches(sql, @"ENABLE\s+ROW\s+LEVEL\s+SECURITY", RegexOptions.IgnoreCase)
            .Count.Should().Be(4);
        Regex.Matches(sql, @"FORCE\s+ROW\s+LEVEL\s+SECURITY", RegexOptions.IgnoreCase)
            .Count.Should().Be(4, "FORCE is what makes the policy apply to the table owner too");
        Regex.Matches(sql, @"CREATE\s+POLICY\s+tenant_isolation", RegexOptions.IgnoreCase)
            .Count.Should().Be(4);

        // The fail-closed expression, in both directions, once per table.
        Regex.Matches(sql, @"WITH\s+CHECK", RegexOptions.IgnoreCase).Count.Should().Be(4,
            "a USING-only policy leaves writes governed by a default nobody reviewed");
        Regex.Matches(sql, @"NULLIF\s*\(\s*current_setting", RegexOptions.IgnoreCase).Count.Should().Be(8,
            "USING and WITH CHECK per table, each mapping an unset context to NULL rather than raising");
    }

    [Fact]
    public void V038_AddsNoTrigger()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        Regex.IsMatch(sql, @"CREATE\s+TRIGGER", RegexOptions.IgnoreCase).Should().BeFalse(
            "the claim acquisition statement reassigns a non-reclaimable row its own values so that " +
            "exactly one row is always returned; a trigger would turn that semantic no-op into an " +
            "observable mutation of a terminal row");
    }

    [Fact]
    public void V038_AddsNoUniqueKeyContainingSourceSystem()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        // Both spellings of uniqueness: an inline UNIQUE (...) clause, and a CREATE UNIQUE INDEX ... ON
        // table (...). Checking only the first would let the second — the form V038 actually uses on
        // connectors — slip past unexamined.
        var uniqueColumnLists = Regex.Matches(sql, @"\bUNIQUE\s*\(([^)]*)\)", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(sql,
                    @"CREATE\s+UNIQUE\s+INDEX\b[^;]*?\bON\s+\w+\s*\(([^)]*)\)", RegexOptions.IgnoreCase)
                .Select(m => m.Groups[1].Value))
            .ToList();

        uniqueColumnLists.Should().NotBeEmpty("the check must actually inspect something");

        foreach (var columns in uniqueColumnLists)
        {
            columns.Should().NotContain("source_system",
                "one organization owning several connectors of the same source system is valid and " +
                "must stay expressible");
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string StripCommentsAndLiterals(string sql)
    {
        var text = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"--[^\r\n]*", " ");
        return Regex.Replace(text, @"'(?:[^']|'')*'", "''", RegexOptions.Singleline);
    }

    private static string HashOf(string fileName)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(MigrationPath(fileName))))
            .ToLowerInvariant();

    private static string MigrationPath(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the migrations directory must be locatable from the test output");
        return Path.Combine(dir!.FullName, "migrations", "postgresql", fileName);
    }
}
