using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE TEMPORARY D4 EXECUTION-CONSUMPTION GUARD.
///
/// READ THIS BEFORE CHANGING ANYTHING HERE. This guard is scaffolding for the gap between D4 and D5.
/// It is NOT the permanent D5 execution test and must never be described as one.
///
/// THE OBLIGATION IT ENFORCES
///
/// D4 makes generic connector configuration WRITABLE over HTTP. It deliberately does not make it
/// EXECUTABLE. The binding rule recorded with the D4 architecture is:
///
///     Persisted generic configuration is DESIRED configuration, not guaranteed-operational
///     configuration. It may be consumed operationally ONLY when
///         verified_configuration_revision == configuration_revision
///     AND pending_secret_mutation_id IS NULL.
///
/// That rule cannot be enforced in D4, because D4 has no generic execution consumer to enforce it
/// on. A secret-bearing PUT can fail after PostgreSQL has persisted the new document and advanced
/// the epoch, leaving NEW document + OLD secret at an unverified epoch. Today that state is inert:
/// no execution path reads generic configuration at all. This guard is what keeps it inert, so the
/// deferred obligation stays enforceable rather than merely written down.
///
/// WHAT D5 MUST DO WITH IT
///
/// D5 introduces generic execution and, with it, the exact-current-verification + no-pending-marker
/// gate. At that point this guard is REPLACED by tests that prove the gate holds — an unverified or
/// mid-mutation epoch must not execute. Deleting it without that replacement removes the only thing
/// standing between a failed credential write and a connector running on a half-applied
/// configuration.
///
/// WHAT IT ACTUALLY CHECKS
///
///   1. the exact set of files that may touch IConnectorConfigurationRepository (a new consumer
///      anywhere in the API becomes visible immediately, wherever it is written)
///   2. the four execution operations' source is free of generic-configuration identifiers
///   3. the execution TYPE GRAPH cannot receive the configuration repository, transitively
///   4. no execution service takes IServiceProvider, which would defeat (3)
/// </summary>
public sealed class ConnectorGenericExecutionGuardTests
{
    /// <summary>
    /// EVERY file permitted to consume generic configuration persistence, and why.
    ///
    /// This is an allow-list rather than a deny-list on purpose: a deny-list only catches the places
    /// somebody thought to forbid, whereas this fails on ANY new consumer, in any folder, under any
    /// name. Adding an entry here is a deliberate act with a reviewer attached.
    /// </summary>
    private static readonly string[] ApprovedConfigurationConsumers =
    [
        // The contract itself.
        "IConnectorConfigurationRepository.cs",
        // The only implementation.
        "PostgresConnectorRepository.cs",
        // D3C — generic secret routing owns the epoch/marker protocol.
        "ConnectorSecretRoutingService.cs",
        // D4 — the configuration write service owns the audit-before-Vault ordering.
        "ConnectorConfigurationService.cs",
        // Composition.
        "OrqentraApiServiceRegistration.cs",
    ];

    /// <summary>
    /// Identifiers that mean "this code consumes the generic configuration model". Chosen to be
    /// unmistakable: "configuration" alone is an everyday identifier (<c>IConfiguration
    /// configuration</c> is injected all over the execution surface), and scanning for it would
    /// produce excuses until the guard meant nothing.
    /// </summary>
    private static readonly string[] GenericConfigurationConsumptionIdentifiers =
    [
        "IConnectorConfigurationRepository",
        "ConnectorConfigurationState",
        "GetConfigurationStateAsync",
        "ConnectorConfigurationDocument",
        "configuration_revision",
        "verified_configuration_revision",
    ];

    /// <summary>
    /// The source that implements the four execution operations named in the D4 scope:
    /// test-connection, discovery, sync and backfill — plus the generic adapter layer they are
    /// reached through, and the controllers that expose them.
    /// </summary>
    private static readonly string[] ExecutionSourcePaths =
    [
        "src/OrqentraApi/Connectors/Odoo",
        "src/OrqentraApi/Connectors/Framework/ConnectorAdapterBase.cs",
        "src/OrqentraApi/Connectors/Framework/ConnectorAdapterResolver.cs",
        "src/OrqentraApi/Connectors/Framework/IConnectorAdapter.cs",
        "src/OrqentraApi/Connectors/Framework/ConnectorExecutionContext.cs",
        "src/OrqentraApi/Connectors/Framework/ConnectorOperationContracts.cs",
        "src/OrqentraApi/Controllers/ConnectorExecutionController.cs",
        "src/OrqentraApi/Controllers/OdooConnectorController.cs",
        "src/OrqentraApi/Controllers/ConnectorsController.cs",
    ];

    /// <summary>The execution types whose dependency graphs must stay clean.</summary>
    private static readonly Type[] ExecutionRoots =
    [
        typeof(OdooConnectorAdapter),
        typeof(OdooConnectorService),
        typeof(OdooDiscoveryService),
        typeof(OdooBackfillService),
        typeof(OdooModelSyncOrchestrator),
        typeof(OdooSchedulerService),
        typeof(ConnectorAdapterResolver),
    ];

    // ── 1. Nothing new may consume configuration persistence ──────────────────

    [Fact]
    public void OnlyTheApprovedFiles_ConsumeGenericConfigurationPersistence()
    {
        var consumers = EnumerateApiSource()
            .Where(f => StripComments(File.ReadAllText(f))
                .Contains("IConnectorConfigurationRepository", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        consumers.Should().BeEquivalentTo(
            ApprovedConfigurationConsumers.OrderBy(n => n, StringComparer.Ordinal),
            "generic configuration persistence has a CLOSED set of consumers until D5. A new one " +
            "is not necessarily wrong, but it must be a deliberate decision — and if it sits on an " +
            "execution path it is the exact pre-D5 hazard this guard exists to make visible");
    }

    // ── 2. The execution operations' source is clean ──────────────────────────

    [Fact]
    public void NoExecutionSourceFile_MentionsGenericConfiguration()
    {
        var offenders = new List<string>();

        foreach (var file in ExecutionSourceFiles())
        {
            var code = StripComments(File.ReadAllText(file));
            foreach (var identifier in GenericConfigurationConsumptionIdentifiers)
            {
                if (code.Contains(identifier, StringComparison.Ordinal))
                    offenders.Add($"{Path.GetFileName(file)} -> {identifier}");
            }
        }

        offenders.Should().BeEmpty(
            "test-connection, discovery, sync and backfill must run on legacy Odoo state alone " +
            "until D5 implements the verification gate. A source-level reference is how an " +
            "accidental consumer arrives even when the type graph looks clean — for instance " +
            "through IServiceProvider or a static helper");
    }

    [Fact]
    public void TheExecutionSourceScan_ActuallyReadsFiles()
    {
        // Without this the scan above passes vacuously if a path is renamed and silently matches
        // nothing.
        ExecutionSourceFiles().Should().HaveCountGreaterThan(10,
            "the execution surface is several files; an empty or tiny scan means the paths are wrong");
    }

    // ── 3. The execution type graph cannot receive it ─────────────────────────

    [Fact]
    public void NoExecutionType_CanBeGivenTheConfigurationRepository()
    {
        var forbidden = new[]
        {
            typeof(IConnectorConfigurationRepository),
            typeof(IConnectorConfigurationProviderResolver),
            typeof(ConnectorSecretRoutingService),
        };

        var offenders = new List<string>();

        foreach (var root in ExecutionRoots)
        {
            foreach (var dependency in TransitiveConstructorDependencies(root))
            {
                if (forbidden.Contains(dependency))
                    offenders.Add($"{root.Name} -> {dependency.Name}");
            }
        }

        offenders.Should().BeEmpty(
            "an execution service that can be HANDED the generic configuration model is one edit " +
            "away from reading it. Until D5 enforces exact-current verification and no pending " +
            "marker, execution must be structurally unable to receive it");
    }

    [Fact]
    public void NoExecutionType_TakesAServiceProvider()
    {
        // A service locator would let any execution type reach the configuration repository at
        // runtime while the type-graph check above still passed.
        var offenders = ExecutionRoots
            .SelectMany(t => t.GetConstructors().SelectMany(c => c.GetParameters()))
            .Where(p => p.ParameterType == typeof(IServiceProvider))
            .Select(p => p.Member.DeclaringType!.Name)
            .Distinct()
            .ToList();

        offenders.Should().BeEmpty(
            "IServiceProvider in an execution constructor turns the dependency graph into a " +
            "suggestion; the guard above would keep passing while the code read anything it liked");
    }

    [Fact]
    public void TheTypeGraphWalk_ActuallyFindsDependencies()
    {
        // Vacuity check: a walk that returned nothing would satisfy every assertion above.
        TransitiveConstructorDependencies(typeof(OdooConnectorAdapter))
            .Should().Contain(typeof(IOdooConnectorService),
                "the adapter's real dependencies must be discoverable, or the graph check is empty");
    }

    // ── 4. The controllers that DO expose configuration are the D4 ones only ──

    /// <summary>
    /// D4 adds an HTTP surface for configuration; it does not add one for generic EXECUTION of it.
    /// This pins which controller may speak about configuration at all, so a configuration read or
    /// write cannot quietly appear on an execution route where no verification gate exists.
    /// </summary>
    [Fact]
    public void OnlyTheConfigurationController_ExposesConfigurationOverHttp()
    {
        var controllersDir = Path.Combine(RepoRoot(), "src/OrqentraApi/Controllers");

        var speakers = Directory
            .EnumerateFiles(controllersDir, "*.cs", SearchOption.AllDirectories)
            .Where(path => StripComments(File.ReadAllText(path))
                .Contains("ConnectorConfigurationService", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        speakers.Should().BeEquivalentTo(["ConnectorConfigurationController.cs"],
            "exactly one controller owns the generic configuration surface");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Files inside an execution directory that are NOT execution.
    ///
    /// <c>OdooConfigurationProvider</c> lives beside the Odoo runtime because it describes the Odoo
    /// schema, and describing a schema necessarily names the configuration types. It executes
    /// nothing, holds no tenant state and reads no stored configuration — a provider that did any
    /// of those would fail the D1 structural contract tests long before this guard.
    /// </summary>
    private static readonly string[] NonExecutionFilesInsideExecutionPaths =
    [
        "OdooConfigurationProvider.cs",
    ];

    private static List<string> ExecutionSourceFiles()
        => ExecutionSourcePaths
            .Select(p => Path.Combine(RepoRoot(), p))
            .SelectMany(p => Directory.Exists(p)
                ? Directory.EnumerateFiles(p, "*.cs", SearchOption.AllDirectories)
                : File.Exists(p) ? [p] : Array.Empty<string>())
            .Where(p => !NonExecutionFilesInsideExecutionPaths.Contains(Path.GetFileName(p)))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

    private static IEnumerable<string> EnumerateApiSource()
        => Directory.EnumerateFiles(
            Path.Combine(RepoRoot(), "src/OrqentraApi"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    /// <summary>
    /// Every type reachable through constructor parameters, transitively. Concrete implementations
    /// are followed as well as interfaces, so a dependency introduced two levels down is still seen.
    /// </summary>
    private static HashSet<Type> TransitiveConstructorDependencies(Type root)
    {
        var seen = new HashSet<Type>();
        var pending = new Stack<Type>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var current = pending.Pop();

            foreach (var parameter in current.GetConstructors().SelectMany(c => c.GetParameters()))
            {
                var type = parameter.ParameterType;
                if (!seen.Add(type)) continue;

                // Follow into the API's own types only; framework types cannot reach connector
                // configuration and walking them would explode the search.
                if (type.Assembly != typeof(IConnectorConfigurationRepository).Assembly) continue;

                pending.Push(type);

                // An interface's implementations are where a dependency would actually be declared.
                foreach (var implementation in type.Assembly.GetTypes()
                             .Where(t => t.IsClass && !t.IsAbstract && type.IsAssignableFrom(t)))
                {
                    if (seen.Add(implementation)) pending.Push(implementation);
                }
            }
        }

        return seen;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    /// <summary>
    /// Removes comments so the prose above — which names every forbidden identifier — is not
    /// mistaken for live code.
    /// </summary>
    private static string StripComments(string source)
    {
        var withoutBlock = System.Text.RegularExpressions.Regex.Replace(
            source, @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(
            withoutBlock, @"//.*?$", "", System.Text.RegularExpressions.RegexOptions.Multiline);
    }
}
