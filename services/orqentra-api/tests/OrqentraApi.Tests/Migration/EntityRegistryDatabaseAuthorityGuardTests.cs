using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// BUILD ORDER STEP 13, S13-2 — the entity registry database authority, pinned statically.
///
/// The behavioural proof is the disposable real-PostgreSQL harness <c>scripts/test-entity-registry-authority-harness.ps1</c>
/// (the empty-table refusal, the exact catalog shape, tenant-safe FKs, exact identity, U1 / U2 / U3, the transition guard
/// role matrix as the literal runtime logins, RLS, the resolver / API column surfaces, drift and the mutation matrix).
/// These guards pin what the harness cannot: that V044 is frozen and is the only new migration; that it creates no
/// role, grant, policy or SECURITY DEFINER function and never weakens row level security; that the resolver bootstrap
/// and grant scripts carry the SAME column matrix byte-for-byte and grant nothing table-level; that the API's entity
/// section never reads the evidence digests and never inserts or deletes; and that no runtime code uses any of it yet
/// (S13-3 owns the resolver; S13-5 the credential; S13-6 the API).
/// </summary>
public sealed class EntityRegistryDatabaseAuthorityGuardTests
{
    private const string V044File = "V044__entity_registry_authority.sql";
    /// <summary>The frozen bytes. V044 is never edited again: a correction is V045.</summary>
    private const string V044Sha256 = "e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c";
    private const string MatrixBegin = "-- BEGIN RESOLVER COLUMN MATRIX";
    private const string MatrixEnd = "-- END RESOLVER COLUMN MATRIX";

    // ── V044: frozen, the only new migration ───────────────────────────────────────────────────────────

    [Fact]
    public void V044_IsFrozen_AndOnlyV045FollowsIt()
    {
        Sha256(Migration(V044File)).Should().Be(V044Sha256, "V044 is frozen; any correction is V045 or later");
        Sha256(Migration("V043__scheduler_enumeration_policy.sql"))
            .Should().Be("bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d", "V043 stays frozen");
        Directory.EnumerateFiles(MigrationsDir(), "V044__*").Select(Path.GetFileName).Should().Equal([V044File]);
        Directory.EnumerateFiles(MigrationsDir(), "V*__*.sql").Select(Path.GetFileName)
            .Select(n => Regex.Match(n!, @"^V(\d+)__")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
            .Max().Should().Be(45, "only V045 (the S12-G3 graph routing authority, pinned by "
                + "GraphRoutingAuthorityGuardTests) follows V044");
    }

    [Fact]
    public void V044_CreatesNoRoleGrantPolicyOrDefinerFunction_AndNeverWeakensRls()
    {
        var executable = StripCommentsAndLiterals(File.ReadAllText(Migration(V044File)));

        foreach (var forbidden in new[]
                 {
                     @"\bCREATE\s+ROLE\b", @"\bALTER\s+ROLE\b", @"\bDROP\s+ROLE\b", @"\bGRANT\b", @"\bPASSWORD\b",
                     @"\bSECURITY\s+DEFINER\b", @"(?<![A-Za-z_])BYPASSRLS(?![A-Za-z_])", @"\bCREATE\s+POLICY\b",
                     @"\bALTER\s+POLICY\b", @"\bDROP\s+POLICY\b", @"\bDISABLE\s+ROW\s+LEVEL\s+SECURITY\b", @"\bNO\s+FORCE\b",
                     @"\bINSERT\s+INTO\b", @"\bUPDATE\s+\w+(\.\w+)?\s+SET\b", @"\bDELETE\s+FROM\b", @"\bTRUNCATE\b",
                     @"\bALTER\s+TABLE\s+\S+\s+OWNER\b", @"\bSET\s+ROLE\b", @"\bconnector_event_type_declaration_generations\b",
                     @"\bevent_type_fence", @"\borqentra_scheduler\b",
                 })
        {
            Regex.IsMatch(executable, "(?i)" + forbidden).Should().BeFalse("V044 must not contain /{0}/", forbidden);
        }

        // The ONLY privilege statement: hardening the guard function against PUBLIC (the V042 precedent).
        Regex.Matches(executable, @"(?i)\bREVOKE\b").Should().HaveCount(1);
        Normalize(Regex.Match(executable, @"(?is)\bREVOKE\b.*?;").Value).Should().Be(
            "REVOKE ALL ON FUNCTION public.entity_merge_proposal_guard_transition() FROM PUBLIC;");

        // Exactly one function, SECURITY INVOKER with a fixed search_path, and exactly one trigger.
        Regex.Matches(executable, @"(?i)\bCREATE\s+(OR\s+REPLACE\s+)?FUNCTION\b").Should().HaveCount(1);
        Regex.IsMatch(executable, @"(?is)CREATE\s+FUNCTION\s+public\.entity_merge_proposal_guard_transition\(\).*?SECURITY\s+INVOKER\s+SET\s+search_path\s*=\s*pg_catalog")
            .Should().BeTrue("the guard is SECURITY INVOKER with search_path = pg_catalog");
        Regex.Matches(executable, @"(?i)\bCREATE\s+TRIGGER\b").Should().HaveCount(1);
        Regex.IsMatch(executable, @"(?is)CREATE\s+TRIGGER\s+entity_merge_proposal_guard_transition\s+BEFORE\s+UPDATE\s+ON\s+public\.entity_merge_proposals\s+FOR\s+EACH\s+ROW")
            .Should().BeTrue();

        // The single extension, IF NOT EXISTS (V001 precedent), and it is asserted afterwards.
        Normalize(Regex.Match(executable, @"(?is)CREATE\s+EXTENSION\b.*?;").Value).Should().Be("CREATE EXTENSION IF NOT EXISTS pg_trgm;");
        Regex.Matches(executable, @"(?i)\bCREATE\s+EXTENSION\b").Should().HaveCount(1);
    }

    [Fact]
    public void V044_RefusesNonEmptyTables_BeforeAnyChange()
    {
        var text = File.ReadAllText(Migration(V044File));
        var guard = text.IndexOf("is not empty", StringComparison.Ordinal);
        guard.Should().BeGreaterThan(0, "anti-vacuity: the empty-table refusal must exist");
        foreach (var table in new[] { "entity_canonical", "entity_aliases", "entity_merge_proposals" })
            text.Should().Contain($"IF EXISTS (SELECT 1 FROM public.{table}) THEN", "{0} is checked", table);

        foreach (var change in new[] { "CREATE EXTENSION", "ALTER TABLE", "CREATE INDEX", "CREATE UNIQUE INDEX", "CREATE FUNCTION", "DROP INDEX" })
            text.IndexOf(change, StringComparison.Ordinal).Should().BeGreaterThan(guard, "{0} must come after the refusal", change);

        text.Should().Contain("IF NOT (SELECT r.rolsuper OR r.rolbypassrls FROM pg_catalog.pg_roles r WHERE r.rolname = current_user) THEN",
            "the empty check must see every tenant despite FORCE row level security");
    }

    [Fact]
    public void V044_TransitionGuard_BindsEachTransitionToItsRuntimeRole()
    {
        var text = File.ReadAllText(Migration(V044File));
        var body = Regex.Match(text, @"(?s)AS \$fn\$(.*?)\$fn\$").Groups[1].Value;
        body.Should().NotBeEmpty();

        body.Should().Contain("IF OLD.status <> 'pending' THEN", "terminal rows are immutable");
        body.Should().Contain("IF current_user = 'orqentra_resolve' THEN");
        body.Should().Contain("ELSIF current_user = 'orqentra_api' THEN");
        Normalize(Regex.Match(body, @"(?s)IF current_user = 'orqentra_resolve' THEN\s*IF NOT \((.*?)\) THEN").Groups[1].Value).Should().Be(
            "NEW.status = 'superseded' AND NEW.superseded_reason = 'evidence_changed' AND NEW.reviewed_by IS NULL AND NEW.reviewed_at IS NULL");
        Normalize(Regex.Match(body, @"(?s)ELSIF current_user = 'orqentra_api' THEN\s*IF NOT \((.*?)\) THEN\s*RAISE").Groups[1].Value).Should().Be(
            "(NEW.status IN ('approved', 'rejected') AND NEW.superseded_at IS NULL AND NEW.superseded_reason IS NULL) OR (NEW.status = 'superseded' AND NEW.superseded_reason = 'entity_merged' AND NEW.reviewed_by IS NULL AND NEW.reviewed_at IS NULL)");
        Regex.IsMatch(body, @"(?s)ELSE\s+RAISE EXCEPTION 'role % may not change the status").Should().BeTrue("every other role is refused");
        foreach (var column in new[] { "id", "organization_id", "source_entity_id", "target_entity_id", "subject_alias_id",
                                       "evidence_fingerprint", "confidence_score", "origin", "evidence_type", "proposed_by", "created_at" })
            body.Should().Contain($"NEW.{column} IS DISTINCT FROM OLD.{column}", "{0} is immutable", column);
        body.Should().NotMatchRegex(@"(?i)\bEXECUTE\b", "no dynamic SQL in the guard");
    }

    // ── The resolver operator scripts ──────────────────────────────────────────────────────────────────

    [Fact]
    public void ResolverBootstrapAndGrants_CarryTheSameColumnMatrix_ByteForByte()
    {
        var bootstrap = Matrix(File.ReadAllText(Operator("orqentra_resolve_bootstrap.sql")));
        var grants = Matrix(File.ReadAllText(Operator("orqentra_resolve_grants.sql")));
        bootstrap.Should().NotBeNull(); grants.Should().NotBeNull();
        grants.Should().Be(bootstrap, "the bootstrap's drift check and the grant script's matrix are one list");

        var rows = Regex.Matches(grants!, @"\('(\w+)', '(\w+)', '(SELECT|INSERT|UPDATE)'\)").Select(m => $"{m.Groups[1]}.{m.Groups[2]}:{m.Groups[3]}").ToList();
        rows.Should().HaveCount(53).And.OnlyHaveUniqueItems();
        rows.Where(r => r.EndsWith(":UPDATE", StringComparison.Ordinal)).Should().BeEquivalentTo(
            "entity_aliases.subject_evidence_digest:UPDATE",
            "entity_merge_proposals.status:UPDATE", "entity_merge_proposals.superseded_at:UPDATE", "entity_merge_proposals.superseded_reason:UPDATE");
        rows.Should().NotContain(r => r.Contains("reviewed_", StringComparison.Ordinal), "the resolver never touches review metadata");
        rows.Should().NotContain(r => r.Contains("founding_canonical_id:UPDATE", StringComparison.Ordinal));
        rows.Select(r => r.Split('.')[0]).Distinct().Should().BeEquivalentTo(
            "entity_canonical", "entity_aliases", "entity_merge_proposals", "organization_graph_routing");
        // S12-G3: the graph route is READ-ONLY for the resolver, and only the three columns it emits from.
        rows.Where(r => r.StartsWith("organization_graph_routing.", StringComparison.Ordinal)).Should().BeEquivalentTo(
            "organization_graph_routing.organization_id:SELECT", "organization_graph_routing.effective_engine:SELECT",
            "organization_graph_routing.routing_state:SELECT");
    }

    [Fact]
    public void ResolverGrants_AreColumnGrantsOnly_AndMatchTheMatrix()
    {
        var executable = StripCommentsAndLiterals(File.ReadAllText(Operator("orqentra_resolve_grants.sql")));

        var grants = Regex.Matches(executable, @"(?is)\bGRANT\b.*?;").Select(m => Normalize(m.Value)).ToList();
        grants.Should().HaveCount(10, "USAGE, eight entity column grants and the S12-G3 route read (CONNECT is granted "
            + "through EXECUTE format, a literal here)");
        foreach (var g in grants.Where(g => g.Contains(" ON TABLE ", StringComparison.Ordinal)))
            g.Should().MatchRegex(@"^GRANT ((SELECT|INSERT|UPDATE) \([a-z_, ]+\) ON TABLE public\.entity_(canonical|aliases|merge_proposals)|SELECT \(organization_id, effective_engine, routing_state\) ON TABLE public\.organization_graph_routing) TO orqentra_resolve;$",
                "every table grant is a column grant on an entity table, or the read-only graph route: {0}", g);

        var granted = grants.Where(g => g.Contains(" ON TABLE ", StringComparison.Ordinal))
            .SelectMany(g =>
            {
                var m = Regex.Match(g, @"^GRANT (\w+) \(([^)]*)\) ON TABLE public\.(\w+) ");
                return m.Groups[2].Value.Split(',').Select(c => $"{m.Groups[3].Value}.{c.Trim()}:{m.Groups[1].Value}");
            }).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var matrix = Regex.Matches(Matrix(File.ReadAllText(Operator("orqentra_resolve_grants.sql")))!, @"\('(\w+)', '(\w+)', '(\w+)'\)")
            .Select(m => $"{m.Groups[1]}.{m.Groups[2]}:{m.Groups[3]}").OrderBy(x => x, StringComparer.Ordinal).ToList();
        granted.Should().Equal(matrix, "the GRANT statements and the verification matrix are the same set");

        foreach (var forbidden in new[] { @"\bDELETE\b", @"\bTRUNCATE\b", @"\bREFERENCES\b", @"\bTRIGGER\s+ON\b", @"\bGRANT\s+ALL\b",
                                          @"\bSECURITY\s+DEFINER\b", @"\bCREATE\s+ROLE\b", @"\bALTER\s+ROLE\b", @"\bPASSWORD\b",
                                          @"(?<![A-Za-z_])BYPASSRLS(?![A-Za-z_])", @"\bCREATE\s+POLICY\b", @"\bOWNER\s+TO\b" })
            Regex.IsMatch(executable, "(?i)" + forbidden).Should().BeFalse("the resolver grant script must not contain /{0}/", forbidden);
    }

    [Fact]
    public void ResolverBootstrap_CreatesTheExactRole_WithNoPasswordGrantOrDefinerSurface()
    {
        var text = File.ReadAllText(Operator("orqentra_resolve_bootstrap.sql"));
        var executable = StripCommentsAndLiterals(text);
        Normalize(Regex.Match(executable, @"(?is)CREATE\s+ROLE\b.*?;").Value).Should().Be(
            "CREATE ROLE orqentra_resolve LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;");
        Regex.Matches(executable, @"(?i)\bCREATE\s+ROLE\b").Should().HaveCount(1);
        foreach (var forbidden in new[] { @"\bGRANT\b", @"\bREVOKE\b", @"\bPASSWORD\b", @"\bSECURITY\s+DEFINER\b", @"\bCREATE\s+(TABLE|FUNCTION|POLICY|TRIGGER)\b",
                                          @"\bOWNER\s+TO\b" })
            Regex.IsMatch(executable, "(?i)" + forbidden).Should().BeFalse("the bootstrap must not contain /{0}/", forbidden);
        Regex.Matches(executable, @"(?i)\bALTER\s+ROLE\b.*?;").Select(m => Normalize(m.Value)).Should().Equal(
            ["ALTER ROLE orqentra_resolve NOINHERIT;"], "the one normalized drift only removes privilege");
        text.Should().Contain("BEGIN;").And.Contain("COMMIT;");
    }

    // ── The API entity section ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ApiEntityAuthority_IsConditionalOnV044_ReadsNoDigest_AndNeverInsertsOrDeletes()
    {
        var text = File.ReadAllText(Operator("orqentra_api_grants.sql"));
        var executable = StripCommentsAndLiterals(text);
        var entityGrants = Regex.Matches(executable, @"(?is)\bGRANT\b[^;]*?ON\s+TABLE\s+public\.entity_\w+[^;]*;").Select(m => Normalize(m.Value)).ToList();
        entityGrants.Should().HaveCount(6);
        entityGrants.Should().Equal(
            "GRANT SELECT (id, organization_id, name, name_key, type, department, criticality, status, merged_into_id, merged_at, created_at, updated_at) ON TABLE public.entity_canonical TO orqentra_api;",
            "GRANT UPDATE (status, merged_into_id, merged_at) ON TABLE public.entity_canonical TO orqentra_api;",
            "GRANT SELECT (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system, source_model, source_id, confidence_score, link_method, created_at) ON TABLE public.entity_aliases TO orqentra_api;",
            "GRANT UPDATE (canonical_id) ON TABLE public.entity_aliases TO orqentra_api;",
            "GRANT SELECT (id, organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, status, proposed_by, reviewed_by, reviewed_at, created_at, evidence_type, origin, superseded_at, superseded_reason) ON TABLE public.entity_merge_proposals TO orqentra_api;",
            "GRANT UPDATE (status, reviewed_by, reviewed_at, superseded_at, superseded_reason) ON TABLE public.entity_merge_proposals TO orqentra_api;");
        string.Join(" ", entityGrants).Should().NotContain("subject_evidence_digest").And.NotContain("evidence_fingerprint")
            .And.NotContain("INSERT").And.NotContain("DELETE");
        Regex.IsMatch(executable, @"(?i)\bGRANT\b[^;]*\bentity_\w+\b[^;]*\bTO\s+orqentra_api\b").Should().BeTrue();
        Regex.IsMatch(executable, @"(?is)GRANT\s+(INSERT|DELETE|TRUNCATE|ALL)\b[^;]*entity_").Should().BeFalse();
        text.Should().Contain("attname = 'subject_alias_id'", "the entity section is conditional on V044");
        text.Should().Contain("RAISE NOTICE 'V044 is not applied: orqentra_api receives no entity registry privilege.';");
        Regex.IsMatch(executable, @"(?i)orqentra_resolve").Should().BeFalse("the API script never grants or names the resolver");
    }

    [Fact]
    public void NoOtherOperatorScript_GrantsEntityAuthority()
    {
        foreach (var file in Directory.EnumerateFiles(OperatorDir(), "*.sql"))
        {
            var name = Path.GetFileName(file);
            if (name is "orqentra_resolve_grants.sql" or "orqentra_api_grants.sql") continue;
            var executable = StripCommentsAndLiterals(File.ReadAllText(file));
            Regex.IsMatch(executable, @"(?is)\bGRANT\b[^;]*\bentity_(canonical|aliases|merge_proposals)\b").Should().BeFalse(
                "{0} must not grant entity registry authority", name);
        }
    }

    // ── Gated runtime use only (S13-4) ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NoRuntimeCode_UsesTheResolverIdentity_AndNoCredentialExists()
    {
        var resolve = Path.Combine(RepoRoot(), "services", "orqentra-resolve");
        // S13-4 MOUNTED the S13-3 core behind an explicit, checked-in-DISABLED activation gate (the resolver's
        // mount-boundary.spec.ts pins the gate path). Outside the core and tests, the resolver identity is named by
        // exactly one runtime file (the configuration that requires it) and the driver is loaded by exactly one (the
        // registry pool). The checked-in activation stays false and no database value or credential is tracked.
        var src = Path.Combine(resolve, "src") + Path.DirectorySeparatorChar;
        var core = Path.Combine(resolve, "src", "entity-registry") + Path.DirectorySeparatorChar;
        File.ReadAllText(Path.Combine(resolve, "package.json")).Should().MatchRegex("\"pg\"\\s*:",
            "S13-3 added the PostgreSQL driver for the registry core");
        Directory.Exists(core).Should().BeTrue("the S13-3 core lives in its own directory");
        var runtime = RepositoryFiles(Path.Combine(resolve, "src"))
            .Where(f => !f.StartsWith(core, StringComparison.Ordinal) && !f.EndsWith(".spec.ts", StringComparison.Ordinal))
            .ToList();
        runtime.Where(f => File.ReadAllText(f).Contains("'orqentra_resolve'"))
            .Select(f => f[src.Length..].Replace('\\', '/'))
            .Should().BeEquivalentTo(["config/resolve-env.ts"], "only the gated configuration names the resolver identity");
        runtime.Where(f => Regex.IsMatch(File.ReadAllText(f), @"import\s+\{[^}]*\}\s+from\s+'pg'|require\('pg'\)"))
            .Select(f => f[src.Length..].Replace('\\', '/'))
            .Should().BeEquivalentTo(["entity-mount/registry-database.ts"], "only the gated registry pool loads the driver");

        // The checked-in activation is the code default (absent = OFF); no tracked runtime configuration may switch it on
        // or carry the resolver identity (service .env.example files are untracked by repository convention).
        File.ReadAllText(Path.Combine(resolve, "src", "config", "resolve-env.ts"))
            .Should().Contain("const persistentRegistry = gate === 'true';",
                "absent (or false) means the persistent registry is disabled; since S12-G3 the database is still required, "
                + "for graph routing");
        File.ReadAllText(Path.Combine(RepoRoot(), "infra", "docker", ".env.example"))
            .Should().NotContain("ENTITY_REGISTRY_PERSISTENT_ENABLED").And.NotContain("orqentra_resolve");
        foreach (var file in RepositoryFiles(Path.Combine(RepoRoot(), "services", "orqentra-api", "src")))
            File.ReadAllText(file).Should().NotContain("orqentra_resolve", "{0}", file);

        // S13-5: the credential tool and the overlay exist, but stay separate from the S13-2 authority and from the base
        // configuration. The credential tool never creates a role or grants; the overlay is the ONLY place that enables
        // the persistent registry, names the literal role and interpolates (never stores) the target and the password.
        var credentialTool = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "resolve-db-credential.ps1"));
        Regex.IsMatch(credentialTool, @"CREATE\s+ROLE\s+\$|GRANT\s+(SELECT|INSERT|UPDATE)").Should().BeFalse("the S13-2 scripts own the role and its grants");
        credentialTool.Should().Contain("$Role        = 'orqentra_resolve'", "the resolver role is a literal, never a parameter");
        var overlay = File.ReadAllText(Path.Combine(RepoRoot(), "infra", "docker", "docker-compose.resolve-db.yml"));
        overlay.Should().Contain("POSTGRES_USER: orqentra_resolve").And.Contain("ENTITY_REGISTRY_PERSISTENT_ENABLED: \"true\"");
        Regex.IsMatch(overlay, @"(?m)^\s+POSTGRES_PASSWORD: \$\{ORQENTRA_PG_RESOLVE_PASSWORD:\?").Should().BeTrue("the password is interpolated, never stored");
        overlay.Should().NotContain("orqentra_dev");
        var compose = File.ReadAllText(Path.Combine(RepoRoot(), "infra", "docker", "docker-compose.yml"));
        compose.Should().NotContain("orqentra_resolve");
        compose.Should().NotContain("ENTITY_REGISTRY_PERSISTENT_ENABLED", "S13-5 / S13-9 own runtime activation");
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────

    private static string? Matrix(string text)
    {
        var start = text.IndexOf(MatrixBegin, StringComparison.Ordinal);
        var end = text.IndexOf(MatrixEnd, StringComparison.Ordinal);
        return start < 0 || end < start ? null : text[start..(end + MatrixEnd.Length)].Replace("\r\n", "\n");
    }

    private static IEnumerable<string> RepositoryFiles(string root)
    {
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(dir)) yield return file;
            foreach (var sub in Directory.EnumerateDirectories(dir))
                if (Path.GetFileName(sub) is not (".git" or "node_modules" or "bin" or "obj" or "dist" or ".vs" or "TestResults" or "coverage"))
                    pending.Push(sub);
        }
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
    private static string OperatorDir() => Path.Combine(RepoRoot(), "infra", "docker", "postgres", "operator");
    private static string Operator(string file) => Path.Combine(OperatorDir(), file);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
