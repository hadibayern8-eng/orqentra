using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// File-level guards for the operator script
/// <c>infra/docker/postgres/operator/orqentra_validate_grants.sql</c> — the contract-read authority of the
/// runtime event-type enforcement in <c>orqentra-validate</c>, in its H1c-F5 (generation-bound) posture.
///
/// <para>
/// WHY STRUCTURAL, AND WHERE THE EXECUTED PROOF LIVES. <c>scripts/test-validate-contract-rls-harness.ps1</c>
/// runs this exact file in a throwaway PostgreSQL cluster against a direct login of the literal
/// <c>orqentra_validate</c> role and EXECUTES every claim (column denials, tenant isolation, write denials,
/// refusals, drift normalization). A harness cannot run inside this suite: roles are cluster-wide, and the
/// only PostgreSQL this suite reaches shares its cluster with real development, where E1 creates nothing.
/// What a live run cannot prove is what the file must never CONTAIN — a quietly created role, a verb no probe
/// happened to try, an extra column. These assertions are that half, and they widen-proof the grant itself.
/// </para>
///
/// <para>
/// They read the REAL committed file, never a fixture, analysed with comments and string literals stripped
/// (the script's prose names every verb it refuses, and its verification passes verbs as string arguments),
/// except where a literal IS the contract — the verification's approved-column array.
/// </para>
/// </summary>
public sealed class ValidateGrantScriptGuardTests
{
    private const string Role = "orqentra_validate";

    private const string History = "connector_event_type_declaration_generations";

    /// <summary>
    /// The approved connectors surface since H1c-F5: the key and the authoritative source system. The E1 grant of
    /// <c>event_type_definitions</c> (the CURRENT declaration) is gone — validate reads the generation history instead.
    /// </summary>
    private static readonly string[] ApprovedConnectorColumns = ["id", "organization_id", "source_system"];

    /// <summary>The approved declaration-history surface (V042): one generation's key and its declaration.</summary>
    private static readonly string[] ApprovedHistoryColumns =
        ["organization_id", "connector_id", "fence_generation", "event_type_definitions"];

    /// <summary>Columns that carry secrets or configuration and must never be granted.</summary>
    private static readonly string[] ForbiddenColumns =
        ["credential_ref", "configuration", "ues_mapping", "event_type_fence_generation", "declaration_sha256", "opened_at", "superseded_at"];

    private static readonly string[] ForbiddenTableVerbs =
        ["INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER"];

    [Fact]
    public void GrantScript_Exists()
        => File.Exists(GrantScriptPath()).Should().BeTrue(
            "the validate authority lives at infra/docker/postgres/operator/{0}_grants.sql", Role);

    [Fact]
    public void GrantScript_StopsOnFirstError_AndRunsAsOneTransaction()
    {
        Raw().Should().Contain(@"\set ON_ERROR_STOP on",
            "a privilege script that continues past a failed guard would apply a partial matrix");

        var sql = Executable();
        var begin = Regex.Match(sql, @"(?im)^\s*BEGIN\s*;");
        var commit = Regex.Match(sql, @"(?im)^\s*COMMIT\s*;");
        var firstChange = FirstPrivilegeChange(sql);

        begin.Success.Should().BeTrue("every change must be inside one transaction");
        commit.Success.Should().BeTrue();
        begin.Index.Should().BeLessThan(firstChange.Index,
            "the transaction must open before the first GRANT or REVOKE");
        commit.Index.Should().BeGreaterThan(Regex.Match(sql, @"(?i)\bhas_column_privilege\b").Index,
            "the post-grant verification must run BEFORE commit, so a failed assertion rolls every grant back");
    }

    // ── The script grants; it does not provision, and it carries no secret ───────────────────────

    [Fact]
    public void GrantScript_NeverCreatesOrAltersARole()
    {
        Regex.IsMatch(Executable(), @"(?i)\bCREATE\s+ROLE\b").Should().BeFalse(
            "role creation is the out-of-band operator step (E5); a script that created its own role would " +
            "decide its own posture");
        Regex.IsMatch(Executable(), @"(?i)\bALTER\s+ROLE\b").Should().BeFalse(
            "a script that could ALTER the role could grant itself BYPASSRLS and then pass its own guard");
    }

    [Fact]
    public void GrantScript_CarriesNoPasswordOrConnectionSecret()
    {
        Regex.IsMatch(Executable(), @"(?i)\b(PASSWORD|ENCRYPTED)\b").Should().BeFalse(
            "the script must never set or embed a credential");
        Regex.IsMatch(Raw(), @"(?i)\b(password|pwd)\s*=|postgres(ql)?://|\bscram-sha-256\$").Should().BeFalse(
            "no connection string or credential material may appear anywhere in the file, comments included");
    }

    [Fact]
    public void GrantScript_NeverChangesDefaultPrivilegesOwnershipOrGrantOption()
    {
        var sql = Executable();
        Regex.IsMatch(sql, @"(?i)\bALTER\s+DEFAULT\s+PRIVILEGES\b").Should().BeFalse(
            "a future table must not arrive pre-granted to this role");
        Regex.IsMatch(sql, @"(?i)\bOWNER\s+TO\b").Should().BeFalse(
            "an owner holds implicit rights over its object regardless of the grant matrix");
        Regex.IsMatch(sql, @"(?i)\bWITH\s+GRANT\s+OPTION\b").Should().BeFalse(
            "this role must not be able to re-grant what it holds");
    }

    [Fact]
    public void GrantScript_OnlyEverTargetsTheValidateRole_NeverPublic()
    {
        var grantees = Grants().Select(g => g.Grantee)
            .Concat(Revokes().Select(r => r.Grantee))
            .ToArray();

        grantees.Should().NotBeEmpty();
        grantees.Should().OnlyContain(g => g == Role,
            "the script changes this role's privileges and nobody else's — never PUBLIC, never another role");
    }

    // ── Nothing beyond the approved matrix ───────────────────────────────────────────────────────

    [Fact]
    public void GrantScript_GrantsExactlyTheF5ColumnMatrix_NeverTableLevel()
    {
        var tableGrants = Grants()
            .Where(g => !Regex.IsMatch(g.Target, @"(?i)\b(SCHEMA|DATABASE|SEQUENCE|FUNCTION)\b"))
            .ToArray();

        tableGrants.Should().HaveCount(2,
            "the generation-bound read needs connectors and the declaration history; every other target is unjustified");

        var expected = new Dictionary<string, string[]>
        {
            ["connectors"] = ApprovedConnectorColumns,
            [History] = ApprovedHistoryColumns,
        };
        foreach (var grant in tableGrants)
        {
            var target = Regex.Match(grant.Target, @"(?i)^\s*(TABLE\s+)?public\.(?<rel>\w+)\s*$");
            target.Success.Should().BeTrue("a table grant must name one public relation (found '{0}')", grant.Target.Trim());
            expected.Should().ContainKey(target.Groups["rel"].Value);

            var privilege = Regex.Match(grant.Privileges, @"(?is)^\s*SELECT\s*\((?<cols>[^)]*)\)\s*$");
            privilege.Success.Should().BeTrue(
                "every grant must be COLUMN-level SELECT; a bare SELECT would expose every current and future column " +
                "(found '{0}')", grant.Privileges.Trim());
            ColumnList(privilege.Groups["cols"].Value).Should().BeEquivalentTo(expected[target.Groups["rel"].Value],
                "F5 approves exactly connectors(id, organization_id, source_system) and " +
                "history(organization_id, connector_id, fence_generation, event_type_definitions)");
            expected.Remove(target.Groups["rel"].Value);
        }

        expected.Should().BeEmpty("both approved relations must be granted exactly once");
    }

    [Fact]
    public void GrantScript_NoLongerGrantsTheCurrentDeclaration_OrTheCurrentGeneration()
    {
        var connectors = Grants().Single(g => Regex.IsMatch(g.Target, @"(?i)\bpublic\.connectors\b"));
        connectors.Privileges.Should().NotMatchRegex(@"(?i)\bevent_type_definitions\b",
            "F5 reads the declaration of the event's generation from the history; the E1 grant of the CURRENT " +
            "declaration is obsolete authority");
        connectors.Privileges.Should().NotMatchRegex(@"(?i)\bevent_type_fence_generation\b",
            "an old generation is valid for an already-accepted event; validate never reads the current one");
    }

    [Fact]
    public void GrantScript_RefusesADatabaseWithoutV042_BeforeAnyChange()
    {
        var sql = Executable();
        var firstChange = FirstPrivilegeChange(sql);
        var guard = Regex.Match(Raw(), @"(?i)to_regclass\('public\." + History + @"'\)");
        guard.Success.Should().BeTrue("the script must resolve the history table without failing on its absence");
        Regex.Match(sql, @"(?i)\bto_regclass\b").Index.Should().BeLessThan(firstChange.Index,
            "the V042 precondition must be checked before the first GRANT or REVOKE, so V041 keeps nothing partial");
        Raw().Should().Contain("Apply V042", "the refusal must name the missing prerequisite");
    }

    [Fact]
    public void GrantScript_NeverGrantsAForbiddenColumn()
    {
        foreach (var column in ForbiddenColumns)
        {
            Grants().Should().NotContain(
                g => Regex.IsMatch(g.Privileges, $@"(?i)\b{column}\b"),
                "{0} carries secrets or configuration and is outside the contract read", column);
        }
    }

    [Fact]
    public void GrantScript_GrantsNoWriteVerb_NoAll_NoSequence_NoFunction()
    {
        foreach (var verb in ForbiddenTableVerbs)
        {
            Grants().Should().NotContain(
                g => Regex.IsMatch(g.Privileges, $@"(?i)\b{verb}\b"),
                "{0} is outside the approved read-only ceiling", verb);
        }

        Grants().Should().NotContain(g => Regex.IsMatch(g.Privileges, @"(?i)\bALL\b"),
            "GRANT ALL is how a narrow role stops being narrow; REVOKE ALL is a different statement");
        Grants().Should().NotContain(g => Regex.IsMatch(g.Target, @"(?i)\b(SEQUENCE|FUNCTION|ALL\s+TABLES)\b"),
            "a read-only contract lookup needs no sequence, function or schema-wide table grant");
    }

    [Fact]
    public void GrantScript_GrantsOnlySchemaUsageAndDatabaseConnect()
    {
        var nonTable = Grants()
            .Where(g => Regex.IsMatch(g.Target, @"(?i)\b(SCHEMA|DATABASE|SEQUENCE|FUNCTION)\b"))
            .ToArray();

        nonTable.Should().HaveCount(1);
        nonTable[0].Privileges.Trim().Should().BeEquivalentTo("USAGE");
        nonTable[0].Target.Should().MatchRegex(@"(?i)\bSCHEMA\s+public\b");

        Raw().Should().MatchRegex(
            @"(?i)format\(\s*'GRANT CONNECT ON DATABASE %I TO " + Role + @"'",
            "CONNECT must be granted against current_database(), never a hard-coded database name");
    }

    [Fact]
    public void GrantScript_NormalizesBeforeGranting()
    {
        var sql = Executable();

        Regex.IsMatch(sql, $@"(?i)\bREVOKE\s+CREATE\s+ON\s+SCHEMA\s+public\s+FROM\s+{Role}\b")
            .Should().BeTrue("the runtime must never create objects");

        var tables = Regex.Match(sql, $@"(?i)\bREVOKE\s+ALL\s+PRIVILEGES\s+ON\s+ALL\s+TABLES\s+IN\s+SCHEMA\s+public\s+FROM\s+{Role}\b");
        tables.Success.Should().BeTrue(
            "re-running must remove table AND column drift (a table-level REVOKE also revokes column grants)");
        Regex.IsMatch(sql, $@"(?i)\bREVOKE\s+ALL\s+PRIVILEGES\s+ON\s+ALL\s+SEQUENCES\s+IN\s+SCHEMA\s+public\s+FROM\s+{Role}\b")
            .Should().BeTrue("sequence drift must be removed the same way");

        foreach (Match columnGrant in Regex.Matches(sql, @"(?i)\bGRANT\s+SELECT\s*\("))
        {
            tables.Index.Should().BeLessThan(columnGrant.Index,
                "the reset must precede every grant, or it would revoke the approved columns too");
        }
    }

    // ── The guard must run BEFORE anything is granted, and the verification must be exact ─────────

    [Fact]
    public void GrantScript_RefusesEveryForbiddenPostureAttributeMembershipAndOwnership_BeforeAnyChange()
    {
        var sql = Executable();
        var firstChange = FirstPrivilegeChange(sql);

        foreach (var marker in new[]
                 {
                     "rolcanlogin", "rolsuper", "rolbypassrls", "rolreplication", "rolcreatedb",
                     "rolcreaterole", "rolinherit", "pg_auth_members", "datdba", "nspowner", "relowner",
                     "proowner",
                 })
        {
            var guard = Regex.Match(sql, $@"(?i)\b{marker}\b");
            guard.Success.Should().BeTrue("the pre-grant guard must inspect {0}", marker);
            guard.Index.Should().BeLessThan(firstChange.Index,
                "{0} must be checked before the first GRANT or REVOKE — never after", marker);
        }
    }

    [Fact]
    public void GrantScript_VerifiesTheEffectiveColumnSurface_AgainstTheSameApprovedSet()
    {
        var sql = Executable();
        sql.Should().MatchRegex(@"(?i)\bhas_column_privilege\b",
            "column-level grants must be verified column by column");
        sql.Should().MatchRegex(@"(?i)\bhas_any_column_privilege\b",
            "a column-level grant on ANOTHER table is still access; table-level checks alone would miss it");

        // The verification's approved matrix is a literal, so it is read from the raw file.
        var matrix = Regex.Match(Raw(), @"(?is)matrix\s+CONSTANT\s+jsonb\s*:=\s*jsonb_build_object\((?<body>.*?)\);");
        matrix.Success.Should().BeTrue("the verification must name its approved column matrix explicitly");
        foreach (var (relation, columns) in new[] { ("connectors", ApprovedConnectorColumns), (History, ApprovedHistoryColumns) })
        {
            var array = Regex.Match(matrix.Groups["body"].Value, @"(?is)'" + relation + @"'\s*,\s*ARRAY\[(?<cols>[^\]]*)\]");
            array.Success.Should().BeTrue("the verification matrix must name {0}", relation);
            ColumnList(array.Groups["cols"].Value.Replace("'", string.Empty)).Should().BeEquivalentTo(columns,
                "the grant and its verification must agree; a widened grant with a widened check would pass silently");
        }
        Regex.Matches(matrix.Groups["body"].Value, @"ARRAY\[").Count.Should().Be(2,
            "the verification matrix names exactly the two approved relations");
    }

    // ── Privilege ownership stays out of Flyway ──────────────────────────────────────────────────

    [Fact]
    public void NoMigration_MentionsTheValidateRole()
    {
        var offenders = Directory
            .EnumerateFiles(MigrationsDirectory(), "V*.sql")
            .Where(f => Regex.IsMatch(StripCommentsAndLiterals(File.ReadAllText(f)), $@"(?i)\b{Role}\b"))
            .Select(Path.GetFileName)
            .ToArray();

        offenders.Should().BeEmpty(
            "runtime roles and their privileges are applied out-of-band; a migration naming {0} would make " +
            "Flyway the owner of a grant (V042 grants this role nothing; the F5 grant is out-of-band)", Role);
    }

    // ── The executed proof exists and can never reach real development ───────────────────────────

    [Fact]
    public void Harness_RunsTheCommittedScriptInADisposableClusterWithoutRealDevelopmentCredentials()
    {
        var path = Path.Combine(RepoRoot(), "scripts", "test-validate-contract-rls-harness.ps1");
        File.Exists(path).Should().BeTrue("the executed authority proof must stay in the repository");
        var harness = File.ReadAllText(path);

        harness.Should().Contain($"{Role}_grants.sql", "the harness must run the committed script itself");
        harness.Should().NotContain("Get-LocalPostgresOwnerPassword",
            "the harness must not need a real-development credential");
        harness.Should().NotMatchRegex(@"\b5433\b", "the real-development port must never be a target");
        harness.Should().NotMatchRegex(@"(?i)'-p'\s*,", "the disposable cluster publishes no host port");
        harness.Should().MatchRegex(@"(?i)Refusing to run: the target is not unmistakably disposable",
            "the hard disposability guard must remain");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private sealed record GrantStatement(string Privileges, string Target, string Grantee);

    private sealed record RevokeStatement(string Grantee);

    /// <summary>Every executable GRANT: privilege list (with any column list), target and grantee.</summary>
    private static GrantStatement[] Grants()
        => Regex.Matches(Executable(), @"(?is)\bGRANT\s+(?<privs>.*?)\s+ON\s+(?<target>[^;]*?)\s+TO\s+(?<grantee>\w+)")
            .Select(m => new GrantStatement(m.Groups["privs"].Value, m.Groups["target"].Value, m.Groups["grantee"].Value))
            .ToArray();

    private static RevokeStatement[] Revokes()
        => Regex.Matches(Executable(), @"(?is)\bREVOKE\s+[^;]*?\s+FROM\s+(?<grantee>\w+)\s*;")
            .Select(m => new RevokeStatement(m.Groups["grantee"].Value))
            .ToArray();

    private static Match FirstPrivilegeChange(string sql)
    {
        var first = Regex.Match(sql, @"(?i)(?<![\w.])(GRANT|REVOKE)\s");
        first.Success.Should().BeTrue("the script must change some privilege");
        return first;
    }

    private static string[] ColumnList(string text)
        => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Raw() => File.ReadAllText(GrantScriptPath());

    private static string Executable() => StripCommentsAndLiterals(Raw());

    private static string StripCommentsAndLiterals(string sql)
    {
        var text = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"--[^\r\n]*", " ");
        return Regex.Replace(text, @"'(?:[^']|'')*'", "''", RegexOptions.Singleline);
    }

    private static string GrantScriptPath()
        => Path.Combine(RepoRoot(), "infra", "docker", "postgres", "operator", $"{Role}_grants.sql");

    private static string MigrationsDirectory()
        => Path.Combine(RepoRoot(), "migrations", "postgresql");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
