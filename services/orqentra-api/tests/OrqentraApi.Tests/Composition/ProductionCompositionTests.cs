using System.Diagnostics;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Composition;

/// <summary>
/// THE D4 ENTRY GATE — proof that the REAL registration graph can actually be resolved.
///
/// WHAT WENT WRONG BEFORE, AND WHY NO EXISTING TEST CAUGHT IT
///
/// D3C-C registered <c>IConnectorSecretCoordinationStore</c> as a SINGLETON whose factory resolved a
/// SCOPED <c>ISecretStore</c>. That is a captive dependency: the singleton factory runs against the
/// ROOT provider, and a scoped service cannot be resolved there. The existing test-host composition
/// did not detect this because both registrations were replaced with doubles. The defect surfaced as
/// a 409 on the first real operator-recovery request.
///
/// THIS TEST VALIDATES THE PRODUCTION GRAPH, NOT A COPY OF IT
///
/// It calls <c>AddOrqentraApiServices</c> — the same method Program.cs calls, and the only
/// definition of the graph that exists. A test that assembled its own registrations would validate a
/// parallel graph and prove nothing; that was the flaw in the first design of this gate and it is
/// why the pipeline was EXTRACTED rather than duplicated.
///
/// The ONLY services registered here that do not come from that method are the ones a HOST supplies
/// and an application never registers for itself: hosting environment, logging and configuration.
/// Every application service — every lifetime, every factory, every options binding — comes from the
/// production method.
///
/// WHY EXPLICIT RESOLUTION IS REQUIRED, AND ValidateOnBuild IS NOT ENOUGH
///
/// <c>ValidateOnBuild</c> checks constructor-injected graphs. It does NOT execute factory lambdas,
/// and the D3C-C defect WAS a factory lambda. Only actually resolving the service runs it. So every
/// service is resolved from a REQUEST SCOPE with <c>ValidateScopes</c> on, which is the condition
/// under which a captive dependency throws.
///
/// NOTHING IS CONTACTED. PostgreSQL is a never-dialled address, Vault is unreachable, and no Odoo
/// call is possible: constructing a service is not using it, and every dependency here defers its
/// I/O to first use.
/// </summary>
public sealed class ProductionCompositionTests
{
    // ── The gate ──────────────────────────────────────────────────────────────

    [Fact]
    public void TheProductionGraph_BuildsWithScopeValidation()
    {
        // ValidateOnBuild surfaces missing constructor dependencies at build time rather than on
        // the request that first needed them.
        using var provider = BuildProductionProvider();

        provider.Should().NotBeNull();
    }

    [Fact]
    public void EveryController_CanBeActivatedFromARequestScope()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();

        var controllers = DiscoverControllers();
        controllers.Should().NotBeEmpty("controller discovery must actually find the API's controllers");

        var failures = new List<string>();
        foreach (var controller in controllers)
        {
            try
            {
                // ActivatorUtilities is exactly how ASP.NET Core's default controller activator
                // builds a controller: constructor parameters come from the REQUEST scope.
                ActivatorUtilities.CreateInstance(scope.ServiceProvider, controller);
            }
            catch (Exception ex)
            {
                failures.Add(controller.Name + ": " + Innermost(ex).Message);
            }
        }

        failures.Should().BeEmpty(
            "every controller must be constructible from a request scope against the REAL " +
            "registration graph; a failure here is a lifetime or missing-registration defect that " +
            "would otherwise appear as a 500 on the first request to that route");
    }

    /// <summary>
    /// The broadest sweep, and the one that would have caught D3C-C at the time.
    ///
    /// <c>IConnectorSecretCoordinationStore</c> was reachable from NO controller when it was
    /// registered — the routing service that used it had no HTTP surface. Resolving only controllers
    /// would therefore have missed it. Every application service is resolved instead, so a captive
    /// dependency is caught the moment it is REGISTERED rather than the moment it is first REACHED.
    /// </summary>
    [Fact]
    public void EveryRegisteredService_ResolvesFromARequestScope()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();

        var serviceTypes = ApplicationServiceTypes();
        serviceTypes.Should().NotBeEmpty("the sweep must actually find the API's own registrations");

        var failures = new List<string>();
        foreach (var serviceType in serviceTypes)
        {
            try
            {
                scope.ServiceProvider.GetService(serviceType);
            }
            catch (Exception ex)
            {
                failures.Add(serviceType.FullName + ": " + Innermost(ex).Message);
            }
        }

        failures.Should().BeEmpty(
            "every registered service must resolve from a request scope. A SINGLETON whose factory " +
            "resolves a SCOPED dependency throws here and nowhere else — ValidateOnBuild does not " +
            "execute factory lambdas, which is precisely how the D3C-C captive dependency shipped");
    }

    [Fact]
    public void EveryHostedService_CanBeConstructed()
    {
        using var provider = BuildProductionProvider();

        // Hosted services are resolved from the ROOT provider by the real host, so that is where
        // they are resolved here. A hosted service that captured a scoped dependency would throw.
        var hosted = provider.GetServices<IHostedService>().ToList();

        hosted.Should().NotBeEmpty("the API registers background services and they must be constructible");
    }

    // ── The lifetimes this phase depends on ───────────────────────────────────

    /// <summary>
    /// A behavioural companion to the structural lifetime guard in
    /// <c>ConnectorConfigurationBypassGuardTests</c>: that one asserts the two registrations SAY the
    /// same lifetime; this asserts they RESOLVE to the same object, which is the property the
    /// reserved coordination namespace actually depends on.
    /// </summary>
    [Fact]
    public void TheCoordinationStore_IsTheSameInstanceAsTheSecretStore_WithinOneScope()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();

        var secretStore = scope.ServiceProvider.GetRequiredService<ISecretStore>();
        var coordination = scope.ServiceProvider.GetRequiredService<IConnectorSecretCoordinationStore>();

        coordination.Should().BeSameAs(secretStore,
            "the reserved __orqentra_ coordination surface and the ordinary secret surface must be " +
            "one per-request VaultSecretStore, or they could observe different Vault state");
    }

    [Fact]
    public void TwoScopes_GetDifferentSecretStores()
    {
        using var provider = BuildProductionProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        first.ServiceProvider.GetRequiredService<ISecretStore>()
            .Should().NotBeSameAs(
                second.ServiceProvider.GetRequiredService<ISecretStore>(),
                "a scoped store shared across requests would carry one request's state into another");
    }

    /// <summary>
    /// ONE SOURCE IDENTITY PER CLOSED GENERIC, PROVEN AGAINST THE REAL GRAPH.
    ///
    /// Each source registers a closed generic pair — a runtime-configuration builder and a connection
    /// tester — and both declare a SourceSystem. At runtime each is checked ordinally against the
    /// connector's PERSISTED source_system, so a mismatch is caught before anything executes. That
    /// runtime check is the safety property; this is the DEVELOPMENT one: registering a tester whose
    /// identity disagrees with its paired builder is a wiring mistake that should fail here, in
    /// composition, rather than at the first request against a real connector.
    ///
    /// Resolved from the production graph, so it is the actual registrations being compared.
    /// </summary>
    [Fact]
    public void ARegisteredBuilderAndTester_DeclareTheSameSourceSystem()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();

        var builder = scope.ServiceProvider
            .GetRequiredService<IConnectorRuntimeConfigurationBuilder<OdooRuntimeConfiguration>>();
        var tester = scope.ServiceProvider
            .GetRequiredService<IConnectorConnectionTester<OdooRuntimeConfiguration>>();

        // Anti-vacuity: an empty or null identity would satisfy an equality check while proving
        // nothing about either registration.
        builder.SourceSystem.Should().NotBeNullOrWhiteSpace();
        tester.SourceSystem.Should().NotBeNullOrWhiteSpace();

        tester.SourceSystem.Should().Be(builder.SourceSystem,
            "a source's builder and tester are one closed generic pair and must name the same " +
            "adapter — exact and ordinal, with no alias, trim or case-fold");
    }

    /// <summary>
    /// CONNECTOR #2 IN THE REAL GRAPH (Business Central S1).
    ///
    /// Both registries hold exactly two identities, the Business Central closed generic pair
    /// resolves, and its adapter, provider and builder all name the SAME identity — resolved from the
    /// production composition, so it is the actual registrations being compared.
    /// </summary>
    /// <summary>
    /// RUNTIME EVENT-TYPE H1c. Every registered adapter has exactly one CURRENT-PLAN coverage source, so a supplied
    /// declaration is always coverage-checked; the production declaration guard (never the in-memory test double) and
    /// the PostgreSQL store are what the PUT path resolves.
    /// </summary>
    [Fact]
    public void EveryRegisteredAdapter_HasACurrentPlanCoverageSource_AndTheRealDeclarationGuardIsComposed()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        var adapters = services.GetRequiredService<OrqentraApi.Connectors.Framework.IConnectorAdapterResolver>();
        var planSources = services.GetRequiredService<
            OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorCurrentPlanCoverageSourceResolver>();

        planSources.Should().BeOfType<OrqentraApi.Connectors.Framework.EventTypeCoverage.ConnectorCurrentPlanCoverageSourceResolver>()
            .Which.RegisteredIdentities.Should().BeEquivalentTo(adapters.RegisteredIdentities);
        foreach (var identity in adapters.RegisteredIdentities)
            planSources.TryResolve(identity, out var source).Should().BeTrue("{0} must have a current-plan source", identity);

        services.GetRequiredService<OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorDeclarationReplacement>()
            .Should().BeOfType<OrqentraApi.Connectors.Framework.EventTypeCoverage.ConnectorDeclarationReplacementService>();
        services.GetRequiredService<OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorDeclarationStore>()
            .Should().BeOfType<OrqentraApi.Connectors.PostgresConnectorRepository>();
    }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1d. The fleet coverage preflight's read-only scan composition is the host's: the same
    /// identities, each served by the same plan-source TYPE, and exactly one per registered connector adapter — so the
    /// preflight can never judge a connector by a plan the runtime would not run.
    /// </summary>
    [Fact]
    public void TheFleetCoverageScanComposition_IsTheHostsPlanSources_OnePerRegisteredAdapter()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        var adapters = services.GetRequiredService<OrqentraApi.Connectors.Framework.IConnectorAdapterResolver>();
        var hostSources = services.GetServices<OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorCurrentPlanCoverageSource>()
            .ToList();
        var scan = OrqentraApi.Connectors.ConnectorCurrentPlanReadOnlyScan.Compose(
            new OrqentraApi.Tests.Connectors.InMemoryOdooDiscoveryRepository());

        hostSources.Select(s => s.SourceSystem).Should().OnlyHaveUniqueItems()
            .And.BeEquivalentTo(adapters.RegisteredIdentities, "exactly one plan source per registered adapter");
        scan.RegisteredIdentities.Should().BeEquivalentTo(adapters.RegisteredIdentities);
        foreach (var host in hostSources)
        {
            scan.TryResolve(host.SourceSystem, out var scanned).Should().BeTrue();
            scanned!.GetType().Should().Be(host.GetType(), "{0}: the scan uses the production plan source", host.SourceSystem);
        }
    }

    [Fact]
    public void BusinessCentral_IsComposedAsASecondAdapter_UnderOneIdentity()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        var adapters = services.GetRequiredService<OrqentraApi.Connectors.Framework.IConnectorAdapterResolver>();
        var providers = services.GetRequiredService<
            OrqentraApi.Connectors.Framework.Configuration.IConnectorConfigurationProviderResolver>();

        adapters.RegisteredIdentities.Should().Equal("dynamics365_business_central", "odoo");
        providers.RegisteredIdentities.Should().Equal("dynamics365_business_central", "odoo");

        const string identity = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralSourceIdentity.SourceSystem;

        var builder = services.GetRequiredService<IConnectorRuntimeConfigurationBuilder<
            OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralRuntimeConfiguration>>();
        services.GetRequiredService<IConnectorExecutionEligibilityService<
            OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralRuntimeConfiguration>>()
            .Should().NotBeNull();

        builder.SourceSystem.Should().Be(identity);
        adapters.Resolve(identity).Descriptor.SourceSystem.Should().Be(identity);
        providers.Resolve(identity).SourceSystem.Should().Be(identity);
        providers.Resolve(identity).Definition.SourceSystem.Should().Be(identity);
    }

    /// <summary>
    /// BUSINESS CENTRAL DISCOVERY IN THE REAL GRAPH (S4).
    ///
    /// The operational orchestrator closed over Business Central discovery resolves to the generic
    /// implementation, its executor is the production Business Central executor under the same identity,
    /// exactly ONE Business Central discovery-read provider is registered, and the adapter declares
    /// exactly Test Connection and Discovery — all resolved from the production composition.
    /// </summary>
    [Fact]
    public void BusinessCentralDiscovery_IsComposedOnTheOperationalBoundary_WithExactlyOneReadProvider()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        const string identity = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralSourceIdentity.SourceSystem;

        services.GetRequiredService<IConnectorOperationOrchestrator<
                OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralRuntimeConfiguration,
                OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryRequest,
                OrqentraApi.Connectors.Framework.ConnectorDiscoveryOutcome>>()
            .Should().BeOfType<ConnectorOperationOrchestrator<
                OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralRuntimeConfiguration,
                OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryRequest,
                OrqentraApi.Connectors.Framework.ConnectorDiscoveryOutcome>>();

        var executor = services.GetRequiredService<IConnectorOperationExecutor<
            OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralRuntimeConfiguration,
            OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryRequest,
            OrqentraApi.Connectors.Framework.ConnectorDiscoveryOutcome>>();
        executor.Should().BeOfType<OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryExecutor>();
        executor.SourceSystem.Should().Be(identity);

        services.GetServices<OrqentraApi.Connectors.Framework.Reads.IConnectorDiscoveryReadProvider>()
            .Where(p => p.SourceSystem == identity)
            .Should().ContainSingle("one Business Central discovery-read provider, never a duplicate")
            .Which.Should().BeOfType<OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryReadProvider>();

        services.GetRequiredService<OrqentraApi.Connectors.Framework.Reads.IConnectorDiscoveryReadProviderResolver>()
            .RegisteredIdentities.Should().Equal("dynamics365_business_central", "odoo");

        services.GetRequiredService<OrqentraApi.Connectors.Framework.IConnectorAdapterResolver>()
            .Resolve(identity).Descriptor.Capabilities.Should().Be(
                OrqentraApi.Connectors.Framework.ConnectorCapabilities.TestConnection
                | OrqentraApi.Connectors.Framework.ConnectorCapabilities.Discovery
                | OrqentraApi.Connectors.Framework.ConnectorCapabilities.Sync
                | OrqentraApi.Connectors.Framework.ConnectorCapabilities.IncrementalSync);
    }

    // ── ITEM 11, O3c — EVERY REACHABLE CONNECTOR DISPATCH TAKES THE GENERIC BOUNDARY ──

    /// <summary>
    /// ITEM 11, O3c — THE COMPOSITION-LEVEL STATEMENT THE THREE CUTOVERS ADD UP TO.
    ///
    /// Asserted against the REAL graph, not a test factory's substituted one: the web-application fixture
    /// deliberately removes <c>OdooModelSyncOrchestrator</c> and swaps in in-memory doubles, so resolving it
    /// there would prove nothing about production. Here the executors are resolved from
    /// <c>AddOrqentraApiServices</c> itself.
    ///
    /// THE DEPENDENCY SET IS WHAT MAKES THE CLAIM TRUE. An executor that holds
    /// <see cref="IConnectorRawEventDispatcher"/> and NO <see cref="IHttpClientFactory"/> cannot dispatch
    /// anywhere else — it has nothing to open a connection with.
    /// </summary>
    [Fact]
    public void EveryReachableConnectorDispatchPath_ResolvesTheGenericDispatcher()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        services.GetRequiredService<OdooModelSyncOrchestrator>().Should().NotBeNull(
            "modern Odoo Sync is composed by production DI");

        // Backfill is registered behind its operation-executor interface, so it is resolved that way.
        services.GetRequiredService<IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>>()
            .Should().BeOfType<OdooBackfillExecutor>("Odoo Backfill is composed by production DI");

        foreach (var executor in new[]
                 {
                     typeof(OdooModelSyncOrchestrator),                                    // O3c
                     typeof(OdooBackfillExecutor),                                         // O3b
                     typeof(OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralSyncExecutor),
                 })
        {
            var parameters = executor.GetConstructors().Single().GetParameters();

            parameters.Should().ContainSingle(
                p => p.ParameterType == typeof(IConnectorRawEventDispatcher),
                $"{executor.Name} dispatches through the shared boundary");

            parameters.Should().NotContain(
                p => p.ParameterType == typeof(IHttpClientFactory),
                $"{executor.Name} holds no HTTP client, so it cannot open its own ingest connection");
        }
    }

    /// <summary>
    /// EXACTLY ONE GENERIC DISPATCHER REGISTRATION. A second would let two connectors disagree about the
    /// destination, the deadline or the acknowledgement rule while every behavioural test still passed.
    /// </summary>
    [Fact]
    public void TheGenericDispatcher_IsRegisteredExactlyOnce()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetServices<IConnectorRawEventDispatcher>()
            .Should().ContainSingle("one boundary, one set of delivery rules")
            .Which.Should().BeOfType<ConnectorRawEventDispatcher>();
    }

    /// <summary>
    /// ITEM 11, O4 — ODOO'S OWN INGEST CLIENT IS ABSENT FROM THE REAL PRODUCTION GRAPH.
    ///
    /// HISTORICAL CONTEXT. At O3c completion, before O4, this test asserted the OPPOSITE. Odoo's own
    /// <c>odoo-ingest</c> client and <c>OdooTransport.SendIngestAsync</c> still had exactly one production
    /// reference — the unreachable legacy <c>RunMockSyncAsync</c> on <c>OdooConnectorService</c> — so the
    /// registration survived deliberately and this test recorded WHY, instead of leaving a future reader to
    /// assume it had been overlooked.
    ///
    /// O4 SUBSEQUENTLY RETIRED THAT DEAD LEGACY PATH, and the registration went with it: a named client that
    /// nothing resolves is O3a's silent-default hazard. So the assertion is INVERTED rather than deleted, and
    /// it is still made against <c>AddOrqentraApiServices</c> itself — the real graph — not a fixture. The
    /// positive control beside the absence is what makes this a proof rather than a statement about an empty
    /// container.
    /// </summary>
    [Fact]
    public void OdoosLegacyIngestClient_IsGoneFromTheProductionGraph()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();
        var clients = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>();

        clients.CreateClient("odoo-ingest").Timeout
            .Should().NotBe(Timeout.InfiniteTimeSpan,
                "an unregistered name yields HttpClient's default, not the retired O2b posture");

        // POSITIVE CONTROL: the generic ingest client IS registered, in this same real graph.
        clients.CreateClient(ConnectorRawEventDispatcher.ClientName).Timeout
            .Should().Be(Timeout.InfiniteTimeSpan, "the dispatcher owns the only dispatch deadline");
    }

    /// <summary>
    /// AC-0: the registration catalog, resolved from the REAL production graph (no test host, no adapter replacement),
    /// contains exactly the two production adapters — never a test double, never a blueprint connector.
    /// </summary>
    [Fact]
    public void TheRegistrationCatalog_IsExactlyTheProductionAdapters()
    {
        using var provider = BuildProductionProvider();
        using var scope = provider.CreateScope();

        var catalog = scope.ServiceProvider.GetRequiredService<OrqentraApi.Connectors.ConnectorTypeCatalog>().List();

        catalog.Select(c => c.SourceSystem).Should().Equal("dynamics365_business_central", "odoo");
        scope.ServiceProvider.GetRequiredService<OrqentraApi.Connectors.Framework.IConnectorAdapterResolver>()
            .RegisteredIdentities.Should().Equal(catalog.Select(c => c.SourceSystem), "every registered adapter is offered, nothing else");
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static ServiceProvider BuildProductionProvider()
        => BuildProductionServices().BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });

    private static ServiceCollection BuildProductionServices()
    {
        var services = new ServiceCollection();

        // Host-supplied services only. WebApplication.CreateBuilder registers these; an application
        // never registers them for itself, so supplying them here is completing the host, not
        // rewriting the application graph.
        services.AddSingleton<IWebHostEnvironment>(CompositionHostEnvironment.Instance);
        services.AddSingleton<IHostEnvironment>(CompositionHostEnvironment.Instance);
        services.AddLogging();

        // MVC's own internals take a DiagnosticListener/DiagnosticSource, which the WEB HOST
        // registers - not the application. Without them ValidateOnBuild fails on framework
        // descriptors (ControllerActionInvokerProvider and friends) and the gate would be reporting
        // an incomplete host rather than a defect in this graph.
        var diagnosticListener = new DiagnosticListener("Microsoft.AspNetCore");
        services.AddSingleton(diagnosticListener);
        services.AddSingleton<DiagnosticSource>(diagnosticListener);

        var configuration = SafeConfiguration();
        services.AddSingleton<IConfiguration>(configuration);

        // THE production pipeline. Everything below this line came from Program.cs's own call.
        services.AddOrqentraApiServices(configuration);

        return services;
    }

    /// <summary>
    /// Configuration that satisfies every startup guard and reaches nothing.
    ///
    /// The PostgreSQL host is port 1 on loopback and names <c>orqentra_api</c>, because the startup
    /// guard rejects the privileged schema owner and a fixture must never model a configuration the
    /// runtime forbids. Vault points at an unreachable address. The RSA key is REAL — the startup
    /// guard parses the PEM, and a fake one would fail for the wrong reason.
    /// </summary>
    private static IConfiguration SafeConfiguration()
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=orqentra_composition_never_dialled;" +
                    "Username=orqentra_api;Password=not-used;",
                ["Jwt:PublicKey"] = CompositionKeys.PublicKeyPem,
                ["Jwt:Issuer"] = "orqentra-iam-composition-test",
                ["Vault:Address"] = "http://127.0.0.1:1",
                ["Vault:EnvironmentSegment"] = "development",
                // Item 12, S5a — required IAM service-token edge; TEST values that reach nothing.
                ["IamServiceToken:BaseUrl"] = ApiWebApplicationFactory.UnusedTestIamBaseUrl,
                ["IamServiceToken:ClientId"] = ApiWebApplicationFactory.TestServicePrincipalClientId,
                ["IamServiceToken:ClientSecret"] = ApiWebApplicationFactory.TestServicePrincipalClientSecret,
            })
            .Build();

    private static List<Type> DiscoverControllers()
        => typeof(OrqentraApiServiceRegistration).Assembly
            .GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && typeof(ControllerBase).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Every service type the API itself registers, minus the ones a HOST owns.
    ///
    /// Open generics are skipped because there is no closed type to resolve, and framework
    /// registrations (MVC, authentication, options, logging, HTTP clients) are skipped because they
    /// are not this application's composition — filtering to the OrqentraApi namespace is what makes
    /// the sweep about THIS graph.
    /// </summary>
    private static List<Type> ApplicationServiceTypes()
        => BuildProductionServices()
            .Where(d => !d.ServiceType.IsGenericTypeDefinition)
            .Select(d => d.ServiceType)
            .Where(t => t.FullName != null
                     && t.FullName.StartsWith("OrqentraApi.", StringComparison.Ordinal))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

    private static Exception Innermost(Exception ex)
        => ex.InnerException is null ? ex : Innermost(ex.InnerException);
}

/// <summary>A real RSA public key, generated once — the startup guard parses it for real.</summary>
internal static class CompositionKeys
{
    private static readonly RSA Rsa = RSA.Create(2048);
    public static readonly string PublicKeyPem = Rsa.ExportSubjectPublicKeyInfoPem();
}

/// <summary>
/// The hosting environment WebApplication.CreateBuilder would supply. ApplicationName must be the
/// API assembly's name, or MVC's application-part discovery finds no controllers — which would make
/// the controller sweep pass vacuously.
/// </summary>
internal sealed class CompositionHostEnvironment : IWebHostEnvironment
{
    public static readonly CompositionHostEnvironment Instance = new();

    public string ApplicationName { get; set; } =
        typeof(OrqentraApiServiceRegistration).Assembly.GetName().Name!;

    public string EnvironmentName { get; set; } = Environments.Production;
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public string WebRootPath { get; set; } = AppContext.BaseDirectory;

    public IFileProvider ContentRootFileProvider { get; set; } =
        new PhysicalFileProvider(AppContext.BaseDirectory);

    public IFileProvider WebRootFileProvider { get; set; } =
        new PhysicalFileProvider(AppContext.BaseDirectory);
}
