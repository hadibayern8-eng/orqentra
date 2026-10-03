using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Controllers;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C1 structural hardening — the CONTRACT that makes instance-safety hard to lose.
///
/// The behavioural suites (OdooInstanceAddressingTests) remain authoritative: they prove the system
/// operates the right connector. These tests protect something behavioural tests cannot — the shape
/// of the API that makes the wrong thing expressible in the first place.
///
/// The specific hazard: if core execution methods accepted a NULLABLE connector id, a new caller
/// could omit it, work perfectly in development and in every single-instance tenant, and only start
/// operating the wrong connector the day a customer registers a second one. A required parameter
/// turns that from a silent production incident into a compile error.
/// </summary>
public sealed class InstanceSafeContractTests
{
    private static readonly string[] CoreExecutionMethods =
    [
        nameof(IOdooConnectorService.GetConnectorAsync),
        nameof(IOdooConnectorService.TestConnectionAsync),
        nameof(IOdooConnectorService.SyncNowAsync),
        // ConfigureAsync and GetConfigAsync were RETIRED in D5-B, and GetSyncHistoryAsync in C+1.
        // They are absent rather than excluded: none is part of the Odoo execution contract at all.
    ];

    /// <summary>
    /// The ONE sanctioned legacy escape hatch, by name. Nothing else may resolve a sole instance.
    /// Its tolerant sibling, TryResolveSoleConnectorIdAsync, retired in C+1 with the source-wide
    /// reads that needed it.
    /// </summary>
    private static readonly string[] LegacyResolvers =
    [
        nameof(IOdooConnectorService.RequireSoleConnectorIdAsync),
    ];

    // ── Core methods require a connector id ───────────────────────────────────────────────────

    [Fact]
    public void EveryCoreExecutionMethod_RequiresANonNullableConnectorId()
    {
        foreach (var name in CoreExecutionMethods)
        {
            var method = typeof(IOdooConnectorService).GetMethod(name);
            method.Should().NotBeNull($"{name} must exist");

            // A method that takes the trusted ConnectorExecutionContext is instance-addressed THROUGH
            // that context and is covered by the stronger behavioural proof below — the same exemption
            // the discovery cutover established, now reached by SyncNowAsync. The context's ConnectorId
            // is nullable by design, because a non-HTTP caller may legitimately not have one, so the
            // guarantee that matters is that an operational entry point REFUSES a context without one.
            // A signature cannot express that; a test can.
            if (method!.GetParameters()
                    .Any(p => p.ParameterType == typeof(ConnectorExecutionContext)))
            {
                continue;
            }

            var connectorIdParam = method.GetParameters()
                .SingleOrDefault(p => p.Name is "connectorId");

            connectorIdParam.Should().NotBeNull(
                $"{name} is instance-addressed and must take a connectorId");
            connectorIdParam!.ParameterType.Should().Be<Guid>(
                $"{name} must take Guid, not Guid? — a nullable id lets a caller omit the instance " +
                "and silently fall back to sole-instance behaviour");
            connectorIdParam.HasDefaultValue.Should().BeFalse(
                $"{name}'s connectorId must not have a default; a default is omission by another name");
        }
    }

    [Theory]
    [InlineData(typeof(IOdooDiscoveryService))]
    [InlineData(typeof(IOdooBackfillService))]
    public void DiscoveryAndBackfill_AlsoRequireANonNullableConnectorId(Type serviceType)
    {
        var methods = serviceType.GetMethods().Where(m => !m.IsSpecialName).ToList();
        methods.Should().NotBeEmpty();

        foreach (var method in methods)
        {
            // A method that takes the trusted ConnectorExecutionContext is instance-addressed
            // THROUGH that context, and is covered by the stronger behavioural proof below rather
            // than by a parameter-shape rule. The context's ConnectorId is nullable by design — a
            // non-HTTP caller may legitimately not have one — so the guarantee that matters is that
            // an operational entry point REFUSES a context without one, which a signature cannot
            // express and a test can.
            if (method.GetParameters()
                    .Any(p => p.ParameterType == typeof(ConnectorExecutionContext)))
            {
                continue;
            }

            var connectorIdParam = method.GetParameters()
                .SingleOrDefault(p => p.Name is "connectorId");

            connectorIdParam.Should().NotBeNull(
                $"{serviceType.Name}.{method.Name} is instance-addressed");
            connectorIdParam!.ParameterType.Should().Be<Guid>();
            connectorIdParam.HasDefaultValue.Should().BeFalse();
        }
    }

    /// <summary>
    /// THE REPLACEMENT GUARANTEE FOR CONTEXT-ADDRESSED OPERATIONS, AND IT IS STRONGER.
    ///
    /// The signature rule above exists because a nullable or defaulted connector id lets a caller
    /// omit the instance and silently fall back to sole-instance behaviour. An operation that takes
    /// a ConnectorExecutionContext cannot express "non-null id" in its signature, so the same
    /// hazard is closed by proving the refusal actually happens — at the source facade AND again
    /// inside the generic eligibility gate, which throws for the identical reason.
    /// </summary>
    [Fact]
    public async Task AContextAddressedOperation_RefusesAContextWithoutAConnectorId()
    {
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var (_, configuration) = D5TestWiring.BuildResolver(repo, cfg);

        var discovery = D5TestWiring.BuildDiscoveryService(
            new InMemoryOdooDiscoveryRepository(),
            new InMemorySecretStore(),
            new NoOpDiscoveryApiClientFactory(),
            configuration,
            cfg);

        // Organization only — no instance named.
        var withoutInstance = ConnectorExecutionContext.ForOrganization(
            "0f100000-0000-4000-8000-00000000000a");

        var act = async () => await discovery.RunDiscoveryAsync(withoutInstance);

        await act.Should().ThrowAsync<ArgumentException>(
            "an organization may own several Odoo connector instances, so the instance must never " +
            "be inferred from the organization alone");

        // ── AND THE SAME FOR SYNC, WHICH IS NOW CONTEXT-ADDRESSED TOO ─────────
        // Proven through the REAL funnel over the REAL generic orchestrator and the REAL executor, so
        // the refusal is the production refusal rather than a facade check a bypass could skip. The
        // secret store and client factory below throw if reached, which makes "it refused before any
        // side effect" part of the assertion rather than a claim about it.
        var sync = new OdooConnectorService(
            repo,
            new InMemoryOdooSyncHistoryRepository(),
            D5TestWiring.BuildResolver(repo, cfg).Resolver,
            D5TestWiring.Tester(repo, new InMemorySecretStore(),
                new NoOpDiscoveryApiClientFactory(), configuration),
            repo,
            D5TestWiring.BuildSyncOrchestrator(
                configuration, cfg,
                new InMemorySecretStore(),
                new NoOpDiscoveryApiClientFactory(),
                new InMemoryOdooSyncHistoryRepository(),
                new OdooModelSyncOrchestrator(
                    new InMemoryOdooSyncHistoryRepository(),
                    new InMemoryOdooDiscoveryRepository(),
                    OdooSyncDispatchHarness.Real(new UnreachableHttpClientFactory()),
                    Microsoft.Extensions.Logging.Abstractions
                        .NullLogger<OdooModelSyncOrchestrator>.Instance),
                new OrqentraApi.Tests.Events.InMemoryEventRepository(),
                repo),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooConnectorService>.Instance);

        var syncAct = async () => await sync.SyncNowAsync(
            withoutInstance, new ConnectorSyncRequest());

        await syncAct.Should().ThrowAsync<ArgumentException>(
            "sync must refuse a context that names no instance rather than inferring a sole one — " +
            "for an organization owning two Odoo connectors, inference means operating the wrong one");
    }

    /// <summary>Reached only if something tried to dispatch; nothing here may.</summary>
    private sealed class UnreachableHttpClientFactory : IHttpClientFactory
    {
        public System.Net.Http.HttpClient CreateClient(string name)
            => throw new InvalidOperationException(
                "no ingest dispatch may occur for a context that names no instance");
    }

    private sealed class NoOpDiscoveryApiClientFactory : IOdooApiClientFactory
    {
        public IOdooApiClient Create(string baseUrl, string apiMode)
            => throw new InvalidOperationException(
                "no source call may occur for a context that names no instance");
    }

    [Fact]
    public void NoOdooServiceContract_ExposesANullableConnectorIdAnywhere()
    {
        var contracts = new[]
        {
            typeof(IOdooConnectorService), typeof(IOdooDiscoveryService), typeof(IOdooBackfillService),
        };

        var offenders = contracts
            .SelectMany(t => t.GetMethods().Where(m => !m.IsSpecialName)
                .SelectMany(m => m.GetParameters()
                    .Where(p => p.ParameterType == typeof(Guid?))
                    .Select(p => $"{t.Name}.{m.Name}({p.Name})")))
            .ToList();

        offenders.Should().BeEmpty(
            "a nullable connector id on any execution contract reopens the omission hazard");
    }

    // ── Sole-instance resolution is confined to sanctioned places ─────────────────────────────

    [Fact]
    public void SoleInstanceResolution_IsExposedOnlyByExplicitlyNamedLegacyMembers()
    {
        var soleResolvers = typeof(IOdooConnectorService).GetMethods()
            .Where(m => !m.IsSpecialName)
            .Where(m => m.Name.Contains("Sole", StringComparison.Ordinal))
            .Select(m => m.Name)
            .ToList();

        // Exactly the sanctioned one, which says "Sole" out loud in its name so a caller cannot reach
        // sole-instance behaviour without visibly asking for it.
        soleResolvers.Should().BeEquivalentTo(LegacyResolvers);
    }

    [Fact]
    public void TheAdapter_HasNoAccessPathToSoleInstanceResolution()
    {
        // The adapter's dependencies are the three Odoo services. It could in principle call the
        // legacy resolvers on IOdooConnectorService, so this asserts it does not: every call it
        // makes passes a concrete id derived from its ConnectorExecutionContext.
        var adapterSource = ReadSource("src/OrqentraApi/Connectors/Odoo/OdooConnectorAdapter.cs");

        adapterSource.Should().NotContain("SoleConnectorId",
            "the adapter must never resolve a sole instance — it is always given one");
        adapterSource.Should().Contain("RequireConnectorId(context)",
            "the adapter derives its instance from the execution context");
    }

    [Fact]
    public void TheScheduler_UsesItsEnumeratedConnectorId_AndNeverResolvesASoleInstance()
    {
        var schedulerSource = ReadSource("src/OrqentraApi/Connectors/Odoo/OdooSchedulerService.cs");

        schedulerSource.Should().NotContain("SoleConnectorId",
            "the scheduler already knows exactly which connector it is processing");

        // THE IDENTITY NOW TRAVELS ON THE CONTEXT, so the assertion is about how that context is
        // BUILT rather than about a positional argument. It must be built from the id the scheduler
        // enumerated — passing only the organization is the defect that made one instance sync twice
        // while another never synced, and the logs still named the loop's connector.
        schedulerSource.Should().Contain("ConnectorExecutionContext.ForOrganization(",
            "the scheduler builds a trusted context for the instance it enumerated");
        schedulerSource.Should().Contain("organizationId, connectorId, actorUserId: null",
            "that context must carry the ENUMERATED connector id, not just the organization");
        schedulerSource.Should().Contain("var connectorId = candidate.ConnectorId;")
            .And.Contain("var organizationId = candidate.OrganizationId.ToString(\"D\");",
                "both halves of the identity come from the scheduler's own fleet read");
        schedulerSource.Should().Contain("actorUserId: null",
            "no user asked for a scheduled run, and inventing an actor would falsify attribution");
        schedulerSource.Should().Contain("provenance: ConnectorRequestProvenance.System",
            "scheduled execution is genuinely non-HTTP; System is the truthful value");
    }

    [Fact]
    public void OnlyTheLegacyOdooController_ResolvesASoleInstance()
    {
        // Production code, excluding the service that implements the resolvers themselves.
        var connectorsDir = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors");
        var controllersDir = Path.Combine(RepoRoot(), "src/OrqentraApi/Controllers");

        var callers = Directory
            .EnumerateFiles(connectorsDir, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(controllersDir, "*.cs", SearchOption.AllDirectories))
            .Where(path => File.ReadAllText(path).Contains("SoleConnectorIdAsync", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        // IOdooConnectorService declares them, OdooConnectorService implements them, and
        // OdooConnectorController is the ONLY consumer. If a fourth file appears here, someone has
        // taken the legacy path somewhere new — which is exactly what this test is for.
        callers.Should().BeEquivalentTo(
            "IOdooConnectorService.cs", "OdooConnectorController.cs", "OdooConnectorService.cs");
    }

    [Fact]
    public void NoProductionConnectorCode_StillPicksAConnectorArbitrarily()
    {
        var connectorsDir = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors");

        var offenders = Directory
            .EnumerateFiles(connectorsDir, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Path: path, Code: StripComments(File.ReadAllText(path))))
            .Where(f => f.Code.Contains("FirstOrDefault", StringComparison.Ordinal)
                        || f.Code.Contains(".First(", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f.Path))
            .ToList();

        offenders.Should().BeEmpty(
            "arbitrary connector selection is the defect Phase C1 removed; resolution belongs to " +
            "OdooConnectorInstance, which selects by id or fails");
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────

    private static string ReadSource(string relativePath)
        => File.ReadAllText(Path.Combine(RepoRoot(), relativePath));

    /// <summary>Walks up from the test assembly to the orqentra-api project root.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    /// <summary>
    /// Removes // and /* */ comments so a documentation mention of the old pattern — of which there
    /// are several, deliberately explaining why it is gone — is not mistaken for live code.
    /// </summary>
    private static string StripComments(string source)
    {
        var withoutBlock = System.Text.RegularExpressions.Regex.Replace(
            source, @"/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
        return System.Text.RegularExpressions.Regex.Replace(
            withoutBlock, @"//.*?$", "", System.Text.RegularExpressions.RegexOptions.Multiline);
    }
}
