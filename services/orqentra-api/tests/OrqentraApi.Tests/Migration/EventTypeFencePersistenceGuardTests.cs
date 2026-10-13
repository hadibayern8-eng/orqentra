using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Npgsql;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Tests.Tenancy;
using OrqentraTools.EventTypeDeclarationRepair;

namespace OrqentraApi.Tests.Migration;

/// <summary>
/// RUNTIME EVENT-TYPE H1c-F2 — V042, the event-type fence persistence, pinned statically.
///
/// <para>
/// The behaviour (refusals, ownership transfer, classification, triggers, immutability, RLS, adversarial security) is
/// proved on a real disposable PostgreSQL cluster by <c>scripts/test-event-type-fence-persistence-harness.ps1</c>.
/// These guards pin what must stay true of the frozen file: its bytes, the embedded F2a posture contract, the order
/// "assert → create → harden → hand to the owner → only then triggers", the exact grants, the classifier's semantics,
/// and parser parity with H1a / validate over the shared vector table.
/// </para>
/// </summary>
public sealed class EventTypeFencePersistenceGuardTests
{
    private const string FileName = "V042__event_type_fence_persistence.sql";
    private const string Role = "orqentra_event_type_fence";
    private const string History = "connector_event_type_declaration_generations";

    /// <summary>The frozen bytes. V042 is never edited again: a correction is V043.</summary>
    private const string PinnedSha256 = "5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225";

    private static readonly string[] Functions =
    [
        "event_type_fence_declared_set(JSONB)",
        "event_type_fence_declaration_sha256(JSONB)",
        "event_type_fence_classify_connector_write()",
        "event_type_fence_record_connector_write()",
        "event_type_fence_guard_history_write()",
    ];

    // ── File level ─────────────────────────────────────────────────────────────────

    [Fact]
    public void V042_IsPinnedAtItsFrozenHash()
        => HashOf(FileName).Should().Be(PinnedSha256, "V042 is frozen; any schema correction is V043");

    [Fact]
    public void V040_AndV041_RemainFrozen_AndOnlyV043V044AndV045FollowV042()
    {
        HashOf("V040__odoo_rls_policy_normalisation.sql").Should().Be("b216879aabee92c21d07ed6fb1b8bc6530399374a8892725835151229951c440");
        HashOf("V041__event_type_declaration_seed_repair.sql").Should().Be("b28eac281beea31689aa7a8caa21b36f68e50d643cbf1296398ab91608883f38");
        // Connector Scheduler Identity SI-1 added V043 (pinned by SchedulerDatabaseAuthorityGuardTests) and Step 13 S13-2
        // added V044 (pinned by EntityRegistryDatabaseAuthorityGuardTests) and Step 12 S12-G3 added V045 (pinned by
        // GraphRoutingAuthorityGuardTests); none names a fence object, and nothing else follows V042.
        Directory.EnumerateFiles(Path.Combine(RepoRoot(), "migrations", "postgresql"), "V*__*.sql")
            .Select(Path.GetFileName).Order(StringComparer.Ordinal).TakeLast(4)
            .Should().Equal([FileName, "V043__scheduler_enumeration_policy.sql", "V044__entity_registry_authority.sql",
                             "V045__organization_graph_routing_authority.sql"]);
    }

    [Fact]
    public void ThePostureContract_IsEmbeddedByteForByte_BeforeAnyObjectIsCreated()
    {
        var pattern = @"(?s)-- BEGIN EVENT-TYPE FENCE ROLE POSTURE CONTRACT\n.*?-- END EVENT-TYPE FENCE ROLE POSTURE CONTRACT";
        var bootstrap = Regex.Match(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "docker", "postgres", "operator", $"{Role}_grants.sql")), pattern);
        var embedded = Regex.Match(Raw(), pattern);
        bootstrap.Success.Should().BeTrue();
        embedded.Success.Should().BeTrue("V042 must embed the F2a posture contract");
        embedded.Value.Should().Be(bootstrap.Value, "the contract is embedded byte-for-byte, never weakened or re-typed");

        Regex.Matches(Raw(), "-- BEGIN EVENT-TYPE FENCE ROLE POSTURE CONTRACT").Count.Should().Be(1);

        var firstObject = Regex.Match(Executable(), @"\b(ALTER\s+TABLE|CREATE\s+(TABLE|FUNCTION|TRIGGER|POLICY|UNIQUE\s+INDEX)|GRANT|REVOKE)\b").Index;
        Executable().IndexOf("Prerequisite role orqentra_event_type_fence does not exist", StringComparison.Ordinal)
            .Should().BeInRange(0, firstObject, "the prerequisite is asserted before any fence object exists");
    }

    [Fact]
    public void TheMigrationAuthority_IsCheckedBeforeAnyObject_AndNoTemporaryPrivilegeIsGranted()
    {
        var raw = Raw();
        raw.IndexOf("r.rolsuper FROM pg_catalog.pg_roles r WHERE r.rolname = current_user", StringComparison.Ordinal)
            .Should().BeInRange(0, raw.IndexOf("ALTER TABLE public.connectors", StringComparison.Ordinal),
                "only a superuser can transfer ownership without a membership the contract forbids; refuse first");
        Regex.IsMatch(Executable(), @"\bGRANT\s+CREATE\b|\bGRANT\s+ALL\b", RegexOptions.IgnoreCase).Should().BeFalse(
            "no temporary schema CREATE is needed under the superuser authority, so none is ever granted");
        Regex.IsMatch(Executable(), @"\bSET\s+ROLE\b|\bCREATE\s+ROLE\b|\bALTER\s+ROLE\b|\bGRANT\s+\w+\s+TO\s+\w+\s*;", RegexOptions.IgnoreCase)
            .Should().BeFalse("V042 never creates, alters, assumes or grants membership in a role");
    }

    [Fact]
    public void EveryFenceFunction_IsHardened_AndHandedToTheOwner_BeforeAnyTriggerExists()
    {
        var code = Executable();
        var firstTrigger = code.IndexOf("CREATE TRIGGER", StringComparison.Ordinal);
        firstTrigger.Should().BeGreaterThan(0);

        foreach (var fn in Functions)
        {
            var name = fn[..fn.IndexOf('(')];
            var definition = FunctionDefinition(name);
            definition.Should().Contain("SET search_path = pg_catalog", "{0} must not resolve anything through the caller's search_path", name);

            var secdef = definition.Contains("SECURITY DEFINER", StringComparison.Ordinal);
            secdef.Should().Be(name is "event_type_fence_classify_connector_write" or "event_type_fence_record_connector_write",
                "SECURITY DEFINER is exactly on the two connector trigger functions ({0})", name);

            var revoke = code.IndexOf($"REVOKE ALL ON FUNCTION public.{fn}", StringComparison.Ordinal);
            var owner = code.IndexOf($"ALTER FUNCTION public.{fn}", StringComparison.Ordinal);
            revoke.Should().BeGreaterThan(0, "PUBLIC EXECUTE is revoked from {0}", name);
            owner.Should().BeGreaterThan(0, "{0} is handed to the fence owner", name);
            Regex.IsMatch(code[owner..], $@"^ALTER FUNCTION public\.{Regex.Escape(fn)}\s+OWNER TO {Role};").Should().BeTrue();
            revoke.Should().BeLessThan(firstTrigger, "{0} is closed to PUBLIC before any trigger can fire it", name);
            owner.Should().BeLessThan(firstTrigger, "{0} never runs as the migration identity: ownership moves before any trigger exists", name);
        }

        Regex.Matches(code, @"CREATE FUNCTION").Count.Should().Be(Functions.Length, "no other function is created");
        code.LastIndexOf("INSERT INTO public." + History, StringComparison.Ordinal)
            .Should().BeGreaterThan(code.LastIndexOf("ALTER FUNCTION", StringComparison.Ordinal),
                "the backfill uses the hash helper only after it belongs to the fence owner");
        Regex.IsMatch(code, @"\bEXECUTE\s+(format|'|\$)", RegexOptions.IgnoreCase).Should().BeFalse("no dynamic SQL anywhere");
    }

    [Fact]
    public void TheOnlyGrants_AreTheFenceOwnersExactSurface()
    {
        var grants = Regex.Matches(Executable(), @"\bGRANT\b[^;]*;").Select(m => Regex.Replace(m.Value, @"\s+", " ")).ToList();
        grants.Should().Equal(
            $"GRANT USAGE ON SCHEMA public TO {Role};",
            $"GRANT SELECT, INSERT, UPDATE ON public.{History} TO {Role};");
        Regex.IsMatch(Executable(), @"\b(orqentra_api|orqentra_ingest|orqentra_validate|orqentra_iam)\b").Should().BeFalse(
            "F2 grants nothing to any runtime role; F4/F5 change their authority later");
    }

    [Fact]
    public void TheSchema_IsTheApprovedShape()
    {
        var code = Normalize(Executable());
        code.Should().Contain("ADD COLUMN event_type_fence_generation BIGINT NOT NULL DEFAULT 1");
        code.Should().Contain("CHECK (event_type_fence_generation >= 1)");
        code.Should().Contain("PRIMARY KEY (organization_id, connector_id, fence_generation)");
        code.Should().Contain("FOREIGN KEY (organization_id, connector_id) REFERENCES public.connectors (organization_id, id) ON DELETE NO ACTION ON UPDATE NO ACTION");
        code.Should().Contain($"CREATE UNIQUE INDEX {History}_current_key ON public.{History} (organization_id, connector_id) WHERE superseded_at IS NULL;");
        code.Should().Contain($"ALTER TABLE public.{History} ENABLE ROW LEVEL SECURITY;");
        code.Should().Contain($"ALTER TABLE public.{History} FORCE ROW LEVEL SECURITY;");
        code.Should().Contain($"CREATE POLICY tenant_isolation ON public.{History} AS PERMISSIVE FOR ALL " +
                              "USING (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID) " +
                              "WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);",
            "the established V038 tenant_isolation shape, fail-closed with no context");
        foreach (var column in new[] { "organization_id UUID NOT NULL", "connector_id UUID NOT NULL", "fence_generation BIGINT NOT NULL",
                                       "event_type_definitions JSONB NOT NULL", "declaration_sha256 TEXT NOT NULL",
                                       "opened_at TIMESTAMPTZ NOT NULL", "superseded_at TIMESTAMPTZ NULL" })
            code.Should().Contain(column);
        // (PL/pgSQL's "IF EXISTS (SELECT ...)" conditionals are not the DDL replay idiom.)
        Regex.IsMatch(StripLiterals(Executable()), @"\b(TABLE|INDEX|FUNCTION|TRIGGER|POLICY|COLUMN|CONSTRAINT|SCHEMA|ROLE)\s+IF\s+(NOT\s+)?EXISTS\b|\bDROP\b|\bTRUNCATE\b|\bDELETE\s+FROM\b|^\s*(BEGIN|COMMIT)\s*;", RegexOptions.Multiline)
            .Should().BeFalse("a versioned, additive migration in Flyway's transaction: no replay idioms, no drops, no deletes");
    }

    [Fact]
    public void TheTriggers_CoverEveryWriter_AndTheBackfillPrecedesThem()
    {
        var code = Normalize(Executable());
        code.Should().Contain($"CREATE TRIGGER event_type_fence_guard BEFORE INSERT OR UPDATE ON public.{History} FOR EACH ROW EXECUTE FUNCTION public.event_type_fence_guard_history_write();");
        code.Should().Contain("CREATE TRIGGER event_type_fence_classify BEFORE INSERT OR UPDATE ON public.connectors FOR EACH ROW EXECUTE FUNCTION public.event_type_fence_classify_connector_write();");
        code.Should().Contain("CREATE TRIGGER event_type_fence_record AFTER INSERT OR UPDATE ON public.connectors FOR EACH ROW EXECUTE FUNCTION public.event_type_fence_record_connector_write();");
        Regex.IsMatch(code, @"UPDATE OF\b").Should().BeFalse("a column list would let a writer bypass the fence by touching other columns");

        code.IndexOf($"INSERT INTO public.{History}", StringComparison.Ordinal)
            .Should().BeLessThan(code.IndexOf("CREATE TRIGGER event_type_fence_classify", StringComparison.Ordinal));
        code.Should().Contain("SELECT c.organization_id, c.id, 1, c.event_type_definitions, public.event_type_fence_declaration_sha256(c.event_type_definitions), pg_catalog.now(), NULL FROM public.connectors c;",
            "the backfill copies every connector's declaration exactly into generation 1, with no inferred history");
    }

    [Fact]
    public void TheClassifier_AdvancesOnEveryNonWidening_AndNeverTreatsMalformedAsSafe()
    {
        var classify = Normalize(FunctionDefinition("event_type_fence_classify_connector_write"));
        classify.Should().Contain("IF (NEW.event_type_definitions::TEXT COLLATE \"C\") = (OLD.event_type_definitions::TEXT COLLATE \"C\") THEN RETURN NEW;",
            "a literally unchanged declaration never advances, even if it is malformed");
        classify.Should().Contain("IF old_set IS NOT NULL AND new_set IS NOT NULL AND new_set @> old_set THEN RETURN NEW;",
            "only a USABLE superset of a USABLE declaration keeps the generation");
        classify.Should().Contain("NEW.event_type_fence_generation := OLD.event_type_fence_generation + 1;");
        classify.Should().Contain("IF OLD.event_type_fence_generation >= 9223372036854775807 THEN");
        classify.Should().Contain("IF NEW.event_type_fence_generation IS DISTINCT FROM OLD.event_type_fence_generation THEN RAISE",
            "no writer may set the generation");
        classify.Should().Contain("IF NEW.event_type_fence_generation IS DISTINCT FROM 1 THEN RAISE",
            "a new connector always starts at generation 1");

        var guard = Normalize(FunctionDefinition("event_type_fence_guard_history_write"));
        guard.Should().Contain("IF OLD.superseded_at IS NOT NULL THEN RAISE", "a superseded generation is immutable");
        guard.Should().Contain("IF old_set IS NULL OR new_set IS NULL OR NOT (new_set @> old_set) THEN RAISE",
            "a current generation may only be widened in place");

        var record = Normalize(FunctionDefinition("event_type_fence_record_connector_write"));
        record.Should().Contain("ELSIF prior_context::UUID IS DISTINCT FROM NEW.organization_id THEN RAISE",
            "an existing tenant context is inherited and must match; it is never overridden");
        record.Should().Contain("PERFORM pg_catalog.set_config('app.current_organization_id', COALESCE(prior_context, ''), TRUE);",
            "a context the trigger had to set is restored before it returns");
    }

    [Fact]
    public void TheBlankRule_IsValidatesCharacterClass_Exactly()
    {
        var ts = File.ReadAllText(Path.Combine(RepoRoot(), "services", "orqentra-validate", "src", "contract", "connector-event-contract.ts"));
        var validateClass = Regex.Match(ts, @"const BLANK = /\^\[(.*?)\]\*\$/;").Groups[1].Value;
        var sqlClass = Regex.Match(Raw(), @"~ '\^\[(.*?)\]\*\$'").Groups[1].Value;
        validateClass.Should().NotBeEmpty();
        sqlClass.Should().Be(validateClass, "SQL and validate must agree on what a blank identifier is (.NET IsNullOrWhiteSpace)");
    }

    [Fact]
    public void TheHash_IsTheRepairToolsAlgorithm_WithNoExtension()
    {
        Normalize(FunctionDefinition("event_type_fence_declaration_sha256"))
            .Should().Contain("SELECT pg_catalog.encode(pg_catalog.sha256(pg_catalog.convert_to(declaration::TEXT, 'UTF8')), 'hex')");
        Regex.IsMatch(Executable(), @"\b(digest|md5|CREATE\s+EXTENSION)\b", RegexOptions.IgnoreCase).Should().BeFalse();
    }

    // ── Parser parity: the shared vector table through the H1a strict parser ────────

    public static IEnumerable<object[]> ParityVectors()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "services", "orqentra-api", "tests",
            "OrqentraApi.Tests", "Migration", "EventTypeFenceParityVectors.json")));
        foreach (var v in doc.RootElement.GetProperty("vectors").EnumerateArray())
        {
            var set = v.TryGetProperty("set", out var s) ? s.EnumerateArray().Select(e => e.GetString()!).ToArray() : [];
            yield return [v.GetProperty("name").GetString()!, v.GetProperty("declaration").GetString()!, v.GetProperty("usable").GetBoolean(), set];
        }
    }

    [Theory]
    [MemberData(nameof(ParityVectors))]
    public void TheSharedVector_MeansTheSameToH1a(string name, string declaration, bool usable, string[] set)
    {
        var parsed = StrictEventTypeDeclaration.Parse(declaration);
        parsed.IsUsable.Should().Be(usable, name);
        if (usable)
            parsed.DeclaredEventTypes!.Order(StringComparer.Ordinal).Should().Equal(set.Order(StringComparer.Ordinal), name);
    }

    [Fact]
    public void TheVectorTable_CoversEveryRequiredCase()
    {
        var names = ParityVectors().Select(v => (string)v[0]).ToList();
        foreach (var needle in new[] { "not an array", "empty array", "entry not an object", "event_type missing", "event_type is a number",
                                       "blank", "duplicates", "case variants", "whitespace variants", "Unicode" })
            names.Should().Contain(n => n.Contains(needle, StringComparison.Ordinal), "the vector table must pin '{0}'", needle);
    }

    // ── Real PostgreSQL (a disposable V042 database): hash parity with the repair tool itself ─────

    [RequiresRlsAdminConnectionFact]
    public async Task EveryHistoryHash_EqualsTheRepairToolsHash_OfTheStoredText()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($@"
            SELECT event_type_definitions::text, declaration_sha256 FROM {History}
            UNION ALL
            SELECT d::text, public.event_type_fence_declaration_sha256(d)
              FROM (VALUES (pg_catalog.jsonb_build_array(pg_catalog.jsonb_build_object('event_type', 'caf' || chr(233)),
                                                         pg_catalog.jsonb_build_object('event_type', chr(21463) || chr(27880)),
                                                         pg_catalog.jsonb_build_object('event_type', chr(128640))))) v(d)", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = 0;
        while (await reader.ReadAsync())
        {
            RepairPlanner.Sha256Of(reader.GetString(0)).Should().Be(reader.GetString(1), "the fence hash is the repair tool's hash, byte for byte");
            rows++;
        }
        rows.Should().BeGreaterThan(1, "anti-vacuity: at least the seed connector and the non-ASCII probe");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string FunctionDefinition(string name)
    {
        var m = Regex.Match(Raw(), $@"(?s)CREATE FUNCTION public\.{name}\(.*?\n\$fn\$;");
        m.Success.Should().BeTrue("{0} must be defined in V042", name);
        return m.Value;
    }

    private static string Raw() => File.ReadAllText(Path.Combine(RepoRoot(), "migrations", "postgresql", FileName)).Replace("\r\n", "\n");

    private static string Executable() => Regex.Replace(Raw(), @"--[^\n]*", " ");

    private static string Normalize(string sql) => Regex.Replace(Regex.Replace(sql, @"--[^\n]*", " "), @"\s+", " ");

    private static string StripLiterals(string sql) => Regex.Replace(sql, @"'(?:[^']|'')*'", "''");

    private static string HashOf(string fileName)
        => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(RepoRoot(), "migrations", "postgresql", fileName)))).ToLowerInvariant();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the repository root must be locatable from the test output");
        return dir!.FullName;
    }
}
