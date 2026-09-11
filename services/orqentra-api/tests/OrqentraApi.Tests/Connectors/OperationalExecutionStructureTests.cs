using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// STRUCTURAL GUARANTEES FOR THE GENERIC OPERATIONAL EXECUTION FOUNDATION.
///
/// The behavioural suite proves a blocked connector does not REACH the executor. These prove the
/// stronger properties: an executor has nothing to admit itself WITH, and no production consumer
/// other than the orchestrator can reach an executor at all.
///
/// THE SECOND GUARANTEE IS THE LOAD-BEARING ONE. Constructor composition alone is not sufficient
/// safety: if an Odoo service, an adapter, a controller or the scheduler could inject
/// <c>IConnectorOperationExecutor&lt;,,&gt;</c>, it could build a configuration itself and execute an
/// unadmitted connector directly, and the whole admission boundary would be decorative. The intended
/// production chain has exactly one shape:
///
///     caller -> IConnectorOperationOrchestrator&lt;,,&gt; -> generic eligibility
///            -> approved configuration -> source executor
///
/// and never:
///
///     caller -> source executor
/// </summary>
public sealed class OperationalExecutionStructureTests
{
    // ── Discovery of the types under guard ────────────────────────────────────

    private static IEnumerable<Type> OperationExecutors() =>
        typeof(ConnectorOperationOrchestrator<,,>).Assembly
            .GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface)
            .Where(t => t.GetInterfaces().Any(i =>
                i.IsGenericType &&
                i.GetGenericTypeDefinition() == typeof(IConnectorOperationExecutor<,,>)));

    /// <summary>
    /// THE PRODUCTION EXECUTOR INVENTORY, AS AN EXACT SET.
    ///
    /// The foundation slice asserted this set was EMPTY, which kept the purity sweeps below honest
    /// while they were vacuous. The discovery cutover made <c>OdooDiscoveryExecutor</c> the first
    /// real one, so the emptiness assertion became an exact-set assertion rather than being deleted:
    /// the sync and backfill cutovers must each land here deliberately, and cannot arrive by
    /// accident.
    ///
    /// It also re-establishes the anti-vacuity guarantee for everything below — those sweeps now
    /// iterate a non-empty set, so they are doing real work.
    /// </summary>
    [Fact]
    public void TheOnlyProductionOperationExecutor_IsDiscovery()
    {
        OperationExecutors().Select(t => t.Name).Should().BeEquivalentTo(
            new[] { "OdooDiscoveryExecutor" },
            "discovery is the only migrated operation. Sync and backfill still gate themselves " +
            "through IOdooExecutionConfigurationResolver.ResolveOperationalAsync, and each cutover " +
            "must update this inventory on purpose");
    }

    /// <summary>
    /// The purity sweep itself, written now so it is in place before the first executor exists
    /// rather than retrofitted after one ships.
    /// </summary>
    [Fact]
    public void NoOperationExecutor_CanResolveOrConstructItsOwnEligibility()
    {
        var offenders = new List<string>();

        foreach (var executor in OperationExecutors())
        {
            var dependencies = executor.GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType)
                .ToList();

            foreach (var forbidden in new[]
                     {
                         // carries GetOwnershipRowAsync AND TryMarkConfigurationVerifiedAsync
                         typeof(IConnectorConfigurationRepository),
                         // the engine being retired; holding it is the bypass
                         typeof(IOdooExecutionConfigurationResolver),
                     })
            {
                if (dependencies.Any(d => forbidden.IsAssignableFrom(d)))
                    offenders.Add($"{executor.Name} -> {forbidden.Name}");
            }

            foreach (var forbiddenOpenGeneric in new[]
                     {
                         // holding the gate means being able to NOT call it
                         typeof(IConnectorExecutionEligibilityService<>),
                         // holding a builder means minting a configuration nothing approved
                         typeof(IConnectorRuntimeConfigurationBuilder<>),
                     })
            {
                if (dependencies.Any(d => d.IsGenericType &&
                        d.GetGenericTypeDefinition() == forbiddenOpenGeneric))
                    offenders.Add($"{executor.Name} -> {forbiddenOpenGeneric.Name}");
            }

            // ApprovedExecutionFacts is minted only by the gate; a constructor that accepted one
            // would be claiming approval it did not receive.
            if (dependencies.Any(d => d == typeof(ApprovedExecutionFacts)))
                offenders.Add($"{executor.Name} -> ApprovedExecutionFacts");
        }

        offenders.Should().BeEmpty(string.Join(", ", offenders));
    }

    /// <summary>
    /// Source-text sweep, because a dependency guard alone cannot see a static call. An executor
    /// that mentioned the ownership read, the verification CAS or the verification candidate would
    /// be reaching for authority it must not have even if it obtained it some other way.
    /// </summary>
    [Fact]
    public void NoOperationExecutor_MentionsTheOwnershipReadTheCasOrTheCandidate()
    {
        var offenders = new List<string>();

        foreach (var executor in OperationExecutors())
        {
            var file = Directory
                .EnumerateFiles(Path.Combine(RepoRoot(), "src/OrqentraApi"),
                    executor.Name + ".cs", SearchOption.AllDirectories)
                .FirstOrDefault();
            if (file is null) continue;

            var code = StripComments(File.ReadAllText(file));

            foreach (var forbidden in new[]
                     {
                         "GetOwnershipRowAsync",
                         "ResolveOperationalAsync",
                         "ResolveDesiredAsync",
                         "TryMarkConfigurationVerifiedAsync",
                         "ConnectorVerificationCandidate",
                         "ConnectorOwnershipRow",
                         "ConnectorOwnershipState",
                         "ApprovedExecutionFacts",
                     })
            {
                if (code.Contains(forbidden, StringComparison.Ordinal))
                    offenders.Add($"{executor.Name} mentions {forbidden}");
            }
        }

        offenders.Should().BeEmpty(string.Join(", ", offenders));
    }

    // ── THE DIRECT-CONSUMER INVENTORY ─────────────────────────────────────────

    /// <summary>
    /// The files permitted to name <c>IConnectorOperationExecutor</c> in production.
    ///
    /// The orchestrator composes it; the contract file declares it. Nothing else. The composition
    /// root is deliberately NOT on this list — the open-generic registration names only the
    /// orchestrator pair, and when a source executor is registered later it will name its own
    /// concrete type there, which is a registration, not a consumption.
    /// </summary>
    private static readonly string[] PermittedExecutorReferences =
    [
        "IConnectorOperationExecutor.cs",     // the contract itself
        "ConnectorOperationOrchestrator.cs",  // the ONE permitted CONSUMER
        "OdooDiscoveryExecutor.cs",           // an implementation, declaring itself
        "OrqentraApiServiceRegistration.cs",  // composition root: NAMES the type, never invokes it
    ];

    [Fact]
    public void OnlyTheOrchestrator_ReferencesAnOperationExecutorInProduction()
    {
        var root = Path.Combine(RepoRoot(), "src/OrqentraApi");

        var referencing = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => StripComments(File.ReadAllText(f))
                .Contains("IConnectorOperationExecutor", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        // Anti-vacuity: the contract file always matches, so an empty result means the sweep is
        // broken (wrong root, renamed type) rather than that the rule holds.
        referencing.Should().Contain("IConnectorOperationExecutor.cs",
            "the sweep must actually be finding production source");

        referencing.Should().BeEquivalentTo(PermittedExecutorReferences,
            "an operation executor may be consumed in production ONLY by the orchestrator. A " +
            "source service, adapter, controller or the scheduler holding one could build a " +
            "configuration itself and execute an unadmitted connector, which would make the " +
            "admission boundary decorative");
    }

    /// <summary>
    /// Named-and-shamed form of the same rule. The inventory above is the general guard; this
    /// spells out the six types that would be the actual bypass, so a failure names the offender
    /// instead of a set difference.
    /// </summary>
    [Theory]
    [InlineData("OdooDiscoveryService.cs")]
    [InlineData("OdooConnectorService.cs")]
    [InlineData("OdooBackfillService.cs")]
    [InlineData("OdooSchedulerService.cs")]
    [InlineData("OdooConnectorAdapter.cs")]
    [InlineData("ConnectorExecutionController.cs")]
    public void ANamedProductionConsumer_NeverHoldsAnOperationExecutor(string fileName)
    {
        var file = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "src/OrqentraApi"), fileName,
                SearchOption.AllDirectories)
            .FirstOrDefault();

        // Anti-vacuity: a renamed or deleted consumer must fail loudly rather than pass silently.
        file.Should().NotBeNull("{0} must exist to be inspected", fileName);

        StripComments(File.ReadAllText(file!))
            .Should().NotContain("IConnectorOperationExecutor",
                "{0} must reach source execution through the orchestrator, never directly",
                fileName);
    }

    // ── ORCHESTRATOR PURITY ───────────────────────────────────────────────────

    [Fact]
    public void TheOrchestrator_OwnsOnlyEligibilityAndItsExecutor()
    {
        var dependencies = typeof(ConnectorOperationOrchestrator<,,>)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType.IsGenericType
                ? p.ParameterType.GetGenericTypeDefinition()
                : p.ParameterType)
            .ToList();

        dependencies.Should().BeEquivalentTo(new[]
        {
            typeof(IConnectorExecutionEligibilityService<>),
            typeof(IConnectorOperationExecutor<,,>),
        }, "the orchestrator owns exactly four things — eligibility, executor composition, source " +
           "identity verification and the blocked-versus-ran decision. Anything else it held " +
           "would be source responsibility leaking into the framework");
    }

    [Fact]
    public void TheOrchestrator_HoldsNoSourceVaultTransportPersistenceOrAuditDependency()
    {
        var code = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(),
            "src/OrqentraApi/Connectors/Framework/Execution/ConnectorOperationOrchestrator.cs")));

        foreach (var forbidden in new[]
                 {
                     "Odoo",                              // no source vocabulary, anywhere
                     "ISecretStore",                      // no Vault
                     "IHttpClientFactory",                // no transport
                     "IConnectorConfigurationRepository", // no second read, no CAS
                     "IConnectorRepository",              // no health writer
                     "IOdooSyncHistoryRepository",        // no history
                     "IOdooDiscoveryRepository",          // no snapshot persistence
                     "IConnectorTestConnectionAudit",     // no audit writer
                     "GetOwnershipRowAsync",
                     "TryMarkConfigurationVerifiedAsync",
                     "ConnectorVerificationCandidate",
                     "ConnectorRecord",                   // see the ConnectorRecord boundary rule
                 })
        {
            code.Should().NotContain(forbidden,
                "the generic orchestrator must not reference {0}", forbidden);
        }
    }

    /// <summary>
    /// <c>TRequest</c> and <c>TResult</c> must stay OPAQUE. A framework that inspected them would be
    /// acquiring source-specific vocabulary, and the whole reason one open generic can serve
    /// discovery, sync, backfill and every future connector is that it never looks inside either.
    /// </summary>
    [Fact]
    public void TheOrchestrator_NeverInspectsTheRequestOrTheResult()
    {
        var code = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(),
            "src/OrqentraApi/Connectors/Framework/Execution/ConnectorOperationOrchestrator.cs")));

        foreach (var forbidden in new[] { "request.", "result.", "is TRequest", "is TResult",
                                          "(TRequest)", "(TResult)", "typeof(TRequest)",
                                          "typeof(TResult)" })
        {
            code.Should().NotContain(forbidden,
                "the framework carries {0} through untouched", forbidden);
        }
    }

    // ── THE ConnectorRecord BOUNDARY ──────────────────────────────────────────

    /// <summary>
    /// <c>ConnectorRecord</c> MUST NOT CROSS THE GENERIC EXECUTION BOUNDARY.
    ///
    /// It carries broader persistence state than source execution needs — including
    /// <c>ues_mapping</c>, which holds the frozen legacy snapshot and is exactly what the reserved
    /// metadata guards forbid execution code from reading. Admitting it would create a second path
    /// from persistence state into source execution and would weaken what "already-approved typed
    /// runtime configuration" means. This also forbids smuggling it through a generic request or a
    /// run envelope.
    /// </summary>
    [Theory]
    [InlineData("IConnectorOperationExecutor.cs")]
    [InlineData("ConnectorOperationOrchestrator.cs")]
    [InlineData("ConnectorOperationalRun.cs")]
    [InlineData("OdooDiscoveryExecutor.cs")]
    public void NoConnectorRecord_CrossesTheGenericOperationalContracts(string fileName)
    {
        var file = Directory
            .EnumerateFiles(
                Path.Combine(RepoRoot(), "src/OrqentraApi"),
                fileName, SearchOption.AllDirectories)
            .FirstOrDefault();

        file.Should().NotBeNull("{0} must exist to be inspected", fileName);

        StripComments(File.ReadAllText(file!))
            .Should().NotContain("ConnectorRecord",
                "{0} must not admit connector persistence state into source execution", fileName);
    }

    /// <summary>
    /// The first production executor's dependency set, exactly. Discovery needs four things and
    /// nothing else; anything added here later must be a genuine source-runtime need, not a
    /// convenience that reopens the admission decision.
    /// </summary>
    [Fact]
    public void TheDiscoveryExecutor_HoldsOnlyItsFourSourceDependencies()
    {
        var dependencies = typeof(OdooDiscoveryExecutor)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType.IsGenericType
                ? p.ParameterType.GetGenericTypeDefinition()
                : p.ParameterType)
            .ToList();

        dependencies.Should().BeEquivalentTo(new[]
        {
            typeof(OrqentraApi.Secrets.ISecretStore),   // resolve the approved credential reference
            typeof(IOdooApiClientFactory),              // reach the source
            typeof(IOdooDiscoveryRepository),           // persist the snapshot it produced
            typeof(Microsoft.Extensions.Logging.ILogger<>),
        }, "the executor owns source execution and nothing about admission");
    }

    [Fact]
    public void TheExecutorContract_TakesExactlyContextConfigurationAndRequest()
    {
        var method = typeof(IConnectorOperationExecutor<,,>).GetMethod("ExecuteAsync");
        method.Should().NotBeNull();

        var parameters = method!.GetParameters();
        parameters.Should().HaveCount(4);
        parameters[0].ParameterType.Should().Be(typeof(OrqentraApi.Connectors.Framework.ConnectorExecutionContext));
        parameters[1].ParameterType.Name.Should().Be("TConfiguration",
            "the second parameter is the ALREADY-APPROVED typed runtime configuration");
        parameters[2].ParameterType.Name.Should().Be("TRequest");
        parameters[3].ParameterType.Should().Be(typeof(CancellationToken));
    }

    // ── THE RUN RESULT EXPOSES NO DECISION INPUTS ─────────────────────────────

    [Fact]
    public void TheRunResult_ExposesNoOwnershipStateFactsOrRow()
    {
        var propertyTypes = typeof(ConnectorOperationalRun<>)
            .GetProperties()
            .Select(p => p.PropertyType)
            .ToList();

        propertyTypes.Should().NotContain(typeof(ConnectorOwnershipState));
        propertyTypes.Should().NotContain(typeof(ConnectorOwnershipRow));
        propertyTypes.Should().NotContain(typeof(ApprovedExecutionFacts));

        var code = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(),
            "src/OrqentraApi/Connectors/Framework/Execution/ConnectorOperationalRun.cs")));

        foreach (var forbidden in new[]
                 {
                     "ConnectorOwnershipState", "ConnectorOwnershipRow", "ApprovedExecutionFacts",
                     "CredentialReference", "LegacySnapshot", "VerifiedConfigurationRevision",
                 })
        {
            code.Should().NotContain(forbidden,
                "the run result carries an OUTCOME, never the decision inputs — a consumer that " +
                "could see them could re-litigate a decision already made");
        }
    }

    /// <summary>
    /// A blocked run has NO executed epoch, and a default <c>0</c> would read as a real one. The
    /// revision is omitted entirely rather than defaulted, because no current invariant needs it:
    /// operational execution is start-time admission and writes no durable claim an epoch would
    /// fence.
    /// </summary>
    [Fact]
    public void TheRunResult_CarriesNoConfigurationRevision()
    {
        typeof(ConnectorOperationalRun<>)
            .GetProperties()
            .Select(p => p.Name)
            .Should().NotContain("ConfigurationRevision");
    }

    /// <summary>
    /// Only the framework may mint a run. A source that could construct an "executed" run for a
    /// connector the gate refused would be forging the admission decision.
    /// </summary>
    [Fact]
    public void ARunResult_CannotBeMintedFromOutsideTheFramework()
    {
        var type = typeof(ConnectorOperationalRun<>);

        type.GetConstructors()
            .Should().BeEmpty("the only constructor is private");

        foreach (var factory in new[] { "Executed", "Blocked", "NotFound" })
        {
            var method = type.GetMethod(factory,
                System.Reflection.BindingFlags.Static
                | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Public);

            method.Should().NotBeNull("{0} must exist", factory);
            method!.IsPublic.Should().BeFalse(
                "{0} must not be publicly callable — a run is minted by the framework alone",
                factory);
        }
    }

    // ── NO LIVE CONSUMER ──────────────────────────────────────────────────────

    /// <summary>
    /// THE LIVE-MIGRATION LEDGER, AS AN EXACT SET.
    ///
    /// The foundation slice asserted NOTHING in production named the orchestrator. Discovery is now
    /// migrated, so this became a ledger of exactly which consumers have moved rather than a
    /// blanket prohibition. A sync or backfill cutover that forgot to update this list would fail
    /// here, which is the point: the inventory advances on purpose or not at all.
    /// </summary>
    [Fact]
    public void OnlyMigratedConsumers_ResolveTheOperationalOrchestrator()
    {
        var root = Path.Combine(RepoRoot(), "src/OrqentraApi");

        var referencing = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => StripComments(File.ReadAllText(f))
                .Contains("IConnectorOperationOrchestrator", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        referencing.Should().BeEquivalentTo(new[]
        {
            "ConnectorOperationOrchestrator.cs",   // contract + implementation
            "OrqentraApiServiceRegistration.cs",   // composition root
            "OdooDiscoveryService.cs",             // MIGRATED: the discovery cutover
        },
        "discovery is the only migrated operational consumer. Sync and backfill still gate " +
        "themselves through IOdooExecutionConfigurationResolver.ResolveOperationalAsync");
    }

    /// <summary>
    /// DISCOVERY IS MIGRATED, POSITIVELY ASSERTED.
    ///
    /// Not merely "it stopped using the old resolver" — it must actively hold the generic
    /// orchestrator, so a cutover that deleted the old dependency without wiring the new one would
    /// fail here rather than silently executing nothing.
    /// </summary>
    [Fact]
    public void Discovery_IsMigratedToTheOperationalOrchestrator()
    {
        var code = ProductionSource("OdooDiscoveryService.cs");

        code.Should().Contain("IConnectorOperationOrchestrator",
            "discovery executes through the generic operational admission boundary");
        code.Should().NotContain("IOdooExecutionConfigurationResolver",
            "discovery must no longer own an eligibility decision of its own");
        code.Should().NotContain("IConnectorOperationExecutor",
            "the facade invokes the ORCHESTRATOR; holding the executor would be the bypass");
    }

    /// <summary>
    /// The unmigrated half of the ledger. The sync and backfill cutovers must each flip their own
    /// row here deliberately — this test failing is how a half-finished cutover announces itself.
    /// </summary>
    [Theory]
    [InlineData("OdooConnectorService.cs")]
    [InlineData("OdooBackfillService.cs")]
    public void SyncAndBackfill_StillGateThroughTheOldResolver(string fileName)
    {
        var code = ProductionSource(fileName);

        code.Should().Contain("IOdooExecutionConfigurationResolver",
            "{0} must remain on the live resolver until its own cutover slice", fileName);
        code.Should().NotContain("IConnectorOperationOrchestrator",
            "{0} must not consume the new boundary yet", fileName);
    }

    /// <summary>
    /// The scheduler is untouched by this slice: it reaches sync through the shared SyncNowAsync
    /// method and must never grow an execution path of its own.
    /// </summary>
    [Fact]
    public void TheScheduler_HoldsNoOperationalExecutionDependency()
    {
        var code = ProductionSource("OdooSchedulerService.cs");

        code.Should().NotContain("IConnectorOperationOrchestrator");
        code.Should().NotContain("IConnectorOperationExecutor");
        code.Should().NotContain("IOdooExecutionConfigurationResolver");
    }

    /// <summary>
    /// The old engine's operational entry point, by exact production caller set. It is NOT deleted
    /// in this slice — two callers remain — and the count shrinking is what proves the cutover
    /// actually moved discovery off it.
    /// </summary>
    [Fact]
    public void TheOldOperationalResolver_HasExactlyTwoRemainingCallers()
    {
        var root = Path.Combine(RepoRoot(), "src/OrqentraApi");

        // A caller of the OLD engine both HOLDS IOdooExecutionConfigurationResolver and invokes its
        // operational entry point. Matching the method name alone would also catch the generic
        // eligibility service, whose method is deliberately named identically — the two engines
        // answer the same question, which is the whole reason one can replace the other.
        var callers = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetFileName(f), Code: StripComments(File.ReadAllText(f))))
            .Where(f => f.Code.Contains(".ResolveOperationalAsync(", StringComparison.Ordinal)
                     && f.Code.Contains("IOdooExecutionConfigurationResolver", StringComparison.Ordinal))
            .Select(f => f.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        callers.Should().BeEquivalentTo(new[]
        {
            "OdooConnectorService.cs",   // sync — not yet migrated
            "OdooBackfillService.cs",    // backfill — not yet migrated
        },
        "discovery no longer calls the old operational resolver. ResolveOperationalAsync is NOT " +
        "retired in this slice: it still serves sync and backfill");
    }

    private static string ProductionSource(string fileName)
    {
        var file = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "src/OrqentraApi"), fileName,
                SearchOption.AllDirectories)
            .FirstOrDefault();

        // Anti-vacuity: a renamed or deleted file must fail loudly rather than pass silently.
        file.Should().NotBeNull("{0} must exist to be inspected", fileName);
        return StripComments(File.ReadAllText(file!));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Same shape as the neighbouring guards. These tests are about what code DEPENDS ON; a file
    /// explaining why it must not do something would otherwise indict itself.
    /// </summary>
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
