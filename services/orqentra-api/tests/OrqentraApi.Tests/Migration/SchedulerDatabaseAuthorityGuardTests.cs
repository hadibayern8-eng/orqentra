using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// CONNECTOR SCHEDULER IDENTITY SI-1 — the scheduler database authority, pinned statically.
///
/// The behavioural proof is the disposable real-PostgreSQL harness <c>scripts/test-scheduler-authority-harness.ps1</c>
/// (role and policy refusals, the four-column read, every denial, the API's unchanged tenant view, and the policy /
/// grant / role mutation matrices). These guards pin what the harness cannot: that the committed files keep their exact
/// shape, that V043 is frozen, that its prerequisite contract is the bootstrap's byte-for-byte, that nothing in the
/// three files can grow BYPASSRLS, a SECURITY DEFINER function, a password or an extra grant — and that SI-1 did NOT
/// start SI-2 / SI-3 (no runtime enumeration, pool, connection string, credential tool, leader lock, D-SI-1 or Polling
/// change).
/// </summary>
public sealed class SchedulerDatabaseAuthorityGuardTests
{
    private const string V043File = "V043__scheduler_enumeration_policy.sql";
    /// <summary>The frozen bytes. V043 is never edited again: a correction is V044.</summary>
    private const string V043Sha256 = "bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d";
    private const string ContractBegin = "-- BEGIN SCHEDULER ROLE POSTURE CONTRACT";
    private const string ContractEnd = "-- END SCHEDULER ROLE POSTURE CONTRACT";

    // ── V043: frozen, the only new migration, exactly one policy ───────────────────────────────────────

    [Fact]
    public void V043_IsFrozen_AndIsTheHighestMigration()
    {
        Sha256(Migration(V043File)).Should().Be(V043Sha256, "V043 is frozen; any correction is V044 or later");
        Sha256(Migration("V042__event_type_fence_persistence.sql"))
            .Should().Be("5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225", "V042 stays frozen");
        Directory.EnumerateFiles(MigrationsDir(), "V043__*").Select(Path.GetFileName).Should().Equal([V043File]);
        Directory.EnumerateFiles(MigrationsDir(), "V*__*.sql").Select(Path.GetFileName)
            .Select(n => Regex.Match(n!, @"^V(\d+)__")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
            .Max().Should().Be(43, "nothing follows V043: no V044 exists");
    }

    [Fact]
    public void V043_CreatesExactlyTheRoleScopedSelectPolicy_AndNothingElse()
    {
        var executable = StripCommentsAndLiterals(File.ReadAllText(Migration(V043File)));

        Regex.Matches(executable, @"(?i)\bCREATE\s+POLICY\b").Should().HaveCount(1, "V043 creates exactly one policy");
        Normalize(Regex.Match(executable, @"(?is)CREATE\s+POLICY\b.*?;").Value).Should().Be(
            "CREATE POLICY orqentra_scheduler_fleet_select ON public.connectors AS PERMISSIVE FOR SELECT TO orqentra_scheduler USING (true);");

        foreach (var forbidden in new[]
                 {
                     @"\bCREATE\s+(OR\s+REPLACE\s+)?FUNCTION\b", @"\bSECURITY\s+DEFINER\b", @"\bCREATE\s+ROLE\b", @"\bALTER\s+ROLE\b",
                     @"\bDROP\b", @"\bGRANT\b", @"\bREVOKE\b", @"\bALTER\s+POLICY\b", @"\bALTER\s+TABLE\b", @"\bCREATE\s+TABLE\b",
                     @"\bCREATE\s+(UNIQUE\s+)?INDEX\b", @"\bCREATE\s+TRIGGER\b", @"\bINSERT\s+INTO\b", @"\bUPDATE\s+\w+\s+SET\b",
                     @"\bDELETE\s+FROM\b", @"\bTRUNCATE\b", @"\bDISABLE\s+ROW\s+LEVEL\s+SECURITY\b", @"\bNO\s+FORCE\b",
                     @"(?<![A-Za-z_])BYPASSRLS(?![A-Za-z_])", @"\bevent_type_fence", @"\bconnector_event_type_declaration_generations\b",
                 })
        {
            Regex.IsMatch(executable, "(?i)" + forbidden).Should().BeFalse("V043 must not contain /{0}/", forbidden);
        }
    }

    [Fact]
    public void V043_EmbedsTheBootstrapPostureContract_ByteForByte()
    {
        var bootstrap = Contract(File.ReadAllText(Operator("orqentra_scheduler_bootstrap.sql")));
        var migration = Contract(File.ReadAllText(Migration(V043File)));
        bootstrap.Should().NotBeNullOrEmpty("the bootstrap carries the delimited contract");
        migration.Should().Be(bootstrap, "V043 asserts exactly the posture the operator bootstrap establishes");

        // The contract refuses every attribute the design forbids, and requires LOGIN.
        foreach (var refused in new[] { "NOT r.rolcanlogin", "r.rolsuper", "r.rolbypassrls", "r.rolcreatedb", "r.rolcreaterole", "r.rolreplication", "r.rolinherit", "pg_auth_members", "relowner", "proowner" })
            bootstrap.Should().Contain(refused);
    }

    // ── The operator bootstrap ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Bootstrap_CreatesTheExactRole_WithNoPasswordGrantOrDefinerSurface()
    {
        var executable = StripCommentsAndLiterals(File.ReadAllText(Operator("orqentra_scheduler_bootstrap.sql")));

        Regex.Matches(executable, @"(?i)\bCREATE\s+ROLE\b").Should().HaveCount(1);
        Normalize(Regex.Match(executable, @"(?is)CREATE\s+ROLE\b.*?;").Value).Should().Be(
            "CREATE ROLE orqentra_scheduler LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;");
        Regex.Matches(executable, @"(?is)ALTER\s+ROLE\b.*?;").Select(m => Normalize(m.Value))
            .Should().Equal(["ALTER ROLE orqentra_scheduler NOINHERIT;"], "INHERIT is the one normalized drift");
        foreach (var forbidden in new[]
                 {
                     @"\bPASSWORD\b", @"\bGRANT\b", @"\bREVOKE\b", @"\bSECURITY\s+DEFINER\b", @"\bCREATE\s+(OR\s+REPLACE\s+)?FUNCTION\b",
                     @"\bCREATE\s+POLICY\b", @"\bCREATE\s+TABLE\b", @"\bOWNER\s+TO\b",
                 })
        {
            Regex.IsMatch(executable, "(?i)" + forbidden).Should().BeFalse("the bootstrap must not contain /{0}/", forbidden);
        }
        // BYPASSRLS appears only as the NOBYPASSRLS attribute and in the rolbypassrls refusal check.
        Regex.Matches(executable, @"(?i)(?<![A-Za-z_])BYPASSRLS(?![A-Za-z_])").Should().BeEmpty();
    }

    // ── The grant script ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Grants_GrantExactlyTheFourColumnSelect_AndNothingElse()
    {
        var executable = StripCommentsAndLiterals(File.ReadAllText(Operator("orqentra_scheduler_grants.sql")));

        Regex.Matches(executable, @"(?is)\bGRANT\b[^;]*;").Select(m => Normalize(m.Value)).Should().Equal(
            [
                "GRANT USAGE ON SCHEMA public TO orqentra_scheduler;",
                "GRANT SELECT (id, organization_id, source_system, enabled) ON TABLE public.connectors TO orqentra_scheduler;",
            ],
            "the only static grants are USAGE on public and the four-column SELECT (CONNECT is granted by format())");
        executable.Should().Contain("format(''");
        File.ReadAllText(Operator("orqentra_scheduler_grants.sql"))
            .Should().Contain("EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_scheduler', current_database());");
        foreach (var revoke in new[]
                 {
                     "REVOKE CREATE ON SCHEMA public FROM orqentra_scheduler;",
                     "REVOKE ALL PRIVILEGES ON ALL TABLES IN SCHEMA public FROM orqentra_scheduler;",
                     "REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM orqentra_scheduler;",
                     "REVOKE ALL PRIVILEGES ON ALL FUNCTIONS IN SCHEMA public FROM orqentra_scheduler;",
                 })
        {
            Regex.Matches(executable, @"(?is)\bREVOKE\b[^;]*;").Select(m => Normalize(m.Value)).Should().Contain(revoke);
        }
        foreach (var forbidden in new[]
                 {
                     @"\bSECURITY\s+DEFINER\b", @"\bCREATE\s+(OR\s+REPLACE\s+)?FUNCTION\b", @"\b(CREATE|ALTER|DROP)\s+ROLE\b",
                     @"\b(CREATE|ALTER|DROP)\s+POLICY\b", @"\bALTER\s+TABLE\b", @"\bPASSWORD\b", @"\bGRANT\s+orqentra_",
                     @"(?<![A-Za-z_])BYPASSRLS(?![A-Za-z_])",
                     @"\b(configuration|credential_ref|event_type_definitions|event_type_fence_generation)\b",
                 })
        {
            Regex.IsMatch(executable, "(?i)" + forbidden).Should().BeFalse("the grant script must not contain /{0}/", forbidden);
        }
        // It verifies the V043 policy and the tenant policy before granting anything (the names live in literals).
        File.ReadAllText(Operator("orqentra_scheduler_grants.sql"))
            .Should().Contain("p.polname = 'orqentra_scheduler_fleet_select'").And.Contain("p.polname = 'tenant_isolation'");
        executable.Should().Contain("relforcerowsecurity");
    }

    [Fact]
    public void NoOtherOperatorScriptOrRuntimeRoleIsGrantedSchedulerAuthority()
    {
        foreach (var file in Directory.EnumerateFiles(OperatorDir(), "*.sql"))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("orqentra_scheduler_", StringComparison.Ordinal)) continue;
            File.ReadAllText(file).Should().NotContain("orqentra_scheduler",
                "{0} must not name the scheduler role (no membership, policy or grant flows to or from it)", name);
        }
    }

    // ── SI-1 scope: nothing of SI-2 / SI-3 exists yet ───────────────────────────────────────────────────

    [Fact]
    public void TheCrossTenantEnumerationFence_IsStillAnUnconditionalThrow()
    {
        var repository = File.ReadAllText(Path.Combine(ApiSource(), "Connectors", "PostgresConnectorRepository.cs"));
        Regex.IsMatch(repository,
                @"(?s)public Task<IReadOnlyList<ConnectorRecord>> ListAllEnabledBySourceSystemAsync\(\s*string sourceSystem, CancellationToken ct = default\)\s*=> throw new NotSupportedException\(")
            .Should().BeTrue("SI-1 does not open the enumeration fence");
        Sha256(Path.Combine(ApiSource(), "Connectors", "Odoo", "OdooSchedulerService.cs"))
            .Should().Be("5161188b1baee83774decccbc994a5b7f8da3905b87d1f60b465b46b3142997f", "SI-1 changes no scheduler runtime");
    }

    [Fact]
    public void NoRuntimeCode_NamesTheSchedulerIdentity_OrHoldsALeaderLock()
    {
        var runtime = Directory.EnumerateFiles(ApiSource(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();
        runtime.Should().NotBeEmpty("anti-vacuity: the scan must see the API sources");
        foreach (var token in new[] { "orqentra_scheduler", "pg_try_advisory_lock", "pg_advisory_lock", "ConnectionStrings:Scheduler", "GetConnectionString(\"Scheduler\")" })
        {
            runtime.Where(f => File.ReadAllText(f).Contains(token, StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(RepoRoot(), f))
                .Should().BeEmpty("SI-1 adds no scheduler runtime: '{0}' belongs to SI-2 / SI-3", token);
        }
    }

    [Fact]
    public void NoSchedulerConnectionString_CredentialTool_OrPollingChange()
    {
        foreach (var settings in Directory.EnumerateFiles(ApiSource(), "appsettings*.json"))
        {
            var text = File.ReadAllText(settings);
            text.Should().NotContain("\"Scheduler\"", "{0} gains no scheduler connection string in SI-1", Path.GetFileName(settings));
            Regex.IsMatch(text, @"""PollingEnabled""\s*:\s*false").Should().BeTrue("{0} keeps Odoo polling disabled", Path.GetFileName(settings));
        }
        new OdooPollingOptions().PollingEnabled.Should().BeFalse("the scheduler stays disabled by default");

        var launcher = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "run-api-local.ps1"));
        launcher.Should().Contain("$env:Odoo__PollingEnabled    = 'false'");
        launcher.Should().NotContain("Scheduler", "the launcher wiring is SI-2");

        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "scripts"), "*.ps1").Select(Path.GetFileName)
            .Where(n => n!.Contains("scheduler", StringComparison.OrdinalIgnoreCase))
            .Should().Equal(["test-scheduler-authority-harness.ps1"], "the only scheduler script in SI-1 is its disposable harness");

        foreach (var compose in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "infra", "docker"), "docker-compose*.yml"))
            File.ReadAllText(compose).Should().NotContain("orqentra_scheduler", "{0} gains no scheduler identity", Path.GetFileName(compose));
    }

    [Fact]
    public void PollingCapabilityAndDSI1_AreUnchanged()
    {
        var odoo = File.ReadAllText(Path.Combine(ApiSource(), "Connectors", "Odoo", "OdooConnectorAdapter.cs"));
        odoo.Should().Contain("| ConnectorCapabilities.Polling,",
            "Odoo's descriptor is unchanged in SI-1 (making Polling truthful is SI-3, pinned by ProductionCompositionTests)");
        var bc = File.ReadAllText(Path.Combine(ApiSource(), "Connectors", "Dynamics365BusinessCentral", "BusinessCentralConnectorAdapter.cs"));
        bc.Should().NotContain("ConnectorCapabilities.Polling", "Business Central stays without Polling");

        // D-SI-1 is OPEN: the gate's ONE ownership read still does not select `enabled`.
        var repository = File.ReadAllText(Path.Combine(ApiSource(), "Connectors", "PostgresConnectorRepository.cs"));
        var ownership = Regex.Match(repository, @"(?s)SELECT c\.source_system,\s*c\.credential_ref,.*?FROM connectors c").Value;
        ownership.Should().NotBeEmpty("anti-vacuity: the ownership statement must be found");
        ownership.Should().NotContain("enabled", "D-SI-1 (refusing disabled connectors at the gate) is not implemented in SI-1");
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────

    private static string? Contract(string text)
    {
        var start = text.IndexOf(ContractBegin, StringComparison.Ordinal);
        var end = text.IndexOf(ContractEnd, StringComparison.Ordinal);
        return start < 0 || end < start ? null : text[start..(end + ContractEnd.Length)].Replace("\r\n", "\n");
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
    private static string ApiSource() => Path.Combine(RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
