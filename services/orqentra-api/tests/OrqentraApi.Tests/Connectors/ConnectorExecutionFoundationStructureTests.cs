using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// STRUCTURAL GUARANTEES FOR THE EXECUTION-ELIGIBILITY FOUNDATION.
///
/// The behavioural suite proves a hostile builder is not INVOKED when blocked. These prove the
/// stronger property: a builder has nothing to bypass the invariant WITH, and could not perform a
/// second ownership read even if it wanted to. That is what makes central enforcement structural
/// rather than conventional.
/// </summary>
public sealed class ConnectorExecutionFoundationStructureTests
{
    /// <summary>Types a pure runtime-configuration builder must never depend on.</summary>
    private static readonly Type[] ForbiddenBuilderDependencies =
    [
        typeof(IConnectorConfigurationRepository),   // a second ownership read
        typeof(IConnectorRepository),
        typeof(ISecretStore),                        // eligibility must never resolve a secret
        typeof(IOdooExecutionConfigurationResolver), // itself performs an ownership read
    ];

    private static IEnumerable<Type> RuntimeBuilders() =>
        typeof(OdooRuntimeConfigurationBuilder).Assembly
            .GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface)
            .Where(t => t.GetInterfaces().Any(i =>
                i.IsGenericType &&
                i.GetGenericTypeDefinition() == typeof(IConnectorRuntimeConfigurationBuilder<>)));

    [Fact]
    public void TheGuardFindsAtLeastOneRuntimeBuilder()
    {
        // Anti-vacuity: every assertion below iterates this set, and an empty set would pass them
        // all while proving nothing.
        RuntimeBuilders().Should().NotBeEmpty();
    }

    [Fact]
    public void NoRuntimeBuilder_TakesADatabaseSecretStoreOrTheLiveOdooResolver()
    {
        var offenders = new List<string>();

        foreach (var builder in RuntimeBuilders())
        {
            var dependencies = builder.GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType)
                .ToList();

            foreach (var forbidden in ForbiddenBuilderDependencies)
            {
                if (dependencies.Any(d => forbidden.IsAssignableFrom(d)))
                    offenders.Add($"{builder.Name} -> {forbidden.Name}");
            }
        }

        offenders.Should().BeEmpty(
            "a runtime-configuration builder projects already-approved facts and must be incapable " +
            "of a second ownership read, a Vault call, or re-entering the live resolver: {0}",
            string.Join(", ", offenders));
    }

    [Fact]
    public void NoRuntimeBuilder_MentionsTheOwnershipRowRead()
    {
        // Belt and braces over the source: a builder could in principle reach a repository through
        // a service locator rather than a constructor parameter.
        var root = RepoRoot();
        var offenders = new List<string>();

        foreach (var builder in RuntimeBuilders())
        {
            var file = Directory
                .EnumerateFiles(Path.Combine(root, "src/OrqentraApi"), $"{builder.Name}.cs",
                    SearchOption.AllDirectories)
                .FirstOrDefault();

            file.Should().NotBeNull("{0} must have a source file to inspect", builder.Name);

            var source = File.ReadAllText(file!);
            foreach (var forbidden in new[]
                     { "GetOwnershipRowAsync", "ISecretStore", "IConnectorConfigurationRepository" })
            {
                if (source.Contains(forbidden, StringComparison.Ordinal))
                    offenders.Add($"{builder.Name} mentions {forbidden}");
            }
        }

        offenders.Should().BeEmpty(string.Join(", ", offenders));
    }

    [Fact]
    public void TheSharedOdooProjection_IsPureAndHoldsNoState()
    {
        // The live resolver and the new builder share this one projection, so a dependency creeping
        // into it would reach both at once.
        var type = typeof(OdooConnectorAdapter).Assembly
            .GetType("OrqentraApi.Connectors.Odoo.OdooRuntimeConfigurationProjection");

        type.Should().NotBeNull("the shared projection must exist");
        type!.IsAbstract.Should().BeTrue("a pure helper is static");
        type.IsSealed.Should().BeTrue();
        type.GetConstructors().Should().BeEmpty("nothing can be injected into it");
        type.GetFields(BindingFlags.Instance | BindingFlags.Static |
                       BindingFlags.Public | BindingFlags.NonPublic)
            .Should().BeEmpty("no mutable or cached state");
    }

    // ── THE GATE IS ENCAPSULATED, NOT MERELY CORRECT ──────────────────────────

    /// <summary>
    /// THE ARCHITECTURAL CORRECTION, PINNED.
    ///
    /// An earlier shape passed the builder INTO each Resolve call. The invariant was still enforced,
    /// but a source execution service had to hold the builder in order to call the gate — and
    /// anything holding a builder can call <c>Build</c> on it directly and skip the invariant
    /// entirely. Correctness that depends on a caller choosing the longer route is a convention
    /// again, which is the exact failure this whole abstraction exists to remove.
    ///
    /// So: no Resolve method may take a builder, and the concrete service must obtain one through
    /// construction instead.
    /// </summary>
    [Fact]
    public void NoResolveMethod_TakesABuilder_AndTheServiceComposesOneInstead()
    {
        var resolves = typeof(IConnectorExecutionEligibilityService<>)
            .GetMethods()
            .Where(m => m.Name.StartsWith("Resolve", StringComparison.Ordinal))
            .ToList();

        // Anti-vacuity: a rename would leave an empty set that satisfies every assertion below.
        resolves.Select(m => m.Name).Should().BeEquivalentTo(
            ["ResolveOperationalAsync", "ResolveDesiredForVerificationAsync"],
            "both intents must exist as distinct methods — a bool would put the eligibility " +
            "decision back in the caller's hands");

        foreach (var resolve in resolves)
        {
            resolve.GetParameters().Should().NotContain(p => IsRuntimeBuilder(p.ParameterType),
                "{0} must not accept a builder: a caller able to supply one is a caller able to " +
                "invoke it directly and bypass the platform invariant", resolve.Name);

            resolve.IsGenericMethod.Should().BeFalse(
                "{0} is closed over the service's own TConfiguration; a method-level type parameter " +
                "would exist only to carry a caller-supplied builder", resolve.Name);
        }

        typeof(ConnectorExecutionEligibilityService<>)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Should().Contain(p => IsRuntimeBuilder(p.ParameterType),
                "the gate must OWN its builder through construction — that is what leaves a " +
                "consumer nothing to call but the gate itself");
    }

    /// <summary>
    /// The intended runtime entry point is the eligibility service and nothing else. These two types
    /// are framework-internal collaborators: a consumer that names either has either bypassed the
    /// gate or is about to be able to.
    ///
    /// This is an INVENTORY, like the CAS guard below. When a consumer is legitimately switched onto
    /// the generic path it will inject <c>IConnectorExecutionEligibilityService&lt;T&gt;</c> only,
    /// and this list will not need to change; if it ever does need to change, that is precisely the
    /// review conversation worth having.
    /// </summary>
    [Fact]
    public void OnlyTheFrameworkAndItsOwnBuilders_NameTheBuilderContractOrApprovedFacts()
    {
        var srcRoot = Path.Combine(RepoRoot(), "src/OrqentraApi");

        var referencing = Directory
            .EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("IConnectorRuntimeConfigurationBuilder", StringComparison.Ordinal)
                    || text.Contains("ApprovedExecutionFacts", StringComparison.Ordinal);
            })
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        referencing.Should().BeEquivalentTo(
            [
                // the facts themselves
                "ApprovedExecutionFacts.cs",
                // the gate that mints them and invokes the builder
                "ConnectorExecutionEligibilityService.cs",
                // the contract
                "IConnectorRuntimeConfigurationBuilder.cs",
                // the source implementations — one per registered closed generic pair
                "OdooRuntimeConfigurationBuilder.cs",
                "BusinessCentralRuntimeConfigurationBuilder.cs",
                // composition root: where the closed generic pair is wired
                "OrqentraApiServiceRegistration.cs",
            ],
            "a builder and its approved facts must stay reachable only from the framework, its " +
            "source implementations and the composition root");
    }

    /// <summary>
    /// NO CONSUMER SWITCH IN THIS SLICE, PROVEN RATHER THAN ASSERTED.
    ///
    /// The live Odoo execution services must still resolve through IOdooExecutionConfigurationResolver
    /// and must touch neither the generic gate nor — especially — a builder. The second half is the
    /// load-bearing one: injecting the gate later is the intended migration, injecting a builder never
    /// is.
    /// </summary>
    [Theory]
    [InlineData("OdooConnectorService.cs")]
    [InlineData("OdooDiscoveryService.cs")]
    [InlineData("OdooBackfillService.cs")]
    [InlineData("OdooSchedulerService.cs")]
    public void ALiveExecutionConsumer_ReferencesNeitherTheGenericGateNorABuilder(string fileName)
    {
        var file = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "src/OrqentraApi"), fileName,
                SearchOption.AllDirectories)
            .FirstOrDefault();

        // Anti-vacuity: a renamed or deleted consumer must fail loudly rather than pass silently.
        file.Should().NotBeNull("{0} must exist to be inspected", fileName);

        var source = File.ReadAllText(file!);

        foreach (var forbidden in new[]
                 {
                     "IConnectorRuntimeConfigurationBuilder", // holding one is the bypass
                     "OdooRuntimeConfigurationBuilder",
                     "ApprovedExecutionFacts",               // only the gate may mint or read these
                     "IConnectorExecutionEligibilityService", // the switch is a later, separate slice
                 })
        {
            source.Should().NotContain(forbidden,
                "{0} must remain on the live resolver until the consumer-switch slice, and must " +
                "never reach a builder directly", fileName);
        }
    }

    private static bool IsRuntimeBuilder(Type type)
        => type.IsGenericType
           && type.GetGenericTypeDefinition() == typeof(IConnectorRuntimeConfigurationBuilder<>);

    // ── VERIFICATION CAS OWNERSHIP, AND THE STILL-OPEN LIVE GAP ───────────────

    /// <summary>
    /// WHO MAY IMPLEMENT ORDINARY RUNTIME VERIFICATION. An inventory, not a prohibition.
    ///
    /// <c>TryMarkConfigurationVerifiedAsync</c> is the only writer of
    /// <c>verified_configuration_revision</c>. Exactly two production paths may reach it:
    ///
    ///   - <c>ConnectorTestConnectionOrchestrator</c> — ordinary runtime verification: generic,
    ///     source-agnostic, and the only place a source connection test can certify an epoch;
    ///   - <c>OdooLegacyAdoptionService</c> — the separately Manage-gated legacy ownership cutover,
    ///     a different operation with an If-Match precondition and a pre-action audit.
    ///
    /// A source-specific service appearing here would mean a connector author had taken the
    /// verification decision into their own hands, which is the failure the orchestrator exists to
    /// prevent. When that happens this test fails and names the file.
    /// </summary>
    [Fact]
    public void TheVerificationCas_IsOwnedByTheGenericOrchestratorAndLegacyActivationOnly()
    {
        var srcRoot = Path.Combine(RepoRoot(), "src/OrqentraApi");

        var callers = Directory
            .EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path)
                .Contains("TryMarkConfigurationVerifiedAsync(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        callers.Should().BeEquivalentTo(
            [
                // the contract
                "IConnectorConfigurationRepository.cs",
                // the implementation
                "PostgresConnectorRepository.cs",
                // ordinary runtime verification — generic, and the only source-agnostic owner
                "ConnectorTestConnectionOrchestrator.cs",
                // the separately Manage-gated legacy ownership cutover
                "OdooLegacyAdoptionService.cs",
            ],
            "ordinary runtime verification belongs to the generic orchestrator and legacy " +
            "activation alone; any other file here is a source deciding for itself what a test proved");
    }

    /// <summary>
    /// THE GAP IS NOW CLOSED, AND THE INVENTORY SAYS SO.
    ///
    /// The previous form of this test asserted the orchestrator had NO live consumer, because the
    /// verification CAS existed but nothing reachable from an HTTP request could invoke it. The live
    /// cutover deliberately changed that: <c>OdooConnectorAdapter</c> now routes ordinary
    /// test-connection through the generic orchestrator, so an authenticated request CAN move the
    /// verification latch.
    ///
    /// Inverted rather than deleted. It still pins the consumer set, so a second source acquiring
    /// its own path — or discovery/sync/backfill being switched without review — fails here and
    /// names the file.
    /// </summary>
    [Fact]
    public void TheOrchestrator_HasExactlyTheReviewedLiveConsumers()
    {
        var srcRoot = Path.Combine(RepoRoot(), "src/OrqentraApi");

        // CODE references only. Several contracts name the orchestrator in prose to explain what a
        // consumer is supposed to inject, and prose is not a dependency.
        var consumers = Directory
            .EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => StripComments(File.ReadAllText(path))
                .Contains("IConnectorTestConnectionOrchestrator", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        consumers.Should().BeEquivalentTo(
            [
                // its own definition and implementation
                "ConnectorTestConnectionOrchestrator.cs",
                // composition root
                "OrqentraApiServiceRegistration.cs",
                // THE LIVE CONSUMERS — ordinary test-connection, one adapter per connector.
                // Odoo was cut over deliberately; Business Central S2 arrived already on the
                // orchestrator, which is the point of owning verification generically.
                "OdooConnectorAdapter.cs",
                "BusinessCentralConnectorAdapter.cs",
            ],
            "ordinary test-connection is the ONLY operation that consumes the generic orchestrator; " +
            "discovery, sync and backfill remain elsewhere, and a THIRD adapter appearing here " +
            "without review must fail this test");
    }

    /// <summary>
    /// ORDINARY TEST-CONNECTION HAS EXACTLY ONE IMPLEMENTATION.
    ///
    /// The adapter must go through the generic orchestrator, and it must not also retain a private
    /// route to the source service for the same operation — two ordinary implementations would drift,
    /// and only one of them would verify anything.
    /// </summary>
    [Fact]
    public void TheOdooAdapter_RunsOrdinaryTestConnectionThroughTheGenericOrchestratorOnly()
    {
        var adapter = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/Odoo/OdooConnectorAdapter.cs")));

        adapter.Should().Contain("IConnectorTestConnectionOrchestrator",
            "ordinary test-connection is live on the generic orchestrator");

        adapter.Should().NotContain("odooService.TestConnectionAsync",
            "the adapter must not keep a second ordinary test-connection path alongside the " +
            "orchestrator — one of them would verify and the other would not");
    }

    /// <summary>
    /// The eligibility gate itself still writes nothing. Narrowed from the whole Execution namespace
    /// to the gate's own files, because the orchestrator that legitimately owns the CAS now lives
    /// beside them — asserting over the directory would have quietly stopped meaning anything.
    /// </summary>
    [Theory]
    [InlineData("ConnectorExecutionEligibilityService.cs")]
    [InlineData("ApprovedExecutionFacts.cs")]
    [InlineData("ConnectorExecutionResolution.cs")]
    [InlineData("IConnectorRuntimeConfigurationBuilder.cs")]
    [InlineData("ConnectorVerificationCandidate.cs")]
    public void TheEligibilityGate_WritesNoVerification(string fileName)
    {
        var file = Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/Framework/Execution", fileName);

        File.Exists(file).Should().BeTrue("{0} must exist to be inspected", fileName);

        // The CALL form, not the name: these files discuss the CAS in prose, and prose is not a write.
        File.ReadAllText(file).Should().NotContain("TryMarkConfigurationVerifiedAsync(",
            "{0} resolves eligibility or carries facts; deciding to certify an epoch belongs to the " +
            "orchestrator alone", fileName);
    }

    // ── TESTER PURITY AND CANDIDATE CONTROL ───────────────────────────────────

    private static IEnumerable<Type> ConnectionTesters() =>
        typeof(OdooConnectionTester).Assembly
            .GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface)
            .Where(t => t.GetInterfaces().Any(i =>
                i.IsGenericType &&
                i.GetGenericTypeDefinition() == typeof(IConnectorConnectionTester<>)));

    [Fact]
    public void TheGuardFindsAtLeastOneConnectionTester()
    {
        // Anti-vacuity: every assertion below iterates this set.
        ConnectionTesters().Should().NotBeEmpty();
    }

    /// <summary>
    /// A TESTER PERFORMS A NETWORK TEST. IT DOES NOT DECIDE WHAT THAT TEST PROVED.
    ///
    /// The dangerous dependency is <c>IConnectorConfigurationRepository</c>: it carries the
    /// verification CAS, so a tester holding it could certify the epoch it just tested on its own
    /// terms. Runtime-hint persistence — which a tester genuinely needs — arrives instead as the
    /// narrow <c>IOdooRuntimeHintStore</c> capability, which is why this exclusion costs nothing.
    /// </summary>
    [Fact]
    public void NoConnectionTester_TakesTheConfigurationRepositoryOrTheEligibilityGate()
    {
        var offenders = new List<string>();

        foreach (var tester in ConnectionTesters())
        {
            var dependencies = tester.GetConstructors()
                .SelectMany(c => c.GetParameters())
                .Select(p => p.ParameterType)
                .ToList();

            foreach (var forbidden in new[]
                     {
                         typeof(IConnectorConfigurationRepository), // carries the verification CAS
                         typeof(IOdooExecutionConfigurationResolver),
                         // ADDED WITH THE HEALTH CORRECTION. The connector repository carries the
                         // whole-row UpdateAsync that erased runtime hints and reverted concurrent
                         // Manage edits when it was used for health, plus every connector-discovery
                         // read. A tester that cannot inject it cannot reach either — health arrives
                         // as the narrow IConnectorHealthWriter instead, which names only health
                         // columns and takes no record.
                         typeof(IConnectorRepository),
                     })
            {
                if (dependencies.Any(d => forbidden.IsAssignableFrom(d)))
                    offenders.Add($"{tester.Name} -> {forbidden.Name}");
            }

            if (dependencies.Any(d => d.IsGenericType &&
                    d.GetGenericTypeDefinition() == typeof(IConnectorExecutionEligibilityService<>)))
                offenders.Add($"{tester.Name} -> IConnectorExecutionEligibilityService<>");
        }

        offenders.Should().BeEmpty(string.Join(", ", offenders));
    }

    [Fact]
    public void NoConnectionTester_MentionsTheCasTheOwnershipReadOrTheCandidate()
    {
        var root = RepoRoot();
        var offenders = new List<string>();

        foreach (var tester in ConnectionTesters())
        {
            var file = Directory
                .EnumerateFiles(Path.Combine(root, "src/OrqentraApi"), $"{tester.Name}.cs",
                    SearchOption.AllDirectories)
                .FirstOrDefault();

            file.Should().NotBeNull("{0} must have a source file to inspect", tester.Name);

            // CODE only. A tester's own doc comment explains why it cannot certify an epoch, and
            // saying so is not doing so.
            var source = StripComments(File.ReadAllText(file!));
            foreach (var forbidden in new[]
                     {
                         "TryMarkConfigurationVerifiedAsync",  // certifying is not a tester's job
                         "GetOwnershipRowAsync",               // eligibility is already decided
                         "ConnectorVerificationCandidate",     // it must not mint one
                         "IConnectorConfigurationRepository",
                         // IDENTITY PURITY. A tester acts on the connector it was GIVEN. Discovering
                         // which connector it is — by id, by listing, or by source system — would let
                         // it act on one the eligibility gate never approved.
                         "GetByIdAsync",
                         "ListByOrgAsync",
                         "ListAllEnabledBySourceSystemAsync",
                         "ResolveSoleAsync",
                         "TryResolveSoleConnectorIdAsync",
                         "RequireSoleConnectorIdAsync",
                     })
            {
                if (source.Contains(forbidden, StringComparison.Ordinal))
                    offenders.Add($"{tester.Name} references {forbidden}");
            }
        }

        offenders.Should().BeEmpty(string.Join(", ", offenders));
    }

    /// <summary>
    /// NO TESTER READS A CONNECTOR ROW AT ALL — THE EXCEPTION IS GONE, NOT RELAXED.
    ///
    /// This guard used to record an inventory of ONE: <c>OdooConnectionTester</c> loaded the connector
    /// record because the old health write mutated a <c>ConnectorRecord</c> and saved the whole row
    /// back, so it needed a record to mutate. Its own text named the way out — "a health-write
    /// primitive that takes no record" — and <see cref="IConnectorHealthWriter"/> is that primitive.
    /// With health addressed by (organization, connector) the read had no remaining purpose and was
    /// removed rather than left behind as a redundant round trip.
    ///
    /// WHAT REPLACED IT IS STRONGER THAN THE READ WAS. The read's incidental benefits were a
    /// not-found check and a source_system assertion, and the orchestrator already performs both
    /// BEFORE any tester runs: eligibility resolves from ONE ownership row and reports a missing or
    /// cross-tenant connector as not-found, and the tester's <c>SourceSystem</c> is compared ordinally
    /// against that row's PERSISTED value. Re-reading here would have added a second row version to a
    /// flow whose single-version discipline is the whole design.
    ///
    /// Asserted as an EMPTY set over a NON-EMPTY tester inventory, so it cannot pass vacuously: any
    /// tester reacquiring a connector row — by exact id or by enumeration — fails here.
    /// </summary>
    [Fact]
    public void NoConnectionTester_ReadsAConnectorRowAtAll()
    {
        var root = RepoRoot();
        ConnectionTesters().Should().NotBeEmpty("an empty inventory would make this vacuous");

        var readers = new List<string>();

        foreach (var tester in ConnectionTesters())
        {
            var file = Directory
                .EnumerateFiles(Path.Combine(root, "src/OrqentraApi"), $"{tester.Name}.cs",
                    SearchOption.AllDirectories)
                .FirstOrDefault();

            file.Should().NotBeNull("{0} must have a source file to inspect", tester.Name);

            var source = StripComments(File.ReadAllText(file!));
            foreach (var read in new[]
                     {
                         "OdooConnectorInstance.RequireAsync",
                         "IConnectorRepository",
                         "FindAsync",
                     })
            {
                if (source.Contains(read, StringComparison.Ordinal))
                    readers.Add($"{tester.Name} reads a connector row via {read}");
            }
        }

        readers.Should().BeEmpty(
            "a tester performs a network test against a configuration it was GIVEN. Reacquiring the " +
            "row would add a second row version the eligibility gate deliberately avoids, and a " +
            "tester that can look a connector up is a tester that can act on one the gate never " +
            "approved. Health persistence takes an id, not a record: " + string.Join(", ", readers));
    }

    /// <summary>
    /// THE CANDIDATE IS NOT MINTABLE BY SOURCE CODE.
    ///
    /// It is internal, with a private constructor and one internal factory, so no source-specific
    /// service can fabricate "this epoch was tested". Reflection rather than a compile-time reference
    /// is the point: this test project genuinely cannot name the type, which is the property being
    /// asserted.
    /// </summary>
    [Fact]
    public void TheVerificationCandidate_IsInternalAndCannotBeConstructedBySourceCode()
    {
        var candidate = typeof(ApprovedExecutionFacts).Assembly
            .GetType("OrqentraApi.Connectors.Framework.Execution.ConnectorVerificationCandidate");

        candidate.Should().NotBeNull("the verification candidate must exist");
        candidate!.IsPublic.Should().BeFalse(
            "source connectors neither construct nor consume the candidate");
        candidate.IsSealed.Should().BeTrue();

        candidate.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Should().BeEmpty("no public constructor may mint an 'already tested' epoch");

        var factories = candidate
            .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(m => m.Name == "TryCreate")
            .ToList();

        factories.Should().HaveCount(1, "there must be exactly one way to mint a candidate");
        factories[0].IsPublic.Should().BeFalse("the factory is framework-internal");

        // It carries the CAS arguments, and nothing that could be re-derived later.
        candidate.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Should().Contain(
                ["OrganizationId", "ConnectorId", "ConfigurationRevision", "ConfigurationSchemaVersion"]);
    }

    /// <summary>
    /// THE ORCHESTRATOR NEVER RE-READS AFTER THE NETWORK CALL.
    ///
    /// "Test succeeded, now load the connector and certify what is current" is the one implementation
    /// that would defeat the whole design, and it is invisible to a behavioural test whenever nothing
    /// happens to change concurrently. Asserting over the source catches it whether or not a race is
    /// exercised.
    /// </summary>
    [Fact]
    public void TheOrchestrator_ReadsNothingAfterTheSourceTest()
    {
        var source = File.ReadAllText(Path.Combine(
            RepoRoot(),
            "src/OrqentraApi/Connectors/Framework/Execution/ConnectorTestConnectionOrchestrator.cs"));

        var code = StripComments(source);

        foreach (var forbidden in new[]
                 {
                     "GetOwnershipRowAsync",
                     "GetConfigurationSnapshotAsync",
                     "GetByIdAsync",
                     "FindAsync",
                     "ResolveOperationalAsync",
                 })
        {
            code.Should().NotContain(forbidden,
                "the orchestrator must certify the epoch it captured before the network call, never " +
                "one it looked up afterwards");
        }

        // Exactly one resolution and exactly one CAS call site: no retry loop can exist.
        Regex.Matches(code, @"ResolveDesiredForVerificationAsync\(").Should().HaveCount(1);
        Regex.Matches(code, @"TryMarkConfigurationVerifiedAsync\(").Should().HaveCount(1);
    }

    /// <summary>
    /// Same shape as ConnectorConfigurationBypassGuardTests. These guards are about what code
    /// DEPENDS ON; a file explaining why it must not do something would otherwise indict itself.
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

    // ── AUDIT IS OWNED BY THE GENERIC ORCHESTRATOR ────────────────────────────

    /// <summary>
    /// THE SECOND CONVENTION THIS PROGRAMME REFUSED TO ACCEPT.
    ///
    /// Eligibility moved into the framework because "every provider should call the helper" is not
    /// safety. Verification moved for the same reason. Audit was briefly designed to live in the
    /// source adapter, which would have meant "every connector author must also remember to wire the
    /// mandatory audit pair" — the same convention wearing a different hat. It is constructor-owned
    /// by the orchestrator instead, so connector #2 gets it whether or not its author knows it
    /// exists.
    /// </summary>
    [Fact]
    public void TheOrchestrator_RequiresTheAuditWriter_AndNoCallerMaySupplyOne()
    {
        typeof(ConnectorTestConnectionOrchestrator<>)
            .GetConstructors()
            .SelectMany(c => c.GetParameters())
            .Should().Contain(p => p.ParameterType == typeof(IConnectorTestConnectionAudit),
                "mandatory auditing must be a constructor dependency, not a caller's discipline");

        var testMethods = typeof(IConnectorTestConnectionOrchestrator<>)
            .GetMethods()
            .Where(m => m.Name.StartsWith("Test", StringComparison.Ordinal))
            .ToList();

        // Anti-vacuity: a rename would leave an empty set that satisfies the assertion below.
        testMethods.Should().ContainSingle().Which.Name.Should().Be("TestAsync");

        testMethods[0].GetParameters()
            .Should().NotContain(p => p.ParameterType == typeof(IConnectorTestConnectionAudit),
                "a caller able to supply the audit writer is a caller able to supply a silent one");
    }

    /// <summary>
    /// A SOURCE ADAPTER MAPS; IT DOES NOT RECORD. The adapter owns the wire projection and one Odoo
    /// compatibility case, and holds nothing that could write a row or certify an epoch.
    /// </summary>
    [Fact]
    public void TheOdooAdapter_ReachesNeitherTheAuditTrailNorTheVerificationCas()
    {
        var adapter = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/Odoo/OdooConnectorAdapter.cs")));

        foreach (var forbidden in new[]
                 {
                     "IConnectorTestConnectionAudit",
                     "audit_log",
                     "INSERT INTO",
                     "TryMarkConfigurationVerifiedAsync",
                     "ConnectorVerificationCandidate",
                     "IConnectorConfigurationRepository",
                     "HttpContext",
                 })
        {
            adapter.Should().NotContain(forbidden,
                "the source adapter maps outcomes and must not {0}", forbidden);
        }
    }

    [Fact]
    public void NoConnectionTester_ReferencesTheAuditTrail()
    {
        var root = RepoRoot();
        var offenders = new List<string>();

        foreach (var tester in ConnectionTesters())
        {
            var file = Directory
                .EnumerateFiles(Path.Combine(root, "src/OrqentraApi"), $"{tester.Name}.cs",
                    SearchOption.AllDirectories)
                .FirstOrDefault();

            file.Should().NotBeNull("{0} must have a source file to inspect", tester.Name);

            var source = StripComments(File.ReadAllText(file!));
            foreach (var forbidden in new[] { "IConnectorTestConnectionAudit", "audit_log" })
            {
                if (source.Contains(forbidden, StringComparison.Ordinal))
                    offenders.Add($"{tester.Name} references {forbidden}");
            }
        }

        offenders.Should().BeEmpty(string.Join(", ", offenders));
    }

    /// <summary>
    /// ORDERING, ASSERTED OVER THE SOURCE. The requested audit must precede every side effect, and
    /// the completion must sit in a finally so no terminal path can escape it. A behavioural test
    /// can only prove the paths it happens to exercise; this proves the shape.
    /// </summary>
    [Fact]
    public void TheRequestedAudit_PrecedesEverySideEffect_AndCompletionSitsInAFinally()
    {
        var code = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(),
            "src/OrqentraApi/Connectors/Framework/Execution/ConnectorTestConnectionOrchestrator.cs")));

        var requested = code.IndexOf("WriteRequestedAsync", StringComparison.Ordinal);
        requested.Should().BeGreaterThan(0, "the requested audit must exist");

        foreach (var sideEffect in new[]
                 {
                     "ResolveDesiredForVerificationAsync",
                     "tester.TestAsync",
                     "TryMarkConfigurationVerifiedAsync",
                 })
        {
            var at = code.IndexOf(sideEffect, StringComparison.Ordinal);
            at.Should().BeGreaterThan(requested,
                "{0} must not run before the fail-closed audit record exists", sideEffect);
        }

        // Exactly one completion call site, and it is inside a finally.
        Regex.Matches(code, @"WriteCompletedBestEffortAsync\(").Should().HaveCount(1);
        Regex.Match(code, @"finally\s*\{[^}]*WriteCompletedBestEffortAsync").Success
            .Should().BeTrue("completion must be unconditional across every terminal path");

        // The independent completion token — see the cancellation test for why.
        code.Should().Contain("CancellationToken.None",
            "a disconnected client must not suppress the record of what already happened");
    }

    /// <summary>
    /// The completion writer must swallow its own failures. If it threw, the finally that calls it
    /// would REPLACE the original result or exception — the one thing best-effort must never do.
    /// </summary>
    [Fact]
    public void TheAuditWriter_SwallowsItsOwnCompletionFailures_AndWritesIpAddress()
    {
        var writer = File.ReadAllText(Path.Combine(
            RepoRoot(),
            "src/OrqentraApi/Connectors/Framework/Execution/ConnectorTestConnectionAuditWriter.cs"));

        var completed = writer[writer.IndexOf("WriteCompletedBestEffortAsync", StringComparison.Ordinal)..];
        completed.Should().Contain("catch",
            "a throwing completion would replace the caller's real outcome");

        var code = StripComments(writer);
        code.Should().Contain("ip_address",
            "docs/08_SECURITY_RULES.md requires every audit entry to carry one");
        code.Should().NotContain("RETURNING",
            "orqentra_api holds INSERT and nothing else on audit_log; RETURNING needs SELECT");
    }

    /// <summary>
    /// PROVENANCE IS INERT. Request id and socket address are reporting facts. If either ever
    /// reached an eligibility decision, a verification candidate, a runtime projection or a source
    /// test, a caller-influenced value would be deciding something.
    /// </summary>
    [Theory]
    [InlineData("Framework/Execution/ConnectorExecutionEligibilityService.cs")]
    [InlineData("Framework/Execution/ConnectorVerificationCandidate.cs")]
    [InlineData("Framework/Execution/ApprovedExecutionFacts.cs")]
    [InlineData("Odoo/OdooRuntimeConfigurationBuilder.cs")]
    [InlineData("Odoo/OdooConnectionTester.cs")]
    public void NeitherRequestIdNorIpAddress_ReachesAnyDecision(string relativePath)
    {
        var file = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors", relativePath);
        File.Exists(file).Should().BeTrue("{0} must exist to be inspected", relativePath);

        var code = StripComments(File.ReadAllText(file));

        code.Should().NotContain("RequestId",
            "{0} must not read a caller-influenced correlation id", relativePath);
        code.Should().NotContain("IpAddress",
            "{0} must not read a network address", relativePath);
        code.Should().NotContain("Provenance",
            "{0} must not read descriptive request metadata at all", relativePath);
    }

    /// <summary>
    /// The Odoo local-development mock is a COMPATIBILITY translation and must stay Odoo's. A
    /// generic file learning the word would hand every future connector an affordance that lets a
    /// non-network success look like evidence.
    /// </summary>
    [Fact]
    public void NoGenericFrameworkFile_KnowsAboutMockMode()
    {
        var executionDir = Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/Framework");

        var offenders = Directory
            .EnumerateFiles(executionDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => StripComments(File.ReadAllText(f))
                .Contains("MockMode", StringComparison.OrdinalIgnoreCase)
                || StripComments(File.ReadAllText(f))
                    .Contains("LOCAL DEV MOCK", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        offenders.Should().BeEmpty(
            "mock-success compatibility belongs to the source that needs it: {0}",
            string.Join(", ", offenders));
    }

    /// <summary>
    /// The cutover moved ORDINARY test-connection only. Discovery, sync and backfill must still run
    /// on the existing operational resolver until their own reviewed slice.
    /// </summary>
    [Theory]
    [InlineData("OdooDiscoveryService.cs")]
    [InlineData("OdooBackfillService.cs")]
    [InlineData("OdooSchedulerService.cs")]
    public void OtherOdooOperations_AreNotOnTheGenericOrchestrator(string fileName)
    {
        var file = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "src/OrqentraApi"), fileName,
                SearchOption.AllDirectories)
            .FirstOrDefault();

        file.Should().NotBeNull("{0} must exist to be inspected", fileName);

        var code = StripComments(File.ReadAllText(file!));
        code.Should().NotContain("IConnectorTestConnectionOrchestrator");
        code.Should().NotContain("IConnectorExecutionEligibilityService");
        code.Should().NotContain("TryMarkConfigurationVerifiedAsync");
    }
}
