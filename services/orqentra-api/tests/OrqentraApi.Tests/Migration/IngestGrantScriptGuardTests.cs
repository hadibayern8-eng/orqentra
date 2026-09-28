using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// File-level guards for the S2 operator script
/// <c>infra/docker/postgres/operator/orqentra_ingest_grants.sql</c>.
///
/// <para>
/// WHY THESE ARE STRUCTURAL AND NOT RUNTIME TESTS. The disposable harness proves what the script
/// DOES — it creates a throwaway role, runs this exact file against a throwaway database, and
/// measures the resulting privileges. What a live run cannot prove is what the file must never
/// CONTAIN. A script that quietly created its own role, or granted a write verb no test happened to
/// probe, could still produce a passing run. These assertions are the second half of that pair.
/// </para>
///
/// <para>
/// They read the REAL committed file, never a fixture, and they analyse it with comments and string
/// literals stripped first. That matters in both directions: the script's own prose names every verb
/// it refuses to grant, so an unstripped scan would fail on the documentation, and its verification
/// tail passes 'INSERT' and friends as string arguments to <c>has_table_privilege</c>, which is not a
/// grant however much it looks like one.
/// </para>
///
/// <para>
/// This file lives beside the V038/V039 freeze tests because they already assert the other half of
/// the same rule — that migrations contain no grants, precisely because the operator scripts own
/// them. <c>V039MigrationFreezeTests</c> already reads <c>orqentra_api_grants.sql</c> the same way.
/// </para>
/// </summary>
public sealed class IngestGrantScriptGuardTests
{
    private const string Role = "orqentra_ingest";

    /// <summary>Every privilege verb the role must never hold on any table.</summary>
    private static readonly string[] ForbiddenTableVerbs =
        ["INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER"];

    [Fact]
    public void GrantScript_Exists()
        => File.Exists(GrantScriptPath()).Should().BeTrue(
            "the S2 privilege model lives at infra/docker/postgres/operator/{0}_grants.sql", Role);

    [Fact]
    public void GrantScript_StopsOnFirstError()
        => Raw().Should().Contain(@"\set ON_ERROR_STOP on",
            "a privilege script that continues past a failed guard would apply a partial matrix");

    // ── S-G3 / S-G4. The script grants; it does not provision ────────────────────────────────────

    [Fact]
    public void GrantScript_NeverCreatesARole()
        => Regex.IsMatch(Executable(), @"\bCREATE\s+ROLE\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "role creation is a privileged operator action performed out-of-band; a script that " +
            "created its own role would decide its own posture");

    [Fact]
    public void GrantScript_NeverAltersARole()
        => Regex.IsMatch(Executable(), @"\bALTER\s+ROLE\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "a script that could ALTER the role could grant itself SUPERUSER or BYPASSRLS and then " +
            "pass its own guard");

    [Fact]
    public void GrantScript_NeverChangesDefaultPrivileges()
        => Regex.IsMatch(Executable(), @"\bALTER\s+DEFAULT\s+PRIVILEGES\b", RegexOptions.IgnoreCase)
            .Should().BeFalse("a future table must not arrive pre-granted to this role");

    [Fact]
    public void GrantScript_NeverChangesOwnership()
        => Regex.IsMatch(Executable(), @"\bOWNER\s+TO\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "an owner holds implicit rights over its object regardless of the grant matrix");

    // ── S-G5 / S-G6 / S-G7. Nothing beyond the approved matrix ───────────────────────────────────

    [Fact]
    public void GrantScript_GrantsNoWriteVerb()
    {
        foreach (var verb in ForbiddenTableVerbs)
        {
            Grants().Should().NotContain(
                g => Regex.IsMatch(g.Privileges, $@"\b{verb}\b", RegexOptions.IgnoreCase),
                "{0} is outside the approved read-only ceiling", verb);
        }
    }

    [Fact]
    public void GrantScript_GrantsNoSequencePrivilege()
        => Grants().Should().NotContain(
            g => Regex.IsMatch(g.Target, @"\bSEQUENCE", RegexOptions.IgnoreCase),
            "a SELECT-only role advances nothing, so it needs no sequence");

    [Fact]
    public void GrantScript_NeverGrantsAll()
        => Grants().Should().NotContain(
            g => Regex.IsMatch(g.Privileges, @"\bALL\b", RegexOptions.IgnoreCase),
            "GRANT ALL is how a narrow role stops being narrow; REVOKE ALL is a different statement");

    [Fact]
    public void GrantScript_NeverGrantsWithGrantOption()
        => Regex.IsMatch(Executable(), @"\bWITH\s+GRANT\s+OPTION\b", RegexOptions.IgnoreCase)
            .Should().BeFalse("this role must not be able to re-grant what it holds");

    // ── S-G8. Exactly one table target, and it is connectors ─────────────────────────────────────

    [Fact]
    public void GrantScript_GrantsSelectOnConnectorsExactlyOnce()
    {
        var tableGrants = Grants()
            .Where(g => !Regex.IsMatch(g.Target, @"\b(SCHEMA|DATABASE|SEQUENCE|FUNCTION)\b",
                                       RegexOptions.IgnoreCase))
            .ToArray();

        tableGrants.Should().HaveCount(1,
            "the S3 binding read needs one table; every additional target is privilege the runtime " +
            "cannot justify");

        tableGrants[0].Target.Should().MatchRegex(@"(?i)\bpublic\.connectors\b");
        tableGrants[0].Privileges.Trim().Should().BeEquivalentTo("SELECT");
    }

    [Fact]
    public void GrantScript_GrantsOnlySchemaUsageAndDatabaseConnect()
    {
        // USAGE on public is the only non-table grant written directly. CONNECT is issued through
        // EXECUTE format(...) so the database name comes from current_database() rather than a
        // literal, which also means it lives inside a string and is deliberately absent here.
        var nonTable = Grants()
            .Where(g => Regex.IsMatch(g.Target, @"\b(SCHEMA|DATABASE|SEQUENCE|FUNCTION)\b",
                                      RegexOptions.IgnoreCase))
            .ToArray();

        nonTable.Should().HaveCount(1);
        nonTable[0].Privileges.Trim().Should().BeEquivalentTo("USAGE");
        nonTable[0].Target.Should().MatchRegex(@"(?i)\bSCHEMA\s+public\b");

        Raw().Should().MatchRegex(
            @"(?i)format\(\s*'GRANT CONNECT ON DATABASE %I TO " + Role + @"'",
            "CONNECT must be granted against current_database(), never a hard-coded database name");
    }

    [Fact]
    public void GrantScript_RevokesCreateOnPublicAndResetsTheMatrix()
    {
        var sql = Executable();

        Regex.IsMatch(sql, $@"(?i)\bREVOKE\s+CREATE\s+ON\s+SCHEMA\s+public\s+FROM\s+{Role}\b")
            .Should().BeTrue("the runtime must never create objects");

        Regex.IsMatch(sql, $@"(?i)\bREVOKE\s+ALL\s+PRIVILEGES\s+ON\s+ALL\s+TABLES\s+IN\s+SCHEMA\s+public\s+FROM\s+{Role}\b")
            .Should().BeTrue("re-running must remove privilege drift, not merely add");

        Regex.IsMatch(sql, $@"(?i)\bREVOKE\s+ALL\s+PRIVILEGES\s+ON\s+ALL\s+SEQUENCES\s+IN\s+SCHEMA\s+public\s+FROM\s+{Role}\b")
            .Should().BeTrue("sequence drift must be removed the same way");
    }

    // ── The guard must run BEFORE anything is granted ────────────────────────────────────────────

    [Fact]
    public void GrantScript_RefusesEveryForbiddenPostureAttribute()
    {
        var sql = Executable();

        foreach (var attribute in new[]
                 {
                     "rolcanlogin", "rolsuper", "rolbypassrls", "rolreplication",
                     "rolcreatedb", "rolcreaterole", "rolinherit",
                 })
        {
            sql.Should().MatchRegex($@"(?i)\b{attribute}\b",
                "the pre-grant guard must inspect {0}; a posture it does not read is a posture it " +
                "cannot refuse", attribute);
        }

        sql.Should().MatchRegex(@"(?i)\bpg_auth_members\b",
            "membership can preserve effective privileges across REVOKE ALL, so it must be refused " +
            "before granting");
    }

    [Fact]
    public void GrantScript_GuardsPrecedeEveryPrivilegeChange()
    {
        // The ordering IS the security property. Verifying posture after granting would mean the
        // privileges had already landed on an identity the script then declared unacceptable.
        var sql = Executable();

        var membershipGuard = Regex.Match(sql, @"(?i)\bpg_auth_members\b");
        membershipGuard.Success.Should().BeTrue();

        var firstChange = Regex.Match(sql, @"(?i)(?<![\w.])(GRANT|REVOKE)\s");
        firstChange.Success.Should().BeTrue("the script must change some privilege");

        membershipGuard.Index.Should().BeLessThan(firstChange.Index,
            "every fail-closed guard must be evaluated before the first GRANT or REVOKE");
    }

    // ── S-G9. Privilege ownership stays out of Flyway ────────────────────────────────────────────

    [Fact]
    public void NoMigration_MentionsTheIngestRole()
    {
        var offenders = Directory
            .EnumerateFiles(MigrationsDirectory(), "V*.sql")
            .Where(f => Regex.IsMatch(StripCommentsAndLiterals(File.ReadAllText(f)),
                                      $@"\b{Role}\b", RegexOptions.IgnoreCase))
            .Select(Path.GetFileName)
            .ToArray();

        offenders.Should().BeEmpty(
            "runtime roles and their privileges are applied out-of-band by a privileged operator; a " +
            "migration that named {0} would make Flyway the owner of a grant", Role);
    }

    // ── Helpers — same shape as the neighbouring freeze tests ────────────────────────────────────

    private sealed record GrantStatement(string Privileges, string Target);

    /// <summary>Every executable GRANT in the script, split into its privilege list and its target.</summary>
    private static GrantStatement[] Grants()
        => Regex.Matches(Executable(), @"(?i)\bGRANT\s+(?<privs>[^;]*?)\s+ON\s+(?<target>[^;]*?)\s+TO\s+")
            .Select(m => new GrantStatement(m.Groups["privs"].Value, m.Groups["target"].Value))
            .ToArray();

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
