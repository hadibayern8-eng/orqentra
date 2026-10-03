using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// RUNTIME EVENT-TYPE H1c-F2a — the orqentra_event_type_fence OWNER-ROLE BOOTSTRAP, pinned statically.
///
/// <para>
/// The behaviour (create, idempotency, every drift refused, INHERIT normalized, nothing else touched) is proved on a
/// real disposable PostgreSQL cluster by <c>scripts/test-event-type-fence-role-harness.ps1</c>. These guards pin what
/// must stay true of the committed script and the repository in between: the exact attribute set, no password, no grant,
/// no object creation, the posture contract V042 will embed, and that NO V042 object exists yet — not in the migration
/// chain and not in any production source.
/// </para>
/// </summary>
public sealed class EventTypeFenceRoleBootstrapGuardTests
{
    private const string Role = "orqentra_event_type_fence";

    private static readonly string[] ExactAttributes =
        ["NOLOGIN", "NOSUPERUSER", "NOBYPASSRLS", "NOCREATEDB", "NOCREATEROLE", "NOREPLICATION", "NOINHERIT"];

    [Fact]
    public void TheScript_CreatesTheRole_WithExactlyTheApprovedAttributes_AndNoPassword()
    {
        var code = Executable();

        var create = Regex.Match(code, @"CREATE\s+ROLE\s+" + Role + @"\s+([A-Z\s]+);");
        create.Success.Should().BeTrue("the script must create the role when it is absent");
        create.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Should().BeEquivalentTo(ExactAttributes, "the role is created with exactly the approved posture, nothing more");

        Regex.IsMatch(code, @"\bPASSWORD\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "the role never logs in: the script must never set, read back or request a password");
        Regex.IsMatch(code, @"(?<!NO)\b(LOGIN|SUPERUSER|BYPASSRLS|CREATEDB|CREATEROLE|REPLICATION|INHERIT)\b(?=\s*[;\s])", RegexOptions.None)
            .Should().BeFalse("no statement may grant a privileged attribute (the checks read rol* catalog columns, never these keywords)");
        code.Should().Contain("IF NOT FOUND THEN", "creation happens only when the role is absent (idempotent)");
    }

    [Fact]
    public void TheScript_RefusesEveryDangerousDrift_AndNormalizesOnlyInherit()
    {
        var code = Executable();
        foreach (var column in new[] { "rolcanlogin", "rolsuper", "rolbypassrls", "rolcreatedb", "rolcreaterole", "rolreplication" })
        {
            Regex.IsMatch(code, $@"IF\s+r\.{column}\s+THEN\s+RAISE\s+EXCEPTION").Should().BeTrue(
                "drift in {0} must be refused, never repaired", column);
        }

        code.Should().Contain("rolpassword IS NOT NULL", "a password on the role is refused");
        code.Should().Contain("pg_auth_members WHERE member = fence_oid OR roleid = fence_oid",
            "a membership in EITHER direction is refused — no runtime role may become a member of the fence owner");
        // Each arm is pinned with its connective, so neutralizing one (e.g. "IF false AND EXISTS") is caught.
        foreach (var (arm, why) in new[]
                 {
                     (@"IF\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_class\s+WHERE relowner = fence_oid\)", "relation ownership"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_namespace\s+WHERE nspowner = fence_oid\)", "schema ownership"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_database\s+WHERE datdba\s+= fence_oid\)", "database ownership"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_type t\s+WHERE t\.typowner = fence_oid\)", "type ownership"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_proc p", "function ownership"),
                     (@"IF\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_class c, LATERAL pg_catalog\.aclexplode\(c\.relacl\)", "table privileges"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_attribute att, LATERAL pg_catalog\.aclexplode\(att\.attacl\)", "column privileges"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_namespace n, LATERAL pg_catalog\.aclexplode\(n\.nspacl\)", "schema privileges"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_database d, LATERAL pg_catalog\.aclexplode\(d\.datacl\)", "database privileges"),
                     (@"OR\s+EXISTS\s*\(SELECT 1 FROM pg_catalog\.pg_default_acl WHERE defaclrole = fence_oid\)", "default ACLs it owns"),
                 })
        {
            Regex.IsMatch(code, arm).Should().BeTrue("the {0} arm must be present and live", why);
        }
        Regex.IsMatch(code, @"IF\s+(false|true|NOT\s+true)\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "no check may be short-circuited by a constant");

        Regex.Matches(code, @"ALTER\s+ROLE\s+" + Role + @"\s+NOINHERIT;").Count.Should().Be(1,
            "INHERIT -> NOINHERIT is the ONE normalized drift (it only removes privilege)");
        Regex.Matches(code, @"ALTER\s+ROLE").Count.Should().Be(1, "no other attribute is ever altered — drift is refused instead");
    }

    [Fact]
    public void TheScript_GrantsNothing_CreatesNoObject_AndTransfersNoOwnership()
    {
        var code = Executable();

        Regex.IsMatch(code, @"\bGRANT\b").Should().BeFalse(
            "before V042 nothing is granted in advance — V042 grants exactly what its functions need");
        Regex.IsMatch(code, @"\bREVOKE\b").Should().BeFalse("the script does not touch any other role's privileges");
        Regex.IsMatch(code, @"CREATE\s+(TABLE|FUNCTION|PROCEDURE|TRIGGER|SCHEMA|VIEW|SEQUENCE|INDEX)\b").Should().BeFalse(
            "no placeholder object is created: V042 owns its own objects");
        Regex.IsMatch(code, @"\bOWNER\s+TO\b").Should().BeFalse("ownership is transferred by V042 itself, never here");
        Regex.IsMatch(code, @"\b(orqentra_api|orqentra_ingest|orqentra_validate|orqentra_iam|orqentra_dev)\b").Should().BeFalse(
            "the bootstrap names no other role");
        code.Should().MatchRegex(@"^\s*\\set ON_ERROR_STOP on\s+BEGIN;", "one transaction: a refusal changes nothing");
        code.TrimEnd().Should().EndWith("COMMIT;");
    }

    [Fact]
    public void ThePostureContract_IsDelimited_AndAssertsEveryRequiredProperty()
    {
        var contract = Contract();

        contract.Should().Contain("does not exist", "the contract refuses an absent role");
        foreach (var column in new[] { "rolcanlogin", "rolsuper", "rolbypassrls", "rolcreatedb", "rolcreaterole", "rolreplication", "rolinherit" })
            contract.Should().Contain("r." + column, "the contract asserts {0}", column);
        contract.Should().Contain("pg_auth_members WHERE member = r.oid OR roleid = r.oid", "the contract asserts zero memberships");
        Regex.IsMatch(StripCommentsAndLiterals(contract), @"\b(ALTER|CREATE|GRANT|REVOKE|DROP)\b").Should().BeFalse(
            "the contract only ASSERTS — V042 must never repair the prerequisite");
        contract.Should().NotContain("pg_authid",
            "the contract reads only pg_roles / pg_auth_members, so V042 can assert it under any migration identity");
    }

    /// <summary>
    /// H1c-F2a pinned that no V042 object existed. H1c-F2 created V042 — the ONLY other place the fence objects and the
    /// role may be named. This guard keeps the rest of production source from consuming them before F3/F4/F5.
    /// </summary>
    [Fact]
    public void TheFenceObjects_AreNamedOnlyByTheBootstrapAndV042_InProductionSource()
    {
        var migrations = Path.Combine(RepoRoot(), "migrations", "postgresql");
        Directory.EnumerateFiles(migrations, "V042__*").Select(Path.GetFileName)
            .Should().Equal(["V042__event_type_fence_persistence.sql"], "H1c-F2 is the one fence migration");
        // A .NET search pattern has no character classes ("V04[3-9]__*" matched nothing), so parse every version.
        Directory.EnumerateFiles(migrations, "V*__*.sql").Select(Path.GetFileName)
            .Select(n => Regex.Match(n!, @"^V(\d+)__"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
            .Max().Should().Be(43, "V043 (Connector Scheduler Identity SI-1, the scheduler policy) is the highest migration; "
                + "it names no fence object (this scan proves it)");

        var sources = new[] { "services", "tools", "packages", "infra", "migrations" }
            .Select(d => Path.Combine(RepoRoot(), d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}dist{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}")
                     && !f.EndsWith(".md", StringComparison.Ordinal)
                     && !f.EndsWith(".spec.ts", StringComparison.Ordinal)   // co-located TypeScript tests are tests
                     && Regex.IsMatch(Path.GetExtension(f), @"^\.(cs|ts|sql|ps1|json|ya?ml)$"))
            .ToList();
        sources.Should().NotBeEmpty("anti-vacuity: the scan must see production sources");

        // The bootstrap names the history table only inside a string literal (its rerun allowance for V042's exact
        // grants); V042 creates it. No other production file — API, ingest, validate, tools, operator grants — may
        // mention the fence objects or the owner role until F3/F4/F5 are separately authorized.
        static bool Authorized(string f) =>
            f.EndsWith("orqentra_event_type_fence_grants.sql", StringComparison.Ordinal)
            || f.EndsWith("V042__event_type_fence_persistence.sql", StringComparison.Ordinal);

        // H1c-F3: the API's ONE ownership read selects the generation column - and that is the only production reader
        // of it (ingest and validate consume the fence only from F4 / F5). The history table and the owner role stay
        // V042 / bootstrap-only.
        static bool ApiOwnershipRead(string f) =>
            f.EndsWith(Path.Combine("Connectors", "PostgresConnectorRepository.cs"), StringComparison.Ordinal);

        // H1c-F4: ingest verifies the request fence against the generation column (its binding read) and stamps the
        // raw header of the same name. It never reads the history table and never names the owner role.
        static bool IngestFence(string f) =>
            f.Contains(Path.Combine("services", "orqentra-ingest", "src") + Path.DirectorySeparatorChar, StringComparison.Ordinal);

        // H1c-F5: validate consumes the raw fence header and reads the HISTORY row of that generation (never the current
        // generation column); its operator grant script grants exactly those history columns, and its raw-backlog
        // barrier tool names the header. It never names the owner role.
        static bool ValidateFence(string f) =>
            f.Contains(Path.Combine("services", "orqentra-validate", "src") + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || f.Contains(Path.Combine("services", "orqentra-validate", "tools") + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || f.EndsWith("orqentra_validate_grants.sql", StringComparison.Ordinal);

        foreach (var (token, alsoAllowed) in new (string, Func<string, bool>)[]
                 {
                     ("event_type_fence_generation", f => ApiOwnershipRead(f) || IngestFence(f) || ValidateFence(f)),
                     // ...and the closed run-failure reason code 'event_type_fence_superseded', in the fence's own messages.
                     ("event_type_fence_", f => ApiOwnershipRead(f) || IngestFence(f) || ValidateFence(f)
                         || f.EndsWith(Path.Combine("EventTypeFence", "ConnectorEventTypeFence.cs"), StringComparison.Ordinal)),
                     ("connector_event_type_declaration_generations", ValidateFence),
                     (Role, _ => false),
                 })
        {
            sources.Where(f => !Authorized(f) && !alsoAllowed(f))
                .Where(f => File.ReadAllText(f).Contains(token, StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(RepoRoot(), f))
                .Should().BeEmpty("no other production code, tool or grant script consumes '{0}'", token);
        }

        // Validate's own grant script never grants the CURRENT generation column (old generations are valid by design).
        var validateGrants = StripCommentsAndLiterals(File.ReadAllText(sources.Single(f => f.EndsWith("orqentra_validate_grants.sql", StringComparison.Ordinal))));
        Regex.IsMatch(validateGrants, @"(?is)\bGRANT\s+SELECT\s*\([^)]*\bevent_type_fence_generation\b").Should().BeFalse(
            "validate never reads connectors.event_type_fence_generation");

        // The API repository names the generation exactly in its ownership statement and its materialization, nowhere else.
        var repository = File.ReadAllText(sources.Single(ApiOwnershipRead));
        Regex.Matches(repository, "event_type_fence_[a-z_]+").Select(m => m.Value).Distinct()
            .Should().Equal(["event_type_fence_generation"], "the API reads the generation column, never the history");
        repository.Should().Contain("c.event_type_fence_generation            AS event_type_fence_generation,");
        Executable().Should().NotContain("connector_event_type_declaration_generations",
            "even the bootstrap names the history table only inside a literal, and creates nothing");
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private static string Raw() => File.ReadAllText(
        Path.Combine(RepoRoot(), "infra", "docker", "postgres", "operator", $"{Role}_grants.sql"));

    private static string Executable() => StripCommentsAndLiterals(Raw());

    private static string Contract()
    {
        var m = Regex.Match(Raw(), @"(?s)-- BEGIN EVENT-TYPE FENCE ROLE POSTURE CONTRACT\r?\n(.*?)-- END EVENT-TYPE FENCE ROLE POSTURE CONTRACT");
        m.Success.Should().BeTrue("the posture contract must be delimited so V042 can embed it byte-for-byte");
        return m.Groups[1].Value;
    }

    private static string StripCommentsAndLiterals(string sql)
    {
        var text = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"--[^\r\n]*", " ");
        return Regex.Replace(text, @"'(?:[^']|'')*'", "''", RegexOptions.Singleline);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
