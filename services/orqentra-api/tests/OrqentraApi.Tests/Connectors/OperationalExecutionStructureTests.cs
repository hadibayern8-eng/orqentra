using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Framework.Dispatch;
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
    /// THE PRODUCTION EXECUTOR INVENTORY, AS AN EXACT SET — AND IT IS NOW COMPLETE.
    ///
    /// The foundation slice asserted this set was EMPTY; each cutover then added exactly one executor
    /// on purpose. Discovery, sync and backfill are the three ordinary Odoo operations and all three are
    /// migrated, so a fourth executor here means a new operation or a new connector — which must land
    /// deliberately rather than by accident.
    /// </summary>
    [Fact]
    public void TheProductionOperationExecutors_AreOdooDiscoverySyncBackfill_AndBusinessCentralDiscoveryAndSync()
    {
        OperationExecutors().Select(t => t.Name).Should().BeEquivalentTo(
            new[]
            {
                "OdooDiscoveryExecutor", "OdooSyncExecutor", "OdooBackfillExecutor",
                // Business Central S4: the first executor for a second connector.
                "BusinessCentralDiscoveryExecutor",
                // Business Central S5: manual incremental sync.
                "BusinessCentralSyncExecutor",
            },
            "Odoo's three ordinary operations and Business Central discovery and sync; any further " +
            "executor must be added to this inventory on purpose");
    }

    /// <summary>
    /// TWO EXECUTORS MAKE THE PURITY SWEEPS BELOW NON-VACUOUS FOR A SECOND TYPE.
    ///
    /// With one executor a sweep could pass because that single file happened to be clean. Sync is a
    /// far larger surface than discovery — it reads a credential, authenticates, writes history, writes
    /// a runtime hint and writes health — so it is the real test of whether the boundary holds for an
    /// executor that genuinely does a lot.
    /// </summary>
    [Fact]
    public void TheExecutorInventory_IsNotASingleton()
    {
        OperationExecutors().Should().HaveCountGreaterThan(1,
            "the purity sweeps must iterate more than one implementation to be meaningful");
    }

    /// <summary>
    /// NO CONNECTORRECORD CROSSES AN EXECUTOR'S BOUNDARY, IN ANY DIRECTION.
    ///
    /// Not a constructor rule but a SHAPE rule: neither a constructor parameter, nor
    /// <c>ExecuteAsync</c>'s parameters, nor anything it returns may be a <c>ConnectorRecord</c>. The
    /// executor is handed an already-approved configuration projection precisely so persistence state
    /// stops travelling into source execution; a record parameter would re-open that door without
    /// naming any forbidden interface.
    /// </summary>
    [Fact]
    public void NoOperationExecutor_TouchesAConnectorRecordOnItsBoundary()
    {
        var executors = OperationExecutors().ToList();
        executors.Should().NotBeEmpty("an empty inventory would make this vacuous");

        var offenders = new List<string>();

        foreach (var executor in executors)
        {
            foreach (var parameter in executor.GetConstructors().SelectMany(c => c.GetParameters()))
            {
                if (parameter.ParameterType == typeof(ConnectorRecord))
                    offenders.Add($"{executor.Name} ctor takes ConnectorRecord");
            }

            foreach (var method in executor.GetMethods()
                         .Where(m => m.Name == "ExecuteAsync"))
            {
                foreach (var parameter in method.GetParameters())
                {
                    if (parameter.ParameterType == typeof(ConnectorRecord))
                        offenders.Add($"{executor.Name}.ExecuteAsync takes ConnectorRecord");
                }

                if (method.ReturnType.IsGenericType &&
                    method.ReturnType.GetGenericArguments().Contains(typeof(ConnectorRecord)))
                {
                    offenders.Add($"{executor.Name}.ExecuteAsync returns ConnectorRecord");
                }
            }
        }

        offenders.Should().BeEmpty(
            "an executor receives an APPROVED configuration projection, never the persistence row: " +
            string.Join(", ", offenders));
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
                         // ADDED BY THE SYNC CUTOVER, AND FOUND BY A PROBE THAT PASSED WHEN IT SHOULD
                         // NOT HAVE. Nothing forbade an executor from taking the connector repository,
                         // so smuggling one in broke no test. It is the second path into persistence
                         // state the generic boundary exists to close: a ConnectorRecord carries
                         // ues_mapping — including the frozen legacy snapshot — plus credential_ref and
                         // every configuration column, and the repository additionally offers the
                         // whole-row UpdateAsync that the health correction removed from execution and
                         // the connector-discovery reads an executor must never perform.
                         typeof(IConnectorRepository),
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
        "OdooSyncExecutor.cs",                // an implementation, declaring itself
        "OdooBackfillExecutor.cs",            // an implementation, declaring itself
        "BusinessCentralDiscoveryExecutor.cs", // an implementation, declaring itself (S4)
        "BusinessCentralSyncExecutor.cs",      // an implementation, declaring itself (S5)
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
    [InlineData("BusinessCentralConnectorAdapter.cs")]
    [InlineData("BusinessCentralDiscoveryReadProvider.cs")]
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

        // Runtime Event-Type H1b added exactly ONE generic framework collaborator: the event-type coverage
        // admission, consulted once per emitting run between plan freeze and execution. It is source-neutral and
        // holds only the generic health writer — still no source, Vault, transport, persistence or audit dependency.
        dependencies.Should().BeEquivalentTo(new[]
        {
            typeof(IConnectorExecutionEligibilityService<>),
            typeof(IConnectorOperationExecutor<,,>),
            typeof(OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorEventTypeCoverageAdmission),
        }, "the orchestrator owns exactly five things — eligibility, executor composition, source " +
           "identity verification, run-admission coverage (H1b) and the blocked-versus-ran decision. Anything " +
           "else it held would be source responsibility leaking into the framework");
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
    [InlineData("OdooSyncExecutor.cs")]
    [InlineData("OdooBackfillExecutor.cs")]
    [InlineData("BusinessCentralDiscoveryExecutor.cs")]
    // The backfill TRequest: a frozen plan must not become a way to smuggle the row across.
    [InlineData("OdooBackfillExecution.cs")]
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
            // Item 11, O2b: the transport bounds the catalogue walk runs under. An optional VALUE — not a
            // service, not a repository, not a policy — carrying the operation budget and the per-call
            // deadlines. It is injected so a test can use millisecond values, never so anything can be
            // configured: nothing binds it from appsettings, a tenant or a connector row.
            typeof(OrqentraApi.Connectors.Odoo.Outbound.OdooHttpDeadlines),
        }, "the executor owns source execution and nothing about admission");
    }

    /// <summary>
    /// The backfill executor's dependency set, exactly. The discovery repository
    /// stayed in <c>OdooBackfillService</c>, which freezes the target-model plan ONCE before the audit.
    /// An executor able to read discovery could re-resolve a DIFFERENT plan after the audit had already
    /// recorded one — the audit/execution disagreement the frozen plan exists to prevent.
    /// </summary>
    [Fact]
    public void TheBackfillExecutor_HoldsOnlyItsSourceDependencies()
    {
        var dependencies = typeof(OdooBackfillExecutor)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Select(p => p.ParameterType.IsGenericType
                ? p.ParameterType.GetGenericTypeDefinition()
                : p.ParameterType)
            .ToList();

        dependencies.Should().BeEquivalentTo(new[]
        {
            typeof(OrqentraApi.Secrets.ISecretStore),                   // the approved credential
            typeof(IOdooApiClientFactory),                              // reach the source
            typeof(IOdooSyncHistoryRepository),                         // dedup claim/mark + the reset clear
            typeof(OrqentraApi.Events.IEventRepository),                // the ClickHouse existence check
            // Item 11, O3b: the ingest boundary is now ONE framework dependency, not a transport kit.
            // IHttpClientFactory and IConfiguration are GONE from this set, and that absence is the
            // guarantee: an executor that holds no HTTP client and no configuration cannot resolve its own
            // ingest address or open its own connection, so the destination, the deadline, the exact-202
            // rule and the zero-body-read discipline can only come from the shared dispatcher.
            typeof(IConnectorRawEventDispatcher),                       // the ingest boundary
            typeof(Microsoft.Extensions.Logging.ILogger<>),
            // Item 11, O1b: the paged read's time budget and ceilings. Both optional, both source-execution
            // concerns — the system clock and the approved limits in production — never admission or planning.
            typeof(TimeProvider),
            typeof(OdooScanLimits),
            // Item 11, O2b/O3b: OdooHttpDeadlines is GONE too. Its only use here was the per-dispatch ingest
            // bound, which the dispatcher now owns; every SOURCE read is bounded by the api client this
            // executor resolves through IOdooApiClientFactory, not by a deadline it holds itself.
            //
            // Item 11, O2c: OdooResponseLimits was removed for the same shape of reason — its only use was
            // the byte cap bounding a response body backfill no longer reads at all.
        }, "the executor owns source execution and nothing about admission or planning");
    }

    /// <summary>
    /// BACKFILL WRITES NO CONNECTOR HEALTH, NO SYNC-RUN HISTORY, AND NEVER RE-READS DISCOVERY.
    ///
    /// Health: a historical replay contacts Odoo, but recording a reachability observation from it would
    /// let recovery work move a connector's LIVE health. History: backfill is not a sync run, and
    /// inventing run rows would bury real sync history under recovery operations. Discovery: the plan
    /// arrives frozen, so a second snapshot read here could only ever DISAGREE with what was audited.
    /// </summary>
    [Fact]
    public void TheBackfillExecutor_WritesNoHealthNoRunHistory_AndNeverReReadsDiscovery()
    {
        var code = ProductionSource("OdooBackfillExecutor.cs");

        code.Should().Contain(".ClearSyncStateForModelsAsync(",
            "anti-vacuity: the reset mutation must live HERE, behind the gate");

        foreach (var forbidden in new[]
                 {
                     "IConnectorHealthWriter",
                     "StartRunAsync",
                     "FinishRunAsync",
                     "IOdooDiscoveryRepository",
                     "GetLatestSnapshotAsync",
                 })
        {
            code.Should().NotContain(forbidden,
                "OdooBackfillExecutor must not reference {0}", forbidden);
        }
    }

    [Fact]
    public void TheExecutorContract_TakesExactlyContextConfigurationRequestAndTheRunsFence()
    {
        var method = typeof(IConnectorOperationExecutor<,,>).GetMethod("ExecuteAsync");
        method.Should().NotBeNull();

        var parameters = method!.GetParameters();
        parameters.Should().HaveCount(5);
        parameters[0].ParameterType.Should().Be(typeof(OrqentraApi.Connectors.Framework.ConnectorExecutionContext));
        parameters[1].ParameterType.Name.Should().Be("TConfiguration",
            "the second parameter is the ALREADY-APPROVED typed runtime configuration");
        parameters[2].ParameterType.Name.Should().Be("TRequest");
        // Runtime Event-Type H1c-F3: the run's frozen fence - required, never optional, never defaulted.
        parameters[3].ParameterType.Should().Be(typeof(OrqentraApi.Connectors.Framework.EventTypeFence.ConnectorEventTypeFence));
        parameters[3].HasDefaultValue.Should().BeFalse();
        parameters[4].ParameterType.Should().Be(typeof(CancellationToken));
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
            "OdooConnectorService.cs",             // MIGRATED: the sync cutover
            "OdooBackfillService.cs",              // MIGRATED: the backfill cutover
            "BusinessCentralConnectorAdapter.cs",  // BUSINESS CENTRAL S4: discovery, born on the boundary
        },
        "Odoo's discovery, sync and backfill are migrated operational consumers, and Business " +
        "Central discovery arrived already on the boundary. The scheduler holds NO orchestrator at " +
        "all: it reaches sync only through the shared funnel");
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
    /// BACKFILL IS MIGRATED, POSITIVELY ASSERTED — the last ordinary operation to move.
    ///
    /// It must actively HOLD the orchestrator, and it must hold nothing it could act without the gate
    /// with: no resolver, no executor, no connector repository (the redundant record read is gone), no
    /// Vault, no source client, no ingest transport, and no health or sync-run writer.
    /// </summary>
    [Fact]
    public void Backfill_IsMigratedToTheOperationalOrchestrator()
    {
        var code = ProductionSource("OdooBackfillService.cs");

        code.Should().Contain("IConnectorOperationOrchestrator",
            "backfill executes through the generic operational admission boundary");

        foreach (var forbidden in new[]
                 {
                     "IOdooExecutionConfigurationResolver",
                     ".ResolveOperationalAsync(",
                     "IConnectorOperationExecutor",
                     "ClearSyncStateForModelsAsync",
                     "IConnectorRepository",
                     "ConnectorRecord",
                     "FindAsync",
                     "RequireAsync",
                     "ISecretStore",
                     "IOdooApiClientFactory",
                     "IHttpClientFactory",
                     "IConnectorHealthWriter",
                     "StartRunAsync",
                     "FinishRunAsync",
                 })
        {
            code.Should().NotContain(forbidden,
                "OdooBackfillService must not reference {0}", forbidden);
        }
    }

    /// <summary>
    /// THE AUDIT RECORDS THE REQUEST, SO IT MUST BE WRITTEN BEFORE THE GATE DECIDES.
    ///
    /// <c>backfill_started</c> records the privileged action a ConnectorManage holder ASKED FOR. Written
    /// after eligibility, every refused privileged request would vanish from the trail. Exactly one
    /// audit call and exactly one orchestrator call, in that order — so no branch can reach the gate
    /// without the trail, and no retry loop can exist.
    ///
    /// Behavioural ordering is proven separately against real PostgreSQL; this pins the shape so a
    /// refactor cannot quietly reorder it.
    /// </summary>
    [Fact]
    public void TheBackfillAudit_IsWrittenBeforeTheOrchestratorIsInvoked()
    {
        var code = ProductionSource("OdooBackfillService.cs");

        var audit = code.IndexOf("await WriteAuditLogAsync(", StringComparison.Ordinal);
        var gate = code.IndexOf("await backfill.RunAsync(", StringComparison.Ordinal);

        audit.Should().BeGreaterThan(0, "anti-vacuity: the audit call must exist");
        gate.Should().BeGreaterThan(0, "anti-vacuity: the orchestrator call must exist");
        audit.Should().BeLessThan(gate,
            "the requested-action audit precedes eligibility, never follows it");

        Regex.Matches(code, @"await WriteAuditLogAsync\(").Should().HaveCount(1);
        Regex.Matches(code, @"\.RunAsync\(").Should().HaveCount(1);
    }

    /// <summary>
    /// reset_sync_state CANNOT BYPASS THE GATE — STRUCTURALLY, NOT BY BRANCH DISCIPLINE.
    ///
    /// The durable dedup clear used to be called from the service BEFORE the only eligibility check
    /// existed, which is exactly how an unverified or recovery-blocked connector could have its dedup
    /// state deleted. Its only production CALLER is now the executor, which nothing reaches except
    /// through the orchestrator. A declaration (the contract and its implementation) is not a call:
    /// callers are matched by the member-access token.
    /// </summary>
    [Fact]
    public void TheResetMutation_IsCalledOnlyFromBehindTheGate()
    {
        var root = Path.Combine(RepoRoot(), "src/OrqentraApi");

        var callers = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => StripComments(File.ReadAllText(f))
                .Contains(".ClearSyncStateForModelsAsync(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        callers.Should().BeEquivalentTo(new[] { "OdooBackfillExecutor.cs" },
            "the durable dedup clear may be invoked only by the backfill executor, which is reachable " +
            "only after the generic operational gate admits the connector");
    }

    /// <summary>
    /// SYNC IS MIGRATED, POSITIVELY ASSERTED — and the distinction this guard has to make is subtle.
    ///
    /// <c>OdooConnectorService</c> still HOLDS <c>IOdooExecutionConfigurationResolver</c>, and that is
    /// correct: legacy test-connection calls <c>ResolveDesiredAsync</c>, which asks a different question
    /// from operational eligibility. So "the file names the resolver type" cannot be the test — it would
    /// report a migrated sync as unmigrated forever. What must be gone is the OPERATIONAL CALL, which
    /// <see cref="TheOldOperationalResolver_IsRetired_WithNoCallerAndNoDeclaration"/> asserts by call token.
    /// </summary>
    [Fact]
    public void Sync_IsMigratedToTheOperationalOrchestrator()
    {
        var code = ProductionSource("OdooConnectorService.cs");

        code.Should().Contain("IConnectorOperationOrchestrator",
            "sync executes through the generic operational admission boundary");
        code.Should().NotContain(".ResolveOperationalAsync(",
            "sync must no longer own an operational eligibility decision of its own");
        code.Should().Contain(".ResolveDesiredAsync(",
            "legacy test-connection legitimately keeps the DESIRED resolver — a connector whose " +
            "configuration changed after activation is operationally blocked, and a test is the way " +
            "out of that state, so this dependency is not leftover sync wiring");
        code.Should().NotContain("IConnectorOperationExecutor",
            "the funnel invokes the ORCHESTRATOR; holding the executor would be the bypass");
    }

    /// <summary>
    /// THE SCHEDULER RESOLVES IDENTITY AND CALLS THE SHARED FUNNEL. NOTHING ELSE.
    ///
    /// It must never grow an execution path of its own, and — since B-3 — it must not reach Vault
    /// either. The pre-execution credential check it used to perform read a secret for every
    /// enumerated connector on every tick BEFORE anything decided the connector was eligible, which
    /// inverted the ordering the platform enforces everywhere else. Vault now happens only after the
    /// generic gate admits the run and the overlap lock is held.
    /// </summary>
    [Fact]
    public void TheScheduler_HoldsNoOperationalExecutionDependencyAndNoVaultAccess()
    {
        var code = ProductionSource("OdooSchedulerService.cs");

        code.Should().NotContain("IConnectorOperationOrchestrator");
        code.Should().NotContain("IConnectorOperationExecutor");
        code.Should().NotContain("IOdooExecutionConfigurationResolver");
        code.Should().NotContain("IConnectorExecutionEligibilityService");

        // B-3: no credential resolution, no secret store, no Vault call of any kind.
        code.Should().NotContain("ISecretStore",
            "a scheduler that can read a secret can read one for a connector nobody admitted");
        code.Should().NotContain("CredentialReferenceResolver");
        code.Should().NotContain("HasSecretAsync");
        code.Should().NotContain("GetSecretAsync");

        // And it mints the trigger rather than spelling one.
        code.Should().Contain("ConnectorSyncTrigger.Scheduled",
            "the scheduler is the ONLY producer of a Scheduled trigger");
        code.Should().Contain("ConnectorRequestProvenance.System",
            "scheduled execution is genuinely non-HTTP and must record that truthfully");
    }

    /// <summary>
    /// THE OLD ENGINE'S OPERATIONAL ENTRY POINT IS RETIRED — NO CALLER, AND NO DECLARATION.
    ///
    /// Two halves, because either alone is weaker. The caller sweep proves nothing in production asks
    /// the old engine "may this run". The reflection half proves the question can no longer even be
    /// ASKED: an unused method answering the platform's most load-bearing question is precisely what a
    /// future author reaches for when the gate looks like a detour, so it is gone rather than idle.
    ///
    /// MATCHING IS STILL BY CALL TOKEN ON RESOLVER HOLDERS. The generic eligibility service's method is
    /// deliberately named identically, so a bare name search would be vacuous or wrong; restricting to
    /// files that hold the OLD resolver type makes the sweep precise.
    ///
    /// The two surviving methods are pinned as PRESENT: legacy test-connection and first activation
    /// still need them, and retiring the whole type would have been the wrong change.
    /// </summary>
    [Fact]
    public void TheOldOperationalResolver_IsRetired_WithNoCallerAndNoDeclaration()
    {
        var root = Path.Combine(RepoRoot(), "src/OrqentraApi");

        var holders = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetFileName(f), Code: StripComments(File.ReadAllText(f))))
            .Where(f => f.Code.Contains("IOdooExecutionConfigurationResolver", StringComparison.Ordinal))
            .ToList();

        holders.Should().NotBeEmpty(
            "anti-vacuity: the resolver and its legacy consumers must still exist to be inspected");

        holders
            .Where(f => f.Code.Contains(".ResolveOperationalAsync(", StringComparison.Ordinal))
            .Select(f => f.Name)
            .Should().BeEmpty(
                "discovery, sync and backfill are all migrated; nothing may call the old engine's " +
                "operational entry point");

        foreach (var type in new[]
                 {
                     typeof(IOdooExecutionConfigurationResolver),
                     typeof(OdooExecutionConfigurationResolver),
                 })
        {
            var names = type.GetMethods().Select(m => m.Name).ToList();

            names.Should().NotContain("ResolveOperationalAsync",
                "{0} must no longer declare the retired operational entry point", type.Name);
            names.Should().Contain("ResolveDesiredAsync",
                "{0} still serves legacy test-connection", type.Name);
            names.Should().Contain("ResolveCandidateForActivationAsync",
                "{0} still serves legacy first activation", type.Name);
        }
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
