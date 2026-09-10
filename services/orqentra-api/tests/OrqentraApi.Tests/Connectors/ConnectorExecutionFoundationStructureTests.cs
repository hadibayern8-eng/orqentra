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
                // the one source implementation
                "OdooRuntimeConfigurationBuilder.cs",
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
    /// THE GAP THAT IS STILL OPEN, PINNED SEPARATELY FROM THE ONE THAT CLOSED.
    ///
    /// This slice built the orchestration and the CAS call site, so "only legacy activation writes
    /// verification" is no longer true at the SOURCE level. It is still true at the RUNTIME level:
    /// nothing reachable from an HTTP request resolves the orchestrator. <c>OdooConnectorAdapter</c>
    /// still routes test-connection through <c>IOdooConnectorService</c>, so in production behaviour
    /// legacy activation remains the only path that can move the latch.
    ///
    /// Conflating the two would let the live cutover happen by accident. This test fails the moment
    /// a live consumer is wired, which is exactly when that cutover must be reviewed on its own terms.
    /// </summary>
    [Fact]
    public void NoLiveConsumer_ReachesTheOrchestrator_UntilTheCutoverSlice()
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
                // composition root: registered so lifetimes are proven before the cutover
                "OrqentraApiServiceRegistration.cs",
            ],
            "the orchestrator must have NO live consumer in this slice — wiring one changes what an " +
            "HTTP test-connection does to the verification latch, and is its own reviewed step");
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
    /// THE ONE CONNECTOR READ A TESTER STILL PERFORMS — AN INVENTORY, AND AN OPEN QUESTION.
    ///
    /// <c>OdooConnectionTester.TestAsync</c> loads the connector record because Odoo's health write
    /// mutates that record and saves it, and no repository primitive exists to write health by
    /// (organization, connector) without first reading. The lookup is exact-instance
    /// (<c>OdooConnectorInstance.RequireAsync</c> → <c>FindAsync(connectorId, organizationId)</c>),
    /// both arguments come from the trusted execution context, and it enumerates nothing — but it IS
    /// a read, and a tester ideally performs none.
    ///
    /// It is pinned here rather than quietly omitted from the purity guard above, so the exception is
    /// visible in review and cannot silently grow. Removing it needs either a health-write primitive
    /// that takes no record, or the record threaded down from a caller that already has one — both
    /// beyond a boundary-verification change.
    /// </summary>
    [Fact]
    public void TheOnlyConnectorReadInAnyTester_IsTheExactInstanceLookupForOdooHealth()
    {
        var root = RepoRoot();
        var readers = new List<string>();

        foreach (var tester in ConnectionTesters())
        {
            var file = Directory
                .EnumerateFiles(Path.Combine(root, "src/OrqentraApi"), $"{tester.Name}.cs",
                    SearchOption.AllDirectories)
                .FirstOrDefault();

            file.Should().NotBeNull("{0} must have a source file to inspect", tester.Name);

            var source = StripComments(File.ReadAllText(file!));
            if (source.Contains("OdooConnectorInstance.RequireAsync", StringComparison.Ordinal))
                readers.Add(tester.Name);
        }

        readers.Should().BeEquivalentTo(
            ["OdooConnectionTester"],
            "exactly one tester performs an exact-instance connector read, and only to obtain the " +
            "record Odoo's health write mutates. A new name here is a tester discovering connectors " +
            "for itself, which is what the eligibility gate exists to prevent");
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
}
