using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// BUILD ORDER STEP 12, S12-G3 — the per-organization graph routing authority (D-G4 Option A), pinned statically.
///
/// The behavioural proof is the disposable real-PostgreSQL harness <c>scripts/test-graph-routing-harness.ps1</c> (fresh and
/// upgrade paths, backfill, constraints, the route guard, the creation invariant, plan change, RLS both ways, the resolver's
/// read-only surface and the mutation matrix). These guards pin what the harness cannot: that V045 is frozen and is the
/// highest migration; that it creates no role, grant, policy weakening or SECURITY DEFINER function; that nothing follows a
/// plan change; that the route stores no graph name or secret; and that no runtime code — the API above all — writes it.
/// </summary>
public sealed class GraphRoutingAuthorityGuardTests
{
    private const string V045File = "V045__organization_graph_routing_authority.sql";
    /// <summary>The frozen bytes. V045 is never edited again: a correction is V046.</summary>
    private const string V045Sha256 = "f7ea0c7ff9731f914f5895697e9ec2002426d1105903b57663f0ec40e58c64f3";

    [Fact]
    public void V045_IsFrozen_AndIsTheHighestMigration()
    {
        Sha256(Migration(V045File)).Should().Be(V045Sha256, "V045 is frozen; any correction is V046 or later");
        Directory.EnumerateFiles(MigrationsDir(), "V045__*").Select(Path.GetFileName).Should().Equal([V045File]);
        Directory.EnumerateFiles(MigrationsDir(), "V*__*.sql").Select(Path.GetFileName)
            .Select(n => Regex.Match(n!, @"^V(\d+)__")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
            .Max().Should().Be(45, "nothing follows V045");
    }

    [Fact]
    public void V045_CreatesNoRoleGrantOrDefinerFunction_AndForcesRowLevelSecurity()
    {
        var executable = StripCommentsAndLiterals(File.ReadAllText(Migration(V045File)));

        foreach (var forbidden in new[]
                 {
                     @"\bCREATE\s+ROLE\b", @"\bALTER\s+ROLE\b", @"\bGRANT\b", @"\bPASSWORD\b", @"\bSECURITY\s+DEFINER\b",
                     @"(?<![A-Za-z_])BYPASSRLS(?![A-Za-z_])", @"\bDISABLE\s+ROW\s+LEVEL\s+SECURITY\b", @"\bNO\s+FORCE\b",
                     @"\bDROP\b", @"\bCREATE\s+EXTENSION\b", @"\bIF\s+(NOT\s+)?EXISTS\s+public\b", @"\bOWNER\s+TO\b",
                     @"\bSET\s+ROLE\b", @"\bag_catalog\b", @"\borq_graph\b",
                 })
            Regex.IsMatch(executable, "(?i)" + forbidden).Should().BeFalse("V045 must not contain /{0}/", forbidden);

        executable.Should().Contain("ALTER TABLE public.organization_graph_routing ENABLE ROW LEVEL SECURITY;");
        executable.Should().Contain("ALTER TABLE public.organization_graph_routing FORCE ROW LEVEL SECURITY;");
        Regex.Matches(executable, @"(?i)\bCREATE\s+POLICY\b").Should().HaveCount(1);
        Regex.Matches(executable, @"(?i)\bCREATE\s+FUNCTION\b").Should().HaveCount(2);
        Regex.Matches(executable, @"(?is)CREATE\s+FUNCTION\b.*?\bAS\b")
            .Select(m => Normalize(m.Value))
            .Should().OnlyContain(f => f.Contains("SECURITY INVOKER SET search_path = pg_catalog", StringComparison.Ordinal),
                "both routing functions are SECURITY INVOKER with a pinned search_path");
        Regex.Matches(executable, @"(?is)\bREVOKE\b.*?;").Select(m => Normalize(m.Value)).Should().Equal(
            "REVOKE ALL ON FUNCTION public.organization_graph_routing_guard() FROM PUBLIC;",
            "REVOKE ALL ON FUNCTION public.organization_graph_routing_establish() FROM PUBLIC;");
    }

    [Fact]
    public void V045_PlanChangeIsNotACutover_AndRoutesAreBornFromThePlan()
    {
        var executable = StripCommentsAndLiterals(File.ReadAllText(Migration(V045File)));
        var triggers = Regex.Matches(executable, @"(?is)CREATE\s+TRIGGER\b.*?;").Select(m => Normalize(m.Value)).ToList();
        triggers.Should().Equal(
            "CREATE TRIGGER organization_graph_routing_guard BEFORE INSERT OR UPDATE OR DELETE ON public.organization_graph_routing FOR EACH ROW EXECUTE FUNCTION public.organization_graph_routing_guard();",
            "CREATE TRIGGER organization_graph_routing_guard_truncate BEFORE TRUNCATE ON public.organization_graph_routing FOR EACH STATEMENT EXECUTE FUNCTION public.organization_graph_routing_guard();",
            "CREATE TRIGGER set_updated_at BEFORE UPDATE ON public.organization_graph_routing FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();",
            "CREATE TRIGGER organization_graph_routing_establish AFTER INSERT ON public.organizations FOR EACH ROW EXECUTE FUNCTION public.organization_graph_routing_establish();");
        triggers.Should().NotContain(t => t.Contains("tenant_plans", StringComparison.Ordinal), "a plan-default change is never a cutover");
        triggers.Should().NotContain(t => Regex.IsMatch(t, @"(?i)UPDATE\b[^;]*ON public\.organizations\b"), "an organization plan change is never a cutover");
        // Every new and backfilled route is unprovisioned at its plan default; nothing is provisioned here.
        Regex.Matches(File.ReadAllText(Migration(V045File)), @"INSERT INTO public\.organization_graph_routing \(organization_id, effective_engine, routing_state\)")
            .Should().HaveCount(2);
        Regex.Matches(executable, @"(?i)\bUPDATE\s+public\.organization_graph_routing\b").Should().BeEmpty("V045 performs no transition");
    }

    [Fact]
    public void V045_StoresNoGraphNameOrSecret()
    {
        var text = File.ReadAllText(Migration(V045File));
        var table = Regex.Match(text, @"(?s)CREATE TABLE public\.organization_graph_routing \((.*?)\r?\n\);").Groups[1].Value;
        table.Should().NotBeEmpty();
        var columns = Regex.Matches(table, @"(?m)^    ([a-z0-9_]+)\s+(UUID|TEXT|TIMESTAMPTZ|BIGINT)\b").Select(m => m.Groups[1].Value).ToList();
        columns.Should().Equal("organization_id", "effective_engine", "routing_state", "target_engine", "previous_engine",
            "previous_retained_until", "neo4j_uri", "neo4j_credential_ref", "revision", "created_at", "updated_at");
        columns.Should().NotContain(c => Regex.IsMatch(c, "password|secret|token|graph_name|namespace|username"));
        table.Should().Contain("neo4j_credential_ref ~ '^vault:secret/orqentra/[a-z]{1,32}/organizations/");
        table.Should().Contain("split_part(neo4j_credential_ref, '/', 5) = organization_id::TEXT");
        table.Should().Contain("neo4j_uri ~ '^neo4j[+]s://");
    }

    [Fact]
    public void NoRuntimeCode_WritesTheGraphRoute_AndTheApiNeverMentionsIt()
    {
        var root = RepoRoot();
        var runtime = new[] { "services", "packages", "apps", "tools" }
            .Select(d => Path.Combine(root, d)).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}dist{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}tests{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}test{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !Regex.IsMatch(f, @"\.(spec|test)\.[a-z]+$|\.e2e\.|__tests__")
                        && Regex.IsMatch(f, @"\.(cs|ts|tsx|js|sql)$"))
            .Where(f => File.ReadAllText(f).Contains("organization_graph_routing", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();

        runtime.Should().Equal(
            ["packages/shared-graph/src/graph-routing.ts", "services/orqentra-resolve/src/entity-mount/registry-database.ts",
             "services/orqentra-resolve/src/routing/graph-route.ts", "services/orqentra-resolve/src/routing/pg-graph-route-reader.ts"],
            "only the resolver reads the route (its posture check and its read-only route reader; graph-route.ts and the unmounted "
            + "shared-graph selector name it in documentation only); the API, the frontend and every other runtime have no "
            + "graph-routing surface");
        foreach (var f in runtime)
            Regex.IsMatch(File.ReadAllText(Path.Combine(root, f)), @"(?i)\b(INSERT\s+INTO|UPDATE|DELETE\s+FROM|TRUNCATE)\s+(public\.)?organization_graph_routing\b")
                .Should().BeFalse("{0} must never write the graph route", f);
    }

    private static string Normalize(string statement) => Regex.Replace(statement, @"\s+", " ").Trim();

    private static string StripCommentsAndLiterals(string sql)
    {
        var text = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"--[^\r\n]*", " ");
        return Regex.Replace(text, @"'(?:[^']|'')*'", "''", RegexOptions.Singleline);
    }

    private static string Sha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
    private static string MigrationsDir() => Path.Combine(RepoRoot(), "migrations", "postgresql");
    private static string Migration(string file) => Path.Combine(MigrationsDir(), file);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
