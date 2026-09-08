using System.Reflection;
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

    // ── THE RECORDED WORKSTREAM BLOCKER ───────────────────────────────────────

    /// <summary>
    /// GENERIC TEST-CONNECTION VERIFICATION IS NOT IMPLEMENTED, AND THIS PROVES IT.
    ///
    /// <c>TryMarkConfigurationVerifiedAsync</c> is the ONLY writer of
    /// <c>verified_configuration_revision</c>, and its only production caller is legacy ACTIVATION.
    /// No generic path — not this foundation, not ordinary test-connection — ever marks a generic
    /// configuration verified.
    ///
    /// The consequence is load-bearing for the workstream: a brand-new connector can only ever reach
    /// GenericInitialUnverified, and would therefore be PERMANENTLY BLOCKED for discovery, sync and
    /// backfill. A second connector must not be started until that path exists.
    ///
    /// This test is deliberately an INVENTORY, not a prohibition: when the verification slice lands
    /// it should FAIL and be updated with the new caller, which is how the blocker gets closed
    /// deliberately rather than forgotten.
    /// </summary>
    [Fact]
    public void OnlyLegacyActivation_WritesTheVerificationLatch_TodayAndThisIsTheBlocker()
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
                // the ONE production caller — legacy activation
                "OdooLegacyAdoptionService.cs",
            ],
            "the verification CAS still has exactly one production caller. When a generic " +
            "test-connection verification path is added, this list gains its file and this test " +
            "must be updated deliberately — that update is how the recorded blocker gets closed");
    }

    [Fact]
    public void TheFoundation_WritesNoVerification()
    {
        var executionDir = Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/Framework/Execution");

        foreach (var file in Directory.EnumerateFiles(executionDir, "*.cs", SearchOption.AllDirectories))
        {
            // The CALL form, not the name: ConnectorExecutionResolution's own doc comment explains
            // why it carries the two CAS arguments, and prose about a write is not a write.
            File.ReadAllText(file).Should().NotContain("TryMarkConfigurationVerifiedAsync(",
                "this foundation slice resolves eligibility and writes nothing");
        }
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
