using System.Diagnostics;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using Xunit;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Tests.Composition;

/// <summary>
/// COMPOSITION PROOF FOR THE OPEN-GENERIC OPERATIONAL ORCHESTRATOR.
///
/// WHY THIS FILE EXISTS SEPARATELY FROM ProductionCompositionTests.
///
/// That suite sweeps every registration and resolves it from a request scope, but it deliberately
/// skips generic type DEFINITIONS — there is no closed type to resolve. <c>ValidateOnBuild</c> has
/// the same blind spot for the same reason. So the production registration
/// <c>AddScoped(typeof(IConnectorOperationOrchestrator&lt;,,&gt;), …)</c> would otherwise receive NO
/// composition coverage at all: a wrong lifetime, a mistyped implementation pair or a constructor
/// the container cannot satisfy would all pass silently until the first live consumer requested a
/// closed form — which is precisely the moment a cutover slice must not discover a wiring defect.
///
/// This closes that gap by supplying a TEST-LOCAL executor, which is the only missing piece of a
/// closed form. No production executor exists in this foundation and none may: registering one here
/// would be a live consumer wearing a test's clothes.
///
/// THE GRAPH IS THE PRODUCTION GRAPH. <c>AddOrqentraApiServices</c> is called exactly as
/// <c>Program.cs</c> calls it; the only addition is the test executor. Nothing is contacted:
/// PostgreSQL is a never-dialled address and Vault is unreachable — constructing a service is not
/// using it.
/// </summary>
public sealed class OperationalExecutionCompositionTests
{
    private sealed class ProbeRequest;

    private sealed class ProbeResult;

    /// <summary>
    /// A test-local executor, the one piece the container needs to close the open generic. It is
    /// never invoked here: this suite proves WIRING, not behaviour.
    /// </summary>
    private sealed class ProbeExecutor
        : IConnectorOperationExecutor<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>
    {
        // Runtime Event-Type H1b: a test double that dispatches no connector event.
        public Task<ConnectorRunPlan<ProbeRequest>> FreezePlanAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration, ProbeRequest request,
            CancellationToken ct = default)
            => Task.FromResult(ConnectorRunPlan<ProbeRequest>.NonEmitting(request));

        public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

        public Task<ProbeResult> ExecuteAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            ProbeRequest request, ConnectorEventTypeFence fence, CancellationToken ct = default)
            => Task.FromResult(new ProbeResult());
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();

        // Host-supplied services only — completing the host, not rewriting the application graph.
        services.AddSingleton<IWebHostEnvironment>(CompositionHostEnvironment.Instance);
        services.AddSingleton<IHostEnvironment>(CompositionHostEnvironment.Instance);
        services.AddLogging();

        var diagnosticListener = new DiagnosticListener("Microsoft.AspNetCore");
        services.AddSingleton(diagnosticListener);
        services.AddSingleton<DiagnosticSource>(diagnosticListener);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=orqentra_composition_never_dialled;" +
                    "Username=orqentra_api;Password=not-used;",
                ["Jwt:PublicKey"] = CompositionKeys.PublicKeyPem,
                ["Jwt:Issuer"] = "orqentra-iam-composition-test",
                ["Vault:Address"] = "http://127.0.0.1:1",
                ["Vault:EnvironmentSegment"] = "development",
            })
            .Build();
        services.AddSingleton<IConfiguration>(configuration);

        // THE production pipeline, including the open-generic orchestrator registration.
        services.AddOrqentraApiServices(configuration);

        // The ONLY addition: a test executor, so a closed form exists to resolve.
        services.AddScoped<
            IConnectorOperationExecutor<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>,
            ProbeExecutor>();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
    }

    [Fact]
    public void TheOpenGenericOrchestrator_ClosesAndResolvesFromARequestScope()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var orchestrator = scope.ServiceProvider
            .GetRequiredService<
                IConnectorOperationOrchestrator<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>>();

        orchestrator.Should().BeOfType<
            ConnectorOperationOrchestrator<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>>(
            "the open-generic registration must close onto the framework implementation, not a " +
            "source-specific one");
    }

    /// <summary>
    /// SCOPED, and it must be. The orchestrator composes
    /// <c>IConnectorExecutionEligibilityService&lt;&gt;</c>, which composes the SCOPED configuration
    /// repository. A singleton here would be the captive-dependency defect D3C-C shipped — and
    /// <c>ValidateScopes</c> is what makes that throw rather than silently share one tenant's
    /// repository across every request.
    /// </summary>
    [Fact]
    public void TwoScopes_GetDifferentOrchestrators()
    {
        using var provider = BuildProvider();

        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        var a = first.ServiceProvider.GetRequiredService<
            IConnectorOperationOrchestrator<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>>();
        var b = second.ServiceProvider.GetRequiredService<
            IConnectorOperationOrchestrator<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>>();

        a.Should().NotBeSameAs(b, "the orchestrator is scoped, like everything beneath it");
    }

    [Fact]
    public void OneScope_GetsOneOrchestrator()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var a = scope.ServiceProvider.GetRequiredService<
            IConnectorOperationOrchestrator<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>>();
        var b = scope.ServiceProvider.GetRequiredService<
            IConnectorOperationOrchestrator<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>>();

        a.Should().BeSameAs(b);
    }

    /// <summary>
    /// The registration must be unreachable from the ROOT provider, which is what proves the
    /// lifetime is genuinely Scoped rather than merely declared so.
    /// </summary>
    [Fact]
    public void TheOrchestrator_CannotBeResolvedFromTheRootProvider()
    {
        using var provider = BuildProvider();

        var act = () => provider.GetRequiredService<
            IConnectorOperationOrchestrator<OdooRuntimeConfiguration, ProbeRequest, ProbeResult>>();

        act.Should().Throw<InvalidOperationException>(
            "resolving a scoped service from the root is exactly the captive-dependency shape " +
            "ValidateScopes exists to refuse");
    }

    /// <summary>
    /// THE FOUNDATION'S DEFINING PROPERTY, PROVEN AT THE COMPOSITION ROOT.
    ///
    /// The composition root must name exactly the executors whose operations have been cut over.
    /// The foundation slice asserted this set was empty; the discovery cutover made it a
    /// single-entry exact set. A sync or backfill cutover that registered an executor without
    /// updating this list fails here, which is how the ledger stays honest.
    /// </summary>
    [Fact]
    public void ProductionRegistersExactlyTheMigratedExecutors()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWebHostEnvironment>(CompositionHostEnvironment.Instance);
        services.AddSingleton<IHostEnvironment>(CompositionHostEnvironment.Instance);
        services.AddLogging();
        var diagnosticListener = new DiagnosticListener("Microsoft.AspNetCore");
        services.AddSingleton(diagnosticListener);
        services.AddSingleton<DiagnosticSource>(diagnosticListener);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=orqentra_composition_never_dialled;" +
                    "Username=orqentra_api;Password=not-used;",
                ["Jwt:PublicKey"] = CompositionKeys.PublicKeyPem,
                ["Jwt:Issuer"] = "orqentra-iam-composition-test",
                ["Vault:Address"] = "http://127.0.0.1:1",
                ["Vault:EnvironmentSegment"] = "development",
            })
            .Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOrqentraApiServices(configuration);

        var executorRegistrations = services
            .Where(d => d.ServiceType.IsGenericType
                     && d.ServiceType.GetGenericTypeDefinition()
                        == typeof(IConnectorOperationExecutor<,,>))
            .ToList();

        executorRegistrations.Select(d => d.ImplementationType!.Name)
            .Should().BeEquivalentTo(
                new[]
                {
                    "OdooDiscoveryExecutor", "OdooSyncExecutor", "OdooBackfillExecutor",
                    "BusinessCentralDiscoveryExecutor",
                "BusinessCentralSyncExecutor",
                },
                "Odoo's three ordinary operations and Business Central discovery (S4) are the " +
                "registered executors; any further executor must update this ledger to register");

        executorRegistrations.Should().OnlyContain(d => d.Lifetime == ServiceLifetime.Scoped,
            "an executor composes scoped source dependencies; a singleton would be the " +
            "captive-dependency defect D3C-C shipped. This holds for OdooSyncExecutor too, whose " +
            "overlap lock is STATIC precisely so the executor itself need not be a singleton: a " +
            "singleton would capture a scoped secret store, history repository and health writer " +
            "for the application's lifetime");

        // Anti-vacuity: the orchestrator itself IS registered, so an empty executor set means
        // "nothing consumes it yet", not "the sweep looked at the wrong graph".
        services.Should().Contain(
            d => d.ServiceType == typeof(IConnectorOperationOrchestrator<,,>)
              && d.ImplementationType == typeof(ConnectorOperationOrchestrator<,,>)
              && d.Lifetime == ServiceLifetime.Scoped,
            "the open-generic orchestrator must be registered Scoped by the production pipeline");
    }
}
