using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1b — THE PERMANENT WIRING GUARD (it replaces H1a's "not wired" guard, which H1b intentionally
/// retired). It pins WHERE coverage runs, in WHAT ORDER, for WHICH operations — and where it must NOT run.
///
/// <para>
/// Behaviour is proved by <see cref="ExecutionAdmissionCoverageTests"/>; this file proves the structure that makes
/// the behaviour unavoidable: one admission point (the orchestrator), freeze → coverage → execute with the FROZEN
/// request, every executor explicitly classified, the Odoo sync plan never re-derived, no per-record use, no bypass.
/// Static source scans prove what the code NAMES and in what ORDER — the behavioural tests prove what it DOES.
/// </para>
/// </summary>
public sealed class EventTypeCoverageWiringGuardTests
{
    private const string Src = "services/orqentra-api/src/OrqentraApi/";

    // ── the one admission point, in order ─────────────────────────────────────

    [Fact]
    public void TheOrchestrator_Resolves_ThenFreezes_ThenAdmits_ThenExecutesTheFrozenRequest()
    {
        var code = Method(Read("Connectors/Framework/Execution/ConnectorOperationOrchestrator.cs"), "RunAsync");

        var resolve = Index(code, "eligibility.ResolveOperationalAsync(");
        var blocked = Index(code, "ConnectorOperationalRun<TResult>.Blocked(");
        var freeze = Index(code, "executor.FreezePlanAsync(");
        var admit = Index(code, "coverage.AdmitAsync(");
        var execute = Index(code, "executor.ExecuteAsync(");

        new[] { resolve, blocked, freeze, admit, execute }.Should().BeInAscendingOrder(
            "eligibility first (a blocked connector is never frozen), then plan freeze, then coverage, then execution");
        Count(code, "executor.FreezePlanAsync(").Should().Be(1, "the plan is frozen exactly once per run");
        Count(code, "coverage.AdmitAsync(").Should().Be(1, "coverage is decided exactly once per run");
        Count(code, "executor.ExecuteAsync(").Should().Be(1);

        code.Should().MatchRegex(@"if \(plan\.Emits\)\s*await coverage\.AdmitAsync\(context, resolution\.Declaration!, plan\.Producible!, ct\);",
            "every EMITTING plan is admitted against the declaration from the SAME eligibility read");
        code.Should().Contain("executor.ExecuteAsync(context, resolution.Configuration, plan.Request, resolution.EventTypeFence!, ct)",
            "the executor receives the FROZEN request and (H1c-F3) the fence from the SAME eligibility read, never the caller's original");
        code.Should().NotMatchRegex(@"executor\.ExecuteAsync\([^)]*\brequest\b",
            "passing the original request would let a source re-derive its plan after coverage");
        code.Should().NotContain("catch", "a coverage refusal is never swallowed into an admission");
    }

    [Fact]
    public void TheDeclaration_ComesFromTheOneOwnershipRowRead_ThroughTheOneStrictParser()
    {
        var eligibility = Read("Connectors/Framework/Execution/ConnectorExecutionEligibilityService.cs");
        eligibility.Should().Contain("StrictEventTypeDeclaration.Parse(row.EventTypeDefinitionsJson)");
        Count(eligibility, "GetOwnershipRowAsync(").Should().Be(1, "no second connector read exists for coverage");

        Read("Connectors/PostgresConnectorRepository.cs").Should().MatchRegex(
            @"c\.event_type_definitions::text\s+AS event_type_definitions\s+FROM connectors c\s+WHERE c\.id = @id AND c\.organization_id = @org_id",
            "the declaration is read in the same single, tenant-scoped ownership statement");
    }

    // ── every executor is explicitly classified ───────────────────────────────

    private static readonly Dictionary<string, string> Emitting = new(StringComparer.Ordinal)
    {
        ["Connectors/Odoo/OdooSyncExecutor.cs"] = "OdooProducibleEventTypes.ForFrozenPlan(plan.TargetModels)",
        ["Connectors/Odoo/OdooBackfillExecutor.cs"] = "OdooProducibleEventTypes.ForFrozenPlan(request.Plan.Models)",
        ["Connectors/Dynamics365BusinessCentral/BusinessCentralSyncExecutor.cs"] = "BusinessCentralProducibleEventTypes.ForConfiguration(configuration)",
    };

    private static readonly string[] NonEmitting =
    [
        "Connectors/Odoo/OdooDiscoveryExecutor.cs",
        "Connectors/Dynamics365BusinessCentral/BusinessCentralDiscoveryExecutor.cs",
    ];

    [Fact]
    public void EveryProductionExecutor_IsClassified_AndEveryDispatchingOneIsEmitting()
    {
        var executorTypes = typeof(IConnectorOperationExecutor<,,>).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false }
                && t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IConnectorOperationExecutor<,,>)))
            .Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();

        executorTypes.Should().Equal(
            Emitting.Keys.Concat(NonEmitting).Select(p => Path.GetFileNameWithoutExtension(p)).Order(StringComparer.Ordinal),
            "a NEW executor must be classified here deliberately — emitting (coverage-checked) or not");

        foreach (var (file, calculator) in Emitting)
        {
            var freeze = Method(Read(file), "FreezePlanAsync");
            freeze.Should().Contain("Emitting(", "{0} dispatches connector events, so its plan must be coverage-checked", file);
            freeze.Should().Contain(calculator, "{0} declares its producible set from H1a's calculation over its frozen plan", file);
        }

        foreach (var file in NonEmitting)
        {
            var code = Read(file);
            Method(code, "FreezePlanAsync").Should().Contain("NonEmitting(").And.NotContain("Emitting(request,");
            code.Should().NotContain("IConnectorRawEventDispatcher", "{0} is classified non-emitting, so it must not dispatch", file);
            code.Should().NotContain("OdooModelSyncOrchestrator", file);
        }
    }

    [Fact]
    public void ResetSyncState_IsTheOnlyNonEmittingBackfillMode()
    {
        var freeze = Method(Read("Connectors/Odoo/OdooBackfillExecutor.cs"), "FreezePlanAsync");
        freeze.Should().MatchRegex(@"request\.Mode == ConnectorBackfillMode\.ResetSyncState\s*\?\s*ConnectorRunPlan<OdooBackfillExecution>\.NonEmitting\(request\)",
            "only reset_sync_state (no Vault, no source, no dispatch) is exempt; rebuild, force-republish and dry runs are checked");
        Count(freeze, "NonEmitting(").Should().Be(1);
    }

    // ── Odoo sync: freeze once, never re-derive ───────────────────────────────

    [Fact]
    public void TheOdooSyncPlan_IsFrozenBeforeSourceWork_AndNeverReDerived()
    {
        var executor = Read("Connectors/Odoo/OdooSyncExecutor.cs");
        var freeze = Method(executor, "FreezePlanAsync");
        freeze.Should().Contain("modelSync.FreezePlanAsync(");
        foreach (var sideEffect in new[] { "secretStore", "historyRepository", "apiClientFactory", "health.", "runtimeHints", "SyncLocks" })
            freeze.Should().NotContain(sideEffect, "plan freeze is read-only: {0} would be source work before coverage", sideEffect);

        var execute = Method(executor, "ExecuteAsync");
        Index(execute, "request.Plan").Should().BeLessThan(Index(execute, "syncLock"),
            "a run without a frozen plan is refused before the lock, Vault or a run row");
        executor.Should().NotContain("GetLatestSnapshotAsync", "the executor never reads discovery itself");
        executor.Should().NotMatchRegex(@"modelSync\.RunAsync\(", "the snapshot-reading overload would re-derive the plan");
        executor.Should().Contain("modelSync.RunFrozenAsync(");
        Index(executor, "HasSecretAsync").Should().BeGreaterThan(Index(executor, "public async Task<OdooSyncResult> ExecuteAsync"),
            "Vault is only touched inside ExecuteAsync, which runs after admission");

        var modelSync = Read("Connectors/Odoo/OdooModelSyncOrchestrator.cs");
        Method(modelSync, "RunFrozenAsync").Should().NotContain("GetLatestSnapshotAsync",
            "the frozen run reads no snapshot: a discovery refresh mid-run changes the NEXT run only");

        // No production file calls the snapshot-reading convenience overload.
        ProductionFiles().Where(f => !f.Path.EndsWith("OdooModelSyncOrchestrator.cs", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(f.Code, @"\.RunAsync\(\s*syncRunId"))
            .Select(f => f.Path).Should().BeEmpty();
    }

    // ── every entry path reaches the guarded orchestrator ─────────────────────

    [Fact]
    public void EveryOdooSyncEntryPoint_FunnelsThroughTheGuardedOrchestrator()
    {
        var service = Read("Connectors/Odoo/OdooConnectorService.cs");
        Method(service, "SyncNowAsync").Should().Contain("sync.RunAsync(context, new OdooSyncExecution { Request = request }, ct)",
            "the one sync funnel calls the generic orchestrator, never an executor");
        service.Should().Contain("IConnectorOperationOrchestrator<").And.NotContain("OdooSyncExecutor");

        Read("Controllers/OdooConnectorController.cs").Should().Contain("odooService.SyncNowAsync(",
            "the legacy route uses the same funnel");
        Read("Connectors/Odoo/OdooSchedulerService.cs").Should().Contain("svc.SyncNowAsync(",
            "the scheduler (disabled today) uses the same funnel when enabled");
        Method(Read("Connectors/Odoo/OdooConnectorAdapter.cs"), "SyncCoreAsync").Should().Contain("SyncNowAsync(",
            "the generic route reaches the same funnel through the adapter");

        var backfill = Read("Connectors/Odoo/OdooBackfillService.cs");
        var run = Method(backfill, "RunBackfillAsync");
        Index(run, "WriteAuditLogAsync(").Should().BeLessThan(Index(run, "backfill.RunAsync("),
            "the backfill_started REQUEST-INTENT audit is written before eligibility and coverage (approved exception)");
        run.Should().NotContain("ConnectorEventTypeCoverageIncompleteException", "a coverage refusal propagates untouched");

        Method(Read("Connectors/Dynamics365BusinessCentral/BusinessCentralConnectorAdapter.cs"), "SyncCoreAsync")
            .Should().Contain("sync.RunAsync(context, request, ct)");
    }

    // ── where coverage must NOT be, and no bypass ─────────────────────────────

    [Fact]
    public void CoverageAppearsOnlyAtTheAdmissionPoint_NeverPerRecord_NeverInDiscovery_OrDeclarationWriters()
    {
        var allowed = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [@"\bAdmitAsync\("] =
            [
                "Connectors/Framework/Execution/ConnectorOperationOrchestrator.cs",
                "Connectors/Framework/EventTypeCoverage/ConnectorEventTypeCoverageAdmission.cs",
            ],
            [@"\bEventTypeCoverageAuthority\.Evaluate\("] = ["Connectors/Framework/EventTypeCoverage/ConnectorEventTypeCoverageAdmission.cs"],
            [@"\bOdooProducibleEventTypes\.ForFrozenPlan\("] =
                ["Connectors/Odoo/OdooSyncExecutor.cs", "Connectors/Odoo/OdooBackfillExecutor.cs"],
            [@"\bBusinessCentralProducibleEventTypes\.For"] = ["Connectors/Dynamics365BusinessCentral/BusinessCentralSyncExecutor.cs"],
            [@"\bConnectorEventTypeCoverageIncompleteException\b"] =
            [
                "Connectors/Framework/EventTypeCoverage/ConnectorEventTypeCoverageAdmission.cs",
                "Filters/GlobalExceptionFilter.cs",
            ],
            ["CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE"] = ["Connectors/Framework/EventTypeCoverage/EventTypeCoverageAuthority.cs"],
        };

        using var scope = new FluentAssertions.Execution.AssertionScope();
        foreach (var (pattern, files) in allowed)
        {
            var users = ProductionFiles().Where(f => Regex.IsMatch(f.Code, pattern)).Select(f => f.Path)
                .Order(StringComparer.Ordinal).ToArray();
            users.Should().BeEquivalentTo(files, "'{0}' is allowed exactly there (anti-vacuity: it must exist there too)", pattern);
        }

        // Explicitly NOT wired: per-record mapping/dispatch, discovery, and the declaration writers (H1c).
        foreach (var file in new[]
                 {
                     "Connectors/Odoo/OdooModelSyncOrchestrator.cs", "Connectors/Odoo/Adapters/OdooModelAdapters.cs",
                     "Connectors/Framework/Dispatch/ConnectorRawEventDispatcher.cs",
                     "Connectors/Odoo/OdooDiscoveryExecutor.cs", "Connectors/Odoo/OdooDiscoveryService.cs",
                     "Connectors/ConnectorService.cs", "Controllers/ConnectorsController.cs",
                 })
        {
            Read(file).Should().NotMatchRegex(@"\bAdmitAsync\(|EventTypeCoverageAuthority|ProducibleEventTypes\.For|StrictEventTypeDeclaration",
                "{0} must not decide coverage: per-record checks, discovery and declaration replacement (H1c) are out of H1b", file);
        }
    }

    [Fact]
    public void ThereIsNoCoverageBypass_FlagForceOrEnvironmentOverride()
    {
        var bypass = new Regex(@"(?i)(skip|bypass|disable|ignore|force|allow)\w{0,20}(coverage|eventtypeenforcement|declarationcheck)|coverage\w{0,20}(optional|disabled|bypass|off)\b");
        ProductionFiles().Where(f => bypass.IsMatch(f.Code)).Select(f => f.Path).Should().BeEmpty(
            "there is no permissive coverage mode: no flag, no force parameter, no environment switch");

        Read("OrqentraApiServiceRegistration.cs").Should().Contain(
            "services.AddScoped<IConnectorEventTypeCoverageAdmission, ConnectorEventTypeCoverageAdmission>();",
            "the production admission is the one composed — never a permissive substitute");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static string Read(string relative) => StripComments(File.ReadAllText(Path.Combine(RepoRoot(), Src, relative)));

    private static IEnumerable<(string Path, string Code)> ProductionFiles()
    {
        var root = Path.Combine(RepoRoot(), Src);
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(f => (Path.GetRelativePath(root, f).Replace('\\', '/'), StripComments(File.ReadAllText(f))))
            .ToList();
    }

    /// <summary>The text of the first method named <paramref name="name"/>, by brace matching from its signature.</summary>
    private static string Method(string code, string name)
    {
        var m = Regex.Match(code, $@"\b{Regex.Escape(name)}\s*\(");
        m.Success.Should().BeTrue("method {0} must exist", name);
        var open = code.IndexOf('{', m.Index);
        var arrow = code.IndexOf("=>", m.Index, StringComparison.Ordinal);
        if (arrow >= 0 && (open < 0 || arrow < open))
        {
            var end = code.IndexOf(";\n", arrow, StringComparison.Ordinal);
            return code[m.Index..(end < 0 ? code.Length : end + 1)];
        }
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '{') depth++;
            else if (code[i] == '}' && --depth == 0) return code[m.Index..(i + 1)];
        }
        return code[m.Index..];
    }

    private static int Index(string code, string token)
    {
        var i = code.IndexOf(token, StringComparison.Ordinal);
        i.Should().BeGreaterThanOrEqualTo(0, "'{0}' must exist", token);
        return i;
    }

    private static int Count(string code, string token) => Regex.Matches(code, Regex.Escape(token)).Count;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "services", "orqentra-api", "src")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//.*?$", "", RegexOptions.Multiline);
    }
}
