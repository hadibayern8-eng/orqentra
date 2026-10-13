using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.EventTypeFence;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Tests.Connectors.EventTypeFence;

/// <summary>
/// RUNTIME EVENT-TYPE H1c-F3 — the permanent structural guards for API fence propagation.
///
/// <para>
/// What the type system enforces (a required, non-defaulted <see cref="ConnectorEventTypeFence"/> on every dispatch and
/// every executor run) is pinned by reflection so it cannot be relaxed silently; what only the source can show (one
/// read, no refresh, one header construction, no caller input, no early F4/F5 work) is pinned against the files.
/// </para>
/// </summary>
public sealed class EventTypeFenceWiringGuardTests
{
    // ── The contracts ─────────────────────────────────────────────────────────

    [Fact]
    public void TheDispatcher_HasOneMethod_AndItsFenceIsRequired_NeverOptionalOrDefaulted()
    {
        var methods = typeof(IConnectorRawEventDispatcher).GetMethods();
        methods.Should().ContainSingle("no overload exists without a fence");

        var parameters = methods[0].GetParameters();
        parameters.Select(p => p.ParameterType).Should().Equal(
            typeof(ConnectorRawEvent), typeof(ConnectorEventTypeFence), typeof(ConnectorRequestProvenance), typeof(CancellationToken));
        parameters[1].HasDefaultValue.Should().BeFalse();
        parameters[1].IsOptional.Should().BeFalse();
        new NullabilityInfoContext().Create(parameters[1]).WriteState.Should().Be(NullabilityState.NotNull);
        parameters.Should().NotContain(p => p.ParameterType.IsAssignableTo(typeof(System.Collections.IEnumerable))
                                          && p.ParameterType != typeof(string),
            "no header dictionary can stand in for the fence");
    }

    [Fact]
    public void TheExecutorContract_RequiresTheFence_AndTheRunResultCannotLeakIt()
    {
        var execute = typeof(IConnectorOperationExecutor<,,>).GetMethod("ExecuteAsync")!;
        var fence = execute.GetParameters().Single(p => p.ParameterType == typeof(ConnectorEventTypeFence));
        fence.HasDefaultValue.Should().BeFalse();

        typeof(ConnectorOperationalRun<>).GetProperties().Select(p => p.PropertyType)
            .Should().NotContain(typeof(ConnectorEventTypeFence), "the fence never reaches a run result or a response");
        typeof(ConnectorExecutionResolution<>).GetProperty("EventTypeFence", BindingFlags.Instance | BindingFlags.NonPublic)
            .Should().NotBeNull("the resolution carries it internally");
        typeof(ConnectorExecutionResolution<>).GetProperty("EventTypeFence", BindingFlags.Instance | BindingFlags.Public)
            .Should().BeNull("and never publicly");
    }

    // ── One read, one freeze, one header ──────────────────────────────────────

    [Fact]
    public void TheGeneration_ComesFromTheOneOwnershipRead_BesideTheDeclaration()
    {
        var repository = Src("Connectors", "PostgresConnectorRepository.cs");
        Regex.IsMatch(repository,
                @"c\.event_type_fence_generation\s+AS event_type_fence_generation,\s+c\.event_type_definitions::text\s+AS event_type_definitions,\s+c\.enabled\s+AS enabled\s+FROM connectors c\s+WHERE c\.id = @id AND c\.organization_id = @org_id")
            .Should().BeTrue("the generation and the declaration are ONE row observation");
        // H1c: the declaration replacement reads the generation ONLY as its compare-and-set token, inside its own locked
        // transaction (the lock read and the trigger's RETURNING) - it never makes a fence and never writes it.
        var h1cStart = repository.IndexOf("// -- Event-type declaration replacement (IConnectorDeclarationStore", StringComparison.Ordinal);
        var h1cEnd = repository.IndexOf("// -- Runtime health (IConnectorHealthWriter)", StringComparison.Ordinal);
        h1cStart.Should().BeGreaterThan(0);
        h1cEnd.Should().BeGreaterThan(h1cStart);
        var h1c = repository[h1cStart..h1cEnd];
        var outside = repository[..h1cStart] + repository[h1cEnd..];
        Regex.Matches(outside, @"event_type_fence_generation\s+AS").Count.Should().Be(1, "no second generation read outside H1c");
        Regex.Matches(h1c, @"event_type_fence_generation\s+AS").Count.Should().Be(2, "H1c: the locked read and the RETURNING of V042's result");
        // A SET-list assignment is unqualified (PostgreSQL forbids an alias there); the only legal use is the
        // alias-qualified WHERE comparison.
        Regex.IsMatch(h1c, @"(?<!c\.)\bevent_type_fence_generation\s*=").Should().BeFalse(
            "only V042 writes the generation; H1c compares it in WHERE and reads it back");
        h1c.Should().NotContain("connector_event_type_declaration_generations", "only V042 writes the history");

        var eligibility = Src("Connectors", "Framework", "Execution", "ConnectorExecutionEligibilityService.cs");
        Regex.Matches(eligibility, @"GetOwnershipRowAsync\(").Count.Should().Be(1);
        eligibility.Should().Contain("eventTypeFence: ConnectorEventTypeFence.FromPersisted(row.EventTypeFenceGeneration)");
        eligibility.Should().Contain("declaration: StrictEventTypeDeclaration.Parse(row.EventTypeDefinitionsJson)");
    }

    [Fact]
    public void OnlyTheEligibilityService_MakesAFence_InProductionSource()
    {
        ProductionFiles()
            .Where(f => f.Text.Contains("ConnectorEventTypeFence.FromPersisted(", StringComparison.Ordinal))
            .Select(f => f.Name)
            .Should().Equal(["ConnectorExecutionEligibilityService.cs"],
                "a fence is made only from the persisted row - never from a request, a header, a body or configuration");
    }

    [Fact]
    public void NothingReReadsOrRefreshesTheGeneration_AfterAdmission()
    {
        // The executors and the dispatch path hold no route back to the connector row: no repository, no ownership
        // read, no fence factory, no generation column. A narrowing mid-run therefore cannot change a run's fence.
        foreach (var file in new[]
                 {
                     Src("Connectors", "Odoo", "OdooSyncExecutor.cs"),
                     Src("Connectors", "Odoo", "OdooModelSyncOrchestrator.cs"),
                     Src("Connectors", "Odoo", "OdooBackfillExecutor.cs"),
                     Src("Connectors", "Dynamics365BusinessCentral", "BusinessCentralSyncExecutor.cs"),
                     Src("Connectors", "Framework", "Dispatch", "ConnectorRawEventDispatcher.cs"),
                     Src("Connectors", "Framework", "Execution", "ConnectorOperationOrchestrator.cs"),
                 })
        {
            file.Should().NotContainAny(
                "GetOwnershipRowAsync", "IConnectorConfigurationRepository", "FromPersisted(", "EventTypeFenceGeneration",
                "event_type_fence_generation", "IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>");
        }

        Src("Connectors", "Framework", "Execution", "ConnectorOperationOrchestrator.cs")
            .Should().Contain("executor.ExecuteAsync(context, resolution.Configuration, plan.Request, resolution.EventTypeFence!, ct)");
    }

    [Fact]
    public void EveryProductionDispatch_PassesTheRunsFrozenFence()
    {
        var calls = ProductionFiles()
            .SelectMany(f => Regex.Matches(f.Text, @"\bdispatcher\.DispatchAsync\((?<args>[^;]*?)\);", RegexOptions.Singleline)
                .Select(m => (f.Name, Args: Regex.Replace(m.Groups["args"].Value, @"\s+", " ").Trim())))
            .ToList();

        calls.Should().BeEquivalentTo(new[]
        {
            ("OdooModelSyncOrchestrator.cs", "rawEvent, fence, provenance, dispatchCt"),
            ("OdooBackfillExecutor.cs", "rawEvent, fence, provenance, sourceCt"),
            ("BusinessCentralSyncExecutor.cs",
             "BusinessCentralEventMapper.ToRawEvent(run.OrganizationId, run.ConnectorId, row), run.Fence, run.Provenance, ct"),
        }, "every emitting executor dispatches with ITS run's fence - a new dispatch site must be added here deliberately");

        ProductionFiles().Where(f => Regex.IsMatch(f.Text, @"\.DispatchAsync\("))
            .Select(f => f.Name).Distinct()
            .Should().BeEquivalentTo(["OdooModelSyncOrchestrator.cs", "OdooBackfillExecutor.cs", "BusinessCentralSyncExecutor.cs"]);
    }

    [Fact]
    public void TheSchedulerAndEveryFunnel_ConvergeOnTheSameOrchestrator_WithNoFenceOfTheirOwn()
    {
        foreach (var file in new[]
                 {
                     Src("Connectors", "Odoo", "OdooSchedulerService.cs"),
                     Src("Connectors", "Odoo", "OdooConnectorService.cs"),
                     Src("Connectors", "Odoo", "OdooBackfillService.cs"),
                     Src("Connectors", "Dynamics365BusinessCentral", "BusinessCentralConnectorAdapter.cs"),
                 })
        {
            file.Should().NotContainAny("ConnectorEventTypeFence", "DispatchAsync(", "event_type_fence",
                "the fence exists only inside an admitted run; no funnel, scheduler included, can mint or bypass it");
        }
        Src("Connectors", "Odoo", "OdooSchedulerService.cs").Should().Contain("SyncNowAsync(");
    }

    [Fact]
    public void TheHeader_IsBuiltOnce_InTheDispatcher_FromTheFence_AndNeverFromInboundInput()
    {
        ProductionFiles().Where(f => Code(f.Text).Contains("X-Orqentra-Event-Type-Fence", StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Name).Should().Equal(["ConnectorEventTypeFence.cs"], "one spelling of the header in code, in one place");

        var dispatcher = Src("Connectors", "Framework", "Dispatch", "ConnectorRawEventDispatcher.cs");
        Regex.Matches(dispatcher, @"request\.Headers\.Add\(EventTypeFenceHeader, fence\.HeaderValue\);").Count.Should().Be(1);
        Regex.Matches(dispatcher, @"EventTypeFenceHeader").Count.Should().Be(2, "declared once, added once");
        ProductionFiles().Where(f => f.Text.Contains(".HeaderValue", StringComparison.Ordinal))
            .Select(f => f.Name).Should().Equal(["ConnectorRawEventDispatcher.cs"]);

        // No inbound request can supply it: nothing outside the connector framework names the fence type, and no
        // controller, filter or middleware reads a header of that name.
        ProductionFiles().Where(f => f.Text.Contains("ConnectorEventTypeFence", StringComparison.Ordinal))
            .Should().OnlyContain(f => f.Path.Contains(Path.Combine("src", "OrqentraApi", "Connectors")),
                "no controller, DTO, middleware or filter touches the fence");
        ProductionFiles().Where(f => Regex.IsMatch(f.Text, @"Request\.Headers\[?[^\n]*(Fence|fence)"))
            .Should().BeEmpty();
    }

    [Fact]
    public void Only409OnTheEventDispatcher_IsAFenceRefusal()
    {
        ProductionFiles().Where(f => f.Text.Contains("ConnectorDispatchResult.FenceRejected()", StringComparison.Ordinal))
            .Select(f => f.Name).Should().Equal(["ConnectorRawEventDispatcher.cs"], "no other 409 anywhere gains this meaning");
        Regex.IsMatch(Src("Connectors", "Framework", "Dispatch", "ConnectorRawEventDispatcher.cs"),
                @"if \(status == \(int\)HttpStatusCode\.Conflict\)\s*\{.{0,400}?return ConnectorDispatchResult\.FenceRejected\(\);",
                RegexOptions.Singleline)
            .Should().BeTrue();
    }

    [Fact]
    public void TheFenceValue_IsNeverAProductionLogArgument()
    {
        foreach (var f in ProductionFiles())
        {
            foreach (Match log in Regex.Matches(f.Text, @"logger\.Log\w+\((?<args>[^;]*?)\);", RegexOptions.Singleline))
            {
                // Template prose may SAY "event-type fence"; no argument may BE the fence or its generation.
                var arguments = Regex.Replace(log.Groups["args"].Value, @"""(?:[^""\\]|\\.)*""", @"""""");
                arguments.Should().NotMatchRegex(@"\b(fence|Fence|HeaderValue|Generation)\b",
                    "{0}: a log call must never take the fence (or its generation) as an argument", f.Name);
            }
        }
    }

    // ── F3 → F5 boundary: the fence the API freezes is the fence validate judges by ───────────────────

    [Fact]
    public void ValidateProduction_RequiresTheRawFenceIngestStamps_AndReadsOnlyTheGenerationHistory()
    {
        // H1c-F4 stamps the raw header in ingest; H1c-F5 makes validate REQUIRE exactly that header and judge the event
        // by the immutable declaration history of that generation - never the current declaration or generation.
        var ingest = Path.Combine(RepoRoot(), "services", "orqentra-ingest", "src");
        File.ReadAllText(Path.Combine(ingest, "events", "event-type-fence.ts"))
            .Should().Contain("export const RAW_EVENT_TYPE_FENCE_HEADER = 'event_type_fence_generation';",
                "ingest (F4) stamps the raw header validate requires (F5)");

        var src = Path.Combine(RepoRoot(), "services", "orqentra-validate", "src");
        var envelope = File.ReadAllText(Path.Combine(src, "validation", "raw-envelope.ts"));
        Regex.Match(envelope, @"(?s)export const MANDATORY_HEADERS = \[(?<names>.*?)\] as const;").Groups["names"].Value
            .Should().Contain("'event_type_fence_generation'", "validate (F5) refuses a raw record without the fence");

        var lookup = Regex.Replace(File.ReadAllText(Path.Combine(src, "contract", "pg-connector-contract-lookup.ts")),
            @"(?s)/\*.*?\*/|//[^\n]*", " ");
        lookup.Should().Contain("LEFT JOIN connector_event_type_declaration_generations h",
            "the declaration comes from the generation's history row");
        lookup.Should().Contain("h.fence_generation = $3", "exactly the event's generation");
        lookup.Should().NotContain("c.event_type_definitions", "never the connector's CURRENT declaration");
        lookup.Should().NotContain("event_type_fence_generation", "never the connector's CURRENT generation");
    }

    [Fact]
    public void V042_IsUnchanged_AndOnlyTheSchedulerPolicyV043FollowsIt()
    {
        var migrations = Path.Combine(RepoRoot(), "migrations", "postgresql");
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(migrations, "V042__event_type_fence_persistence.sql"))))
            .ToLowerInvariant().Should().Be("5eca24010a0278c082f69197fee8ba7a411e31ccd169433d91da8eb6816b5225");
        // A .NET search pattern has no character classes ("V04[3-9]__*" matched nothing), so parse every version.
        // Connector Scheduler Identity SI-1 added V043 (the role-scoped scheduler policy, pinned by
        // SchedulerDatabaseAuthorityGuardTests); nothing touches the fence after V042, and nothing follows V043.
        Directory.EnumerateFiles(migrations, "V*__*.sql").Select(Path.GetFileName)
            .Select(n => Regex.Match(n!, @"^V(\d+)__"))
            .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value))
            .Max().Should().Be(45, "V045 (the S12-G3 graph routing authority) is the highest migration; neither it nor V044 names a fence object");
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private sealed record SourceFile(string Path, string Name, string Text);

    private static IReadOnlyList<SourceFile> ProductionFiles()
    {
        var src = Path.Combine(RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi");
        return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(f => new SourceFile(f, Path.GetFileName(f), File.ReadAllText(f)))
            .ToList();
    }

    /// <summary>Source with comments removed (doc comments may NAME the header; only code may not repeat it).</summary>
    private static string Code(string text) => Regex.Replace(text, @"//[^\n]*", " ");

    private static string Src(params string[] parts)
        => File.ReadAllText(Path.Combine([RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi", .. parts]));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }
}
