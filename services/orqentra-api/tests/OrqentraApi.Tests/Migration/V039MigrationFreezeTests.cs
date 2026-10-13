using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// V039's file-level guards (Item 11, O1a): exactly two ownership columns and one CHECK on two Odoo
/// tables, and nothing else.
///
/// The hash pin is APPLIED HISTORY once V039 reaches real development. After that the file is FROZEN
/// exactly like V033-V038: a database recorded its checksum, and editing the text would break every
/// future `flyway validate`. Any later correction is V040 or higher.
/// </summary>
public sealed class V039MigrationFreezeTests
{
    private const string FileName = "V039__odoo_state_ownership_fencing.sql";

    /// <summary>FROZEN pin. Never changes once V039 is applied.</summary>
    private const string FrozenSha256 =
        "517ee6b78d9e1cacdd49f9a6e94a3245b2ad41607e8bd7a0013ad10027eb619a";

    [Fact]
    public void V039_Exists()
        => File.Exists(MigrationPath(FileName)).Should().BeTrue(
            $"the O1a migration must exist at {MigrationPath(FileName)}");

    [Fact]
    public void V039_RemainsFrozenAtItsHash()
        => HashOf(FileName).Should().Be(FrozenSha256,
            "V039 is applied history and is never edited; any database correction is V040 or higher");

    [Fact]
    public void EarlierMigrations_RemainFrozenAtTheirAppliedHashes()
    {
        var applied = new Dictionary<string, string>
        {
            ["V035__connector_configuration_persistence.sql"] =
                "8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d",
            ["V036__connector_secret_mutation_state.sql"] =
                "1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c",
            ["V037__connector_secret_mutation_vault_baseline.sql"] =
                "55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521",
            ["V038__connector_generic_persistence.sql"] =
                "c84e025f9ea13a97f2672a2dce66ea55611b357231524b5f81ced37c526db565",
        };

        foreach (var (file, expected) in applied)
        {
            HashOf(file).Should().Be(expected,
                "{0} is applied history and is never edited, least of all by a migration after it", file);
        }
    }

    /// <summary>
    /// V040 IS APPLIED HISTORY, AND V041 IS ITS ONE APPROVED SUCCESSOR — NOTHING IS RESERVED BEYOND IT.
    ///
    /// <para>
    /// Re-aimed a THIRD time, deliberately: the event-type declaration repair slice added
    /// <c>V041__event_type_declaration_seed_repair.sql</c> (data-only, owns the untouched V018 seed). The
    /// ordered successor sequence is now exactly V040 then V041; V040 keeps its frozen pin here, and V041
    /// is pinned by its own <c>V041MigrationTests</c>. The original reason for asserting the whole sequence
    /// still holds: a V044 or higher, a placeholder, or a renamed V040/V041/V042/V043 all fail this test (V043, the
    /// scheduler enumeration policy, is pinned by its own SchedulerDatabaseAuthorityGuardTests).
    /// </para>
    ///
    ///
    /// <para>
    /// This assertion has been re-aimed twice, and the reason is worth keeping. It began as "V039 is the
    /// newest migration", because O1a added exactly one file and reserved nothing after it. Item 11, O5
    /// then added an approved successor, <c>V040__odoo_rls_policy_normalisation.sql</c>, which made that
    /// wording false — so the guard was re-aimed at the successor SEQUENCE while V040 was still a
    /// candidate. V040 has since been applied to real development and recorded its Flyway checksum, so
    /// it is FROZEN, and the guard now carries its hash pin too.
    /// </para>
    ///
    /// <para>
    /// ASSERTING THE WHOLE ORDERED SEQUENCE, not its maximum or its count, is what makes one assertion
    /// cover every way the invariant can break: a second migration after V039, a V041 or higher, a
    /// reserved placeholder between the two, or a renamed V040. <b>Do not relax this to "V040 exists"</b>
    /// — that would permit exactly the number reservation the original guard was written to forbid.
    /// </para>
    ///
    /// <para>
    /// THE SHA PIN IS WHAT MAKES IT A FREEZE. A database has recorded V040's checksum, so editing the
    /// file would break every future <c>flyway validate</c> against that database. The hash is pinned
    /// here for the same reason V033-V038 and V039 are pinned above: the sequence check alone would
    /// still pass if someone edited V040's text in place. Any correction from here is V041 or higher.
    /// </para>
    /// </summary>
    [Fact]
    public void V039_IsFollowedOnlyByTheFrozenV040AndTheApprovedV041ThroughV044()
    {
        const string v040 = "V040__odoo_rls_policy_normalisation.sql";
        const string v041 = "V041__event_type_declaration_seed_repair.sql";
        const string v042 = "V042__event_type_fence_persistence.sql";
        const string v043 = "V043__scheduler_enumeration_policy.sql";
        const string v044 = "V044__entity_registry_authority.sql";
        const string v045 = "V045__organization_graph_routing_authority.sql";

        var successors = Directory
            .GetFiles(Path.GetDirectoryName(MigrationPath(FileName))!, "V*.sql")
            .Select(Path.GetFileName)
            .Where(name => StringComparer.Ordinal.Compare(name, FileName) > 0)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        successors.Should().Equal([v040, v041, v042, v043, v044, v045],
            "exactly V040 (Item 11, O5), V041 (the event-type declaration seed repair) and V042 (the event-type fence "
            + "persistence, H1c-F2), V043 (the scheduler enumeration policy, Connector Scheduler Identity SI-1) and V044 (the "
            + "Step 13 entity registry authority, S13-2) and V045 (the Step 12 per-organization graph routing authority, "
            + "S12-G3) may follow V039, and nothing may be reserved beyond them — no V046 or higher, no placeholder");

        // FROZEN pin. V040 was applied to real development on 2026-09-24 and its checksum is recorded
        // in flyway_schema_history, so the file is immutable from that moment. Any correction is V041+.
        HashOf(v040).Should().Be(
            "b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440",
            "{0} is applied history and is never edited — a database recorded its checksum, and changing "
            + "the text would break every future flyway validate against it", v040);

        // POSITIVE CONTROL: the directory really was read. Without this an empty or wrong path would
        // produce an empty successor list and fail above for the wrong reason.
        Directory.GetFiles(Path.GetDirectoryName(MigrationPath(FileName))!, "V*.sql")
            .Select(Path.GetFileName)
            .Should().Contain(FileName, "the migration directory being scanned must contain V039 itself");
    }

    [Fact]
    public void V039_ContainsOnlyApprovedTopLevelStatements()
    {
        var violations = MigrationStatementGuard.Inspect(File.ReadAllText(MigrationPath(FileName)));

        violations.Should().BeEmpty(
            "V039 must be purely the approved DDL. Offending statements: {0}",
            string.Join(" | ", violations.Select(v => v.ToString())));
    }

    [Fact]
    public void V039_ContainsNoGrantRevokeOrDataChange()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        foreach (var verb in new[] { "GRANT", "REVOKE", "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE" })
        {
            Regex.IsMatch(sql, $@"\b{verb}\b", RegexOptions.IgnoreCase).Should().BeFalse(
                "V039 is pure additive DDL; privileges live in the operator grant script and existing rows " +
                "are valid through the column defaults alone ({0} found)", verb);
        }
    }

    [Fact]
    public void V039_AddsExactlyTheTwoOwnershipColumnsAndOneCheck()
    {
        var sql = Normalize(StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName))));

        sql.Should().Contain(
            "ALTER TABLE odoo_model_sync_state ADD COLUMN version BIGINT NOT NULL DEFAULT 0");
        sql.Should().Contain(
            "ALTER TABLE odoo_model_sync_state ADD CONSTRAINT odoo_model_sync_state_version_non_negative CHECK (version >= 0)");
        sql.Should().Contain(
            "ALTER TABLE odoo_synced_records ADD COLUMN claim_token UUID NULL");

        Regex.Matches(sql, @"\bADD COLUMN\b", RegexOptions.IgnoreCase).Count.Should().Be(2);
        Regex.Matches(sql, @"\bADD CONSTRAINT\b", RegexOptions.IgnoreCase).Count.Should().Be(1);
        Regex.IsMatch(sql, @"\bCREATE\b", RegexOptions.IgnoreCase).Should().BeFalse("no index, table or policy");
        Regex.IsMatch(sql, @"\bPOLICY\b", RegexOptions.IgnoreCase).Should().BeFalse("RLS is untouched");
    }

    [Fact]
    public void V039_DoesNotCoupleClaimStatusToAToken()
    {
        // Pre-existing claimed rows have no token and must stay representable; the acquisition statement
        // installs one. A CHECK here would reject those rows or break a rolling deploy.
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));
        Regex.IsMatch(sql, @"claim_token\s+IS\s+NOT\s+NULL", RegexOptions.IgnoreCase).Should().BeFalse();
        Regex.IsMatch(sql, @"\bstatus\b", RegexOptions.IgnoreCase).Should().BeFalse();
    }

    [Fact]
    public void V039_TouchesOnlyTheTwoOdooOwnershipTables()
    {
        var sql = StripCommentsAndLiterals(File.ReadAllText(MigrationPath(FileName)));

        foreach (var table in new[]
                 {
                     "odoo_sync_runs", "odoo_sync_run_models", "odoo_discovery_snapshots", "connectors",
                     "connector_sync_runs", "connector_sync_checkpoints", "connector_dispatch_claims",
                     "connector_discovery_snapshots",
                 })
        {
            Regex.IsMatch(sql, $@"\b{table}\b").Should().BeFalse(
                "O1a changes only odoo_model_sync_state and odoo_synced_records ({0} found)", table);
        }
    }

    // ── The companion operator grant change ───────────────────────────────────

    [Fact]
    public void OperatorGrants_RemoveDeleteOnModelState_AndKeepItOnClaims()
    {
        var grants = StripCommentsAndLiterals(File.ReadAllText(GrantScriptPath()));

        GrantFor(grants, "odoo_model_sync_state").Should().Be("SELECT, INSERT, UPDATE",
            "a model-state row is never deleted: its version is an ownership generation, and a delete " +
            "followed by a re-insert would let a stale version-1 holder commit against a new row");
        GrantFor(grants, "odoo_synced_records").Should().Be("SELECT, INSERT, UPDATE, DELETE",
            "reset_sync_state still deletes a model's claims");
    }

    [Fact]
    public void OperatorGrants_GiveTheRunModelUpsertTheSelectItsConflictTargetNeeds()
    {
        var grants = StripCommentsAndLiterals(File.ReadAllText(GrantScriptPath()));

        GrantFor(grants, "odoo_sync_run_models").Should().Be("SELECT, INSERT, UPDATE",
            "SaveModelRunsAsync writes this table with INSERT ... ON CONFLICT DO UPDATE, which requires SELECT " +
            "on the conflict target; without it every per-model write, and the model-state write after it, is " +
            "refused. No DELETE: the API never deletes run history");
    }

    private static string GrantFor(string grants, string table)
    {
        var match = Regex.Match(grants, $@"GRANT\s+([A-Z,\s]+?)\s+ON\s+{table}\s+TO\s+orqentra_api\s*;",
            RegexOptions.IgnoreCase);
        match.Success.Should().BeTrue("the grant script must grant {0} to orqentra_api exactly once", table);
        Regex.Matches(grants, $@"\bON\s+{table}\b", RegexOptions.IgnoreCase).Count.Should().Be(1);
        return Regex.Replace(match.Groups[1].Value.Trim(), @"\s*,\s*", ", ");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string Normalize(string sql) => Regex.Replace(sql, @"\s+", " ");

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
        => Path.Combine(RepoRoot(), "migrations", "postgresql", fileName);

    private static string GrantScriptPath()
        => Path.Combine(RepoRoot(), "infra", "docker", "postgres", "operator", "orqentra_api_grants.sql");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
