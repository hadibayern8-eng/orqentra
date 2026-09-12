using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Models;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// STRUCTURAL GUARANTEES FOR CONNECTOR HEALTH PERSISTENCE.
///
/// The behavioural suites prove the health RULES. These prove the properties a rule cannot: that no
/// production execution path can reach the mechanism the rules used to be written with, and that the
/// narrow port cannot widen back into one.
///
/// THE DEFECT THESE EXIST TO MAKE UNREPEATABLE. Health used to be persisted by mutating an in-memory
/// <see cref="ConnectorRecord"/> and calling <c>IConnectorRepository.UpdateAsync</c>, whose statement
/// names twenty-two columns. Every health observation therefore rewrote <c>ues_mapping</c>,
/// <c>credential_ref</c>, <c>enabled</c>, <c>retry_policy</c> and the rest from a record read at some
/// earlier moment — silently reverting anything that changed in between. It erased runtime hints
/// written a few lines earlier in the same operation, and it reverted concurrent Manage edits.
///
/// Neither was a bug in the health rules, so no amount of care at the call sites would have fixed it.
/// "Remember not to use UpdateAsync for health" is a convention, and a convention cannot be enforced
/// by a compiler. These tests are the enforcement.
/// </summary>
public sealed class ConnectorHealthStructureTests
{
    /// <summary>
    /// Every column the whole-row update names that a health statement must NEVER write. Configuration
    /// state, credential routing, lifecycle, transport, policy — and the vestigial counter.
    /// </summary>
    private static readonly string[] ForbiddenColumns =
    [
        "ues_mapping",
        "configuration",                        // also covers configuration_schema_version/_revision
        "verified_configuration_revision",
        "pending_secret_mutation_id",
        "pending_secret_mutation_started_at",
        "credential_ref",
        "enabled",
        "polling_interval_sec",
        "retry_policy",
        "rate_limit_policy",
        "event_type_definitions",
        "connector_type",
        "source_system",
        "auth_method",
        "transport_mode",
        "backfill_supported",
        "incremental_sync_supported",
        "data_retention_policy",
        "sync_log_retention_days",
        "events_ingested_today",
    ];

    /// <summary>The five columns a health statement may write, and no others.</summary>
    private static readonly string[] AllowedColumns =
    [
        "health_status",
        "last_error",
        "last_error_occurred_at",
        "consecutive_failures",
        "last_successful_sync_at",
    ];

    // ── The contract ──────────────────────────────────────────────────────────

    /// <summary>
    /// NO <c>ConnectorRecord</c> CROSSES THE PORT, IN EITHER DIRECTION.
    ///
    /// A record PARAMETER would reintroduce the read-modify-write shape that caused the defect: the
    /// caller would have to load a row, and whatever it loaded would be stale by the time it was
    /// written. A record RETURN would make a health write a source of configuration facts, and some
    /// later caller would read one from it.
    ///
    /// The tenant and connector arrive as the two identifiers the tenant-safe predicate needs, both
    /// from an already-trusted execution context — never as an object that also carries a
    /// configuration document, a revision or a pending marker.
    /// </summary>
    [Fact]
    public void TheHealthWriter_NeverExposesAConnectorRecord()
    {
        var methods = typeof(IConnectorHealthWriter).GetMethods();
        methods.Should().NotBeEmpty("an empty contract would make this vacuous");

        foreach (var method in methods)
        {
            foreach (var parameter in method.GetParameters())
            {
                parameter.ParameterType.Should().NotBe(typeof(ConnectorRecord),
                    "{0} takes identifiers, not a record: a record parameter is the read-modify-write " +
                    "shape that erased runtime hints", method.Name);
                parameter.ParameterType.Should().NotBe(typeof(ConnectorHealth),
                    "{0} must not take a health object either — the caller would be computing the " +
                    "next counter value in C#, which cannot be atomic", method.Name);
            }

            // Task<bool>: applied or not applied. Never a record, and never a row-bearing outcome.
            method.ReturnType.Should().Be(typeof(Task<bool>),
                "{0} reports only whether the observation was applied", method.Name);
        }
    }

    /// <summary>
    /// THE FOUR FACTS STAY FOUR FACTS. A MarkHealthy/MarkFailed pair would push the decision of which
    /// columns a failure touches back onto every caller, and that decision is precisely what belongs
    /// behind this port: a source refusal feeds the reachability streak, a missing credential does not,
    /// and a completed cycle is neither.
    /// </summary>
    /// <summary>
    /// HEALTH IS NEVER AN ADMISSION OR VERIFICATION INPUT — asserted over the four files that decide
    /// both. The rule was stated in prose and enforced for the health WRITER's own columns, but nothing
    /// prevented an admission file from learning the vocabulary; a probe that added
    /// "consecutive_failures" to the eligibility service passed every test. This closes that.
    /// </summary>
    [Theory]
    [InlineData("Framework/Execution/ConnectorExecutionEligibilityService.cs")]
    [InlineData("Framework/Execution/ConnectorVerificationCandidate.cs")]
    [InlineData("Framework/Execution/ConnectorTestConnectionOrchestrator.cs")]
    [InlineData("Framework/Execution/ApprovedExecutionFacts.cs")]
    public void NoAdmissionOrVerificationFile_ReadsHealth(string relativePath)
    {
        var file = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors", relativePath);
        File.Exists(file).Should().BeTrue("{0} must exist to be inspected", relativePath);

        // CODE only: these files explain in prose WHY health is not an input, and saying so is not doing so.
        var code = StripComments(File.ReadAllText(file));

        foreach (var forbidden in new[]
                 {
                     "health_status", "consecutive_failures", "last_error",
                     "IConnectorHealthWriter", "HealthStatus", "ConsecutiveFailures",
                 })
        {
            code.Should().NotContain(forbidden,
                "{0} decides admission or verification and must not read health: coupling them would " +
                "let a transient network blip make a correct configuration ineligible, and would let " +
                "an operator 'fix' eligibility by pressing Test until a counter reset", relativePath);
        }
    }

    [Fact]
    public void TheHealthWriter_KeepsTheFourDistinctObservations()
    {
        typeof(IConnectorHealthWriter).GetMethods().Select(m => m.Name).Should().BeEquivalentTo(
            new[]
            {
                nameof(IConnectorHealthWriter.RecordSourceReachableAsync),
                nameof(IConnectorHealthWriter.RecordSourceUnreachableAsync),
                nameof(IConnectorHealthWriter.RecordConfigurationFaultAsync),
                nameof(IConnectorHealthWriter.RecordSuccessfulSyncAsync),
            },
            "collapsing these into a vague pair would lose the distinction the whole correction rests on");
    }

    /// <summary>
    /// It lives at the source-neutral persistence boundary beside the other two connector repository
    /// contracts, NOT under Odoo. Health is a platform capability; a second connector must inherit it
    /// rather than write its own.
    /// </summary>
    [Fact]
    public void TheHealthWriter_IsSourceNeutralAndNotUnderOdoo()
    {
        typeof(IConnectorHealthWriter).Namespace.Should().Be("OrqentraApi.Connectors",
            "it sits beside IConnectorRepository and IConnectorConfigurationRepository");

        var file = Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/IConnectorHealthWriter.cs");
        File.Exists(file).Should().BeTrue("the contract must live at the connector root");

        var odooDir = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors/Odoo");
        Directory.EnumerateFiles(odooDir, "*.cs")
            .Where(f => StripComments(File.ReadAllText(f))
                .Contains("interface IConnectorHealthWriter", StringComparison.Ordinal))
            .Should().BeEmpty("no source-specific directory may declare the health contract");
    }

    // ── The implementation's column scope ─────────────────────────────────────

    /// <summary>
    /// THE WRITER'S SQL TOUCHES ONLY HEALTH COLUMNS. This is the mechanical property that makes the
    /// runtime hint and the concurrent Manage edit survive: a statement that cannot NAME
    /// <c>ues_mapping</c> or <c>polling_interval_sec</c> cannot revert them, whatever order the calls
    /// happen in and whatever a caller forgot.
    ///
    /// Read from the real source file rather than asserted about behaviour, because the guarantee is
    /// about what the statements CAN do, not about what today's four call sites happen to do.
    /// </summary>
    [Fact]
    public void TheHealthRegion_NamesOnlyHealthColumns()
    {
        var region = HealthRegion();

        foreach (var column in ForbiddenColumns)
        {
            region.Should().NotContain(column,
                "a health statement that can name {0} can revert it. That is exactly how the " +
                "whole-row update erased runtime hints and reverted Manage edits", column);
        }

        // Non-vacuity: the region really is the health SQL, not an empty string.
        region.Should().Contain("UPDATE connectors");
        foreach (var column in AllowedColumns)
            region.Should().Contain(column, "the region must actually write {0}", column);
    }

    /// <summary>
    /// THE PREDICATE IS TENANT-SAFE, AND IT IS NOT A VERIFICATION PREDICATE.
    ///
    /// Every health statement filters on (id, organization_id) TOGETHER — never a global update
    /// followed by an ownership check — and additionally refuses a disabled row so the control plane
    /// keeps that status. It deliberately carries NO revision clause and NO source_system clause:
    /// health is observability, and gating a reporting write on a verified epoch would couple the two
    /// in exactly the direction this programme keeps separating.
    /// </summary>
    [Fact]
    public void EveryHealthStatement_IsTenantScopedAndPreservesDisabled()
    {
        var region = HealthRegion();

        var updates = Regex.Matches(region, @"UPDATE connectors\b.*?(?=""\s*,|""\s*\))",
            RegexOptions.Singleline);

        updates.Count.Should().Be(4,
            "one statement per observation — a fifth means an unreviewed health write appeared");

        foreach (var update in updates.Select(m => m.Value))
        {
            update.Should().Contain("id              = @id");
            update.Should().Contain("organization_id = @org_id");
            update.Should().Contain("health_status  <> 'disabled'",
                "an execution health observation must never overwrite the control plane's status");

            update.Should().NotContain("configuration_revision",
                "health is not verification");
            update.Should().NotContain("source_system",
                "the orchestrator already enforced source identity from the ownership row");
            update.Should().NotContain("RETURNING",
                "affected rows are the complete answer; RETURNING cannot tell missing from " +
                "cross-tenant from disabled anyway");
        }
    }

    // ── No production execution path can reach the old mechanism ──────────────

    /// <summary>
    /// THE WHOLE-ROW UPDATE HAS EXACTLY ONE PRODUCTION CALLER, AND IT IS THE CONTROL PLANE.
    ///
    /// <c>ConnectorService</c> legitimately rewrites the row for Manage edits and for enable/disable —
    /// that IS a whole-record operation, and disabled IS its status to set. What must never come back
    /// is a connector EXECUTION path using it, because execution holds a record it read before doing
    /// slow external work, which is the stale-write window.
    ///
    /// Asserted as an exact set so the sync and backfill cutovers cannot quietly add one.
    /// </summary>
    [Fact]
    public void OnlyTheControlPlane_CallsTheWholeRowConnectorUpdate()
    {
        var callers = ProductionFiles()
            .Where(f => Regex.IsMatch(
                StripComments(File.ReadAllText(f)),
                @"\brepository\.UpdateAsync\(|\bconnectors\.UpdateAsync\("))
            .Select(f => Path.GetFileName(f))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        callers.Should().BeEquivalentTo(
            new[] { "ConnectorService.cs", "ConnectorsController.cs" },
            "the control plane owns whole-record writes. A connector execution file here is an " +
            "execution path persisting state through a twenty-two-column rewrite, which reverts " +
            "whatever changed since it read the record");
    }

    /// <summary>
    /// THE RETIRED HELPER IS GONE, NOT DEPRECATED.
    ///
    /// <c>OdooConnectorHealth.ApplyAsync</c> mutated a record and called <c>UpdateAsync</c>. Leaving it
    /// beside the narrow writer would leave the defect one call away: it compiles, it reads as the
    /// obvious thing to reach for, and nothing would fail if a future sync or backfill cutover used it.
    /// </summary>
    [Fact]
    public void TheWholeRowHealthHelper_NoLongerExistsAnywhere()
    {
        File.Exists(Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors/Odoo/OdooConnectorHealth.cs"))
            .Should().BeFalse("the helper file must be deleted, not left unused");

        var offenders = ProductionFiles()
            .Concat(TestFiles())
            // This guard must be able to NAME what it forbids, so it is not its own offender.
            .Where(f => !Path.GetFileName(f).Equals(
                "ConnectorHealthStructureTests.cs", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("OdooConnectorHealth", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        offenders.Should().BeEmpty(
            "no file may name the retired whole-row health helper: " + string.Join(", ", offenders));
    }

    /// <summary>
    /// NO EXECUTION FILE MUTATES HEALTH IN MEMORY.
    ///
    /// <c>connector.Health.HealthStatus = ...</c> is the shape that only makes sense when something
    /// later saves the record, so its presence in an execution file means a whole-row write is either
    /// there or coming. Production health mutation belongs to the writer's SQL and to the control
    /// plane's own record, nowhere else.
    /// </summary>
    [Fact]
    public void NoConnectorExecutionFile_AssignsHealthFieldsInMemory()
    {
        var offenders = ExecutionFiles()
            .Where(f => Regex.IsMatch(
                StripComments(File.ReadAllText(f)),
                @"\.Health\.\w+\s*="))
            .Select(Path.GetFileName)
            .ToList();

        offenders.Should().BeEmpty(
            "an in-memory health assignment implies a row rewrite to persist it: " +
            string.Join(", ", offenders));
    }

    // ── Health stays out of every decision ────────────────────────────────────

    /// <summary>
    /// HEALTH IS OBSERVABILITY AND NEVER AUTHORITY.
    ///
    /// If eligibility, verification or the approved facts ever read <c>health_status</c> or
    /// <c>consecutive_failures</c>, a reporting field would be deciding whether a connector may run —
    /// so a transient network blip would make a correctly configured connector ineligible, and an
    /// operator could "fix" eligibility by pressing Test until the counter reset.
    ///
    /// The inverse direction is guarded too: the health writer touches no verification column, which
    /// <see cref="EveryHealthStatement_IsTenantScopedAndPreservesDisabled"/> asserts.
    /// </summary>
    [Theory]
    [InlineData("Framework/Execution/ConnectorExecutionEligibilityService.cs")]
    [InlineData("Framework/Execution/ConnectorVerificationCandidate.cs")]
    [InlineData("Framework/Execution/ApprovedExecutionFacts.cs")]
    [InlineData("Framework/Execution/ConnectorExecutionResolution.cs")]
    [InlineData("Framework/Execution/ConnectorOperationOrchestrator.cs")]
    [InlineData("Framework/Execution/ConnectorTestConnectionOrchestrator.cs")]
    [InlineData("Odoo/OdooExecutionConfigurationResolver.cs")]
    [InlineData("Odoo/OdooRuntimeConfigurationBuilder.cs")]
    public void NoEligibilityOrVerificationCode_ReadsHealth(string relativePath)
    {
        var file = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors", relativePath);
        File.Exists(file).Should().BeTrue("{0} must exist to be inspected", relativePath);

        var code = StripComments(File.ReadAllText(file));

        code.Should().NotContain("HealthStatus",
            "{0} must not read a reporting field to decide anything", relativePath);
        code.Should().NotContain("ConsecutiveFailures", relativePath);
        code.Should().NotContain("IConnectorHealthWriter",
            "{0} decides eligibility; recording an observation is not its job", relativePath);
        code.Should().NotContain("health_status", relativePath);
    }

    /// <summary>
    /// RUNTIME HINTS AND HEALTH ARE TWO INDEPENDENT CAPABILITIES, AND THAT INDEPENDENCE IS THE FIX.
    ///
    /// They used to be coupled by accident: both were reachable from the same connector repository, so
    /// the hint's surgical <c>jsonb_set</c> and the health write's whole-row rewrite met on the same
    /// row and the second undid the first. Now each is a narrow port that names only its own columns,
    /// so neither can see the other's state — which is why the ORDER of the two calls stopped
    /// mattering.
    /// </summary>
    [Fact]
    public void TheHintStoreAndTheHealthWriter_ShareNoSurface()
    {
        var hintStore = Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/Odoo/OdooRuntimeHintStore.cs");
        var hintCode = StripComments(File.ReadAllText(hintStore));

        hintCode.Should().NotContain("IConnectorHealthWriter",
            "the hint store records what the source turned out to be; it does not report health");
        hintCode.Should().NotContain("health_status");

        HealthRegion().Should().NotContain("jsonb_set",
            "the health writer must not be able to reach a mapping key");
        HealthRegion().Should().NotContain("_odoo_config",
            "nor the legacy snapshot the hint patch is careful to preserve");
    }

    /// <summary>
    /// THE THRESHOLDS ARE DEFINED ONCE. The SQL binds the constants as parameters and the in-memory
    /// double evaluates the shared rule, so the documented table, the statement and the test cannot
    /// drift into three different answers.
    /// </summary>
    [Fact]
    public void TheThresholds_AreOneSharedDefinition()
    {
        ConnectorHealthThresholds.DegradedAt.Should().Be(3);
        ConnectorHealthThresholds.FailedAt.Should().Be(10);

        var region = HealthRegion();
        region.Should().Contain("@degraded_at",
            "the statement must bind the shared constant, not inline a literal 3");
        region.Should().Contain("@failed_at");
        region.Should().Contain("ConnectorHealthThresholds.DegradedAt");
        region.Should().Contain("ConnectorHealthThresholds.FailedAt");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The health implementation region of the repository, from its marker comment to end of file.
    /// Comments are stripped so prose naming a forbidden column cannot fail a guard about SQL — the
    /// region's own commentary explains which columns it must not touch.
    /// </summary>
    private static string HealthRegion()
    {
        var file = Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/PostgresConnectorRepository.cs");
        var source = File.ReadAllText(file);

        const string marker = "-- Runtime health (IConnectorHealthWriter)";
        var index = source.IndexOf(marker, StringComparison.Ordinal);
        index.Should().BeGreaterThan(0, "the health region marker must exist");

        return StripComments(source[index..]);
    }

    private static IEnumerable<string> ProductionFiles() =>
        Directory.EnumerateFiles(
            Path.Combine(RepoRoot(), "src/OrqentraApi"), "*.cs", SearchOption.AllDirectories);

    private static IEnumerable<string> TestFiles() =>
        Directory.EnumerateFiles(
            Path.Combine(RepoRoot(), "tests/OrqentraApi.Tests"), "*.cs", SearchOption.AllDirectories);

    /// <summary>
    /// Connector EXECUTION: the source adapters and the generic framework. Deliberately excludes
    /// <c>ConnectorService</c> and <c>ConnectorsController</c>, which are the control plane and DO own
    /// whole-record writes.
    /// </summary>
    private static IEnumerable<string> ExecutionFiles()
    {
        var root = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors");
        return Directory.EnumerateFiles(Path.Combine(root, "Odoo"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(
                Path.Combine(root, "Framework"), "*.cs", SearchOption.AllDirectories));
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//.*?$", "", RegexOptions.Multiline);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable");
        return dir!.FullName;
    }
}
