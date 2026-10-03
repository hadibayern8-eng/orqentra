using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Scheduling;
using OrqentraApi.Health;
using OrqentraApi.Tests.Composition;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// STRUCTURAL GUARDS for the SI-3 scheduler runtime and D-SI-1. Behaviour is proven elsewhere
/// (<c>OdooSchedulerServiceTests</c> with fakes, <c>SchedulerRuntimeRlsTests</c> on disposable PostgreSQL); these pin
/// the shapes that make the behaviour structural: a fleet statement that can only return two identity columns of
/// enabled Odoo connectors, a dedicated identity the request graph cannot resolve, a scheduler that can only reach the
/// shared funnel, one ownership read that carries <c>enabled</c>, and Polling reported only when it can run.
/// </summary>
public sealed class SchedulerRuntimeStructureTests
{
    // ── The fleet statement ─────────────────────────────────────────────────────────────────

    [Fact]
    public void FleetQuery_ReturnsOnlyTheIdentityPair_OfEnabledOdooConnectors_InADeterministicOrder()
    {
        SchedulerDatabaseContract.FleetCandidatesSql.Should().Be(
            "SELECT c.organization_id, c.id FROM public.connectors c " +
            "WHERE c.source_system = @source_system AND c.enabled = true " +
            "ORDER BY c.organization_id, c.id");
        SchedulerDatabaseContract.FleetCandidatesSql.Should().NotContain("*");
        SchedulerDatabaseContract.OdooSourceSystem.Should().Be("odoo");

        // The bound value is the server constant and nothing else.
        var leadership = Source("Connectors", "Scheduling", "PostgresSchedulerFleetAuthority.cs");
        leadership.Should().Contain(
            "cmd.Parameters.AddWithValue(\"source_system\", NpgsqlDbType.Text, SchedulerDatabaseContract.OdooSourceSystem);");
        Regex.Matches(leadership, @"AddWithValue\(""source_system""").Count.Should().Be(1);
        typeof(ISchedulerLeadership).GetMethod(nameof(ISchedulerLeadership.EnumerateOdooCandidatesAsync))!
            .GetParameters().Select(p => p.ParameterType).Should().Equal([typeof(CancellationToken)],
                "no caller can choose the source system, the tenant or the filter");
        typeof(SchedulerCandidate).GetProperties().Select(p => p.Name).Should().BeEquivalentTo(["OrganizationId", "ConnectorId"]);
    }

    [Fact]
    public void LeaderLock_IsSessionLevel_OnTheDedicatedConnection_WithAServerOwnedKey_AndNoPool()
    {
        SchedulerDatabaseContract.TryLeaderLockSql.Should().Be("SELECT pg_try_advisory_lock(@ns, @key)");
        SchedulerDatabaseContract.LeaderUnlockSql.Should().Be("SELECT pg_advisory_unlock(@ns, @key)");
        SchedulerDatabaseContract.LeaderLockNamespace.Should().Be(1_330_795_859);
        SchedulerDatabaseContract.LeaderLockNamespace.Should().NotBe(
            OrqentraApi.Organizations.PostgresOrganizationRepository.NameLockNamespace);
        SchedulerDatabaseContract.OdooLeaderLockKey.Should().Be(1);

        var src = Source("Connectors", "Scheduling", "PostgresSchedulerFleetAuthority.cs");
        src.Should().NotContain("xact_lock", "a transaction-scoped lock would end before the tick does");
        src.Should().Contain("builder.Pooling = false;", "a session lock must never survive on a pooled connection");
        src.Should().Contain("return new PostgresSchedulerLeadership(conn);", "the lease owns the very connection that locked");
        src.Should().NotContain("GetConnectionString(\"Postgres\")", "no fallback to the API identity");
        Regex.Matches(src, @"OpenConnectionAsync").Count.Should().Be(2, "verification and leadership only");
    }

    [Fact]
    public void PostureStatement_IsByteForByteTheSi2ToolsStatement()
    {
        var tool = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "scheduler-db-credential.ps1"));
        var toolSql = Regex.Match(tool, "(?s)\\$PostureSql = @\"\\r?\\n(.*?)\\r?\\n\"@").Groups[1].Value
            .Replace("'$Role'", "'orqentra_scheduler'");
        toolSql.Should().NotBeEmpty("anti-vacuity: the SI-2 statement must be found");
        Normalize(SchedulerDatabaseContract.PostureSql).Should().Be(Normalize(toolSql));
        tool.Should().Contain($"$ExpectedPosture = '{SchedulerDatabaseContract.ExpectedPosture}'");
    }

    // ── The dedicated identity is outside the request graph ─────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheContainer_HoldsNoSchedulerAuthority_OnlyItsVerdict(bool pollingEnabled)
    {
        var services = ProductionServices(pollingEnabled);
        var forbidden = new[]
        {
            typeof(ISchedulerFleetAuthority), typeof(PostgresSchedulerFleetAuthority), typeof(ISchedulerLeadership),
            typeof(NpgsqlDataSource), typeof(NpgsqlConnection),
        };
        services.Select(d => d.ServiceType).Should().NotContain(forbidden);
        services.Count(d => d.ServiceType == typeof(SchedulerRuntimeStatus)).Should().Be(1);
        services.Any(d => d.ImplementationType == typeof(SchedulerReadinessProbe)).Should().Be(pollingEnabled,
            "the scheduler readiness probe exists only when polling is enabled");
    }

    [Fact]
    public void NoControllerOrRequestService_CanTakeTheSchedulerAuthority()
    {
        var allowed = new HashSet<Type> { typeof(OdooSchedulerService) };
        var schedulerTypes = new[] { typeof(ISchedulerFleetAuthority), typeof(ISchedulerLeadership), typeof(PostgresSchedulerFleetAuthority) };
        var offenders = typeof(OrqentraApiServiceRegistration).Assembly.GetTypes()
            .Where(t => !allowed.Contains(t) && t.Namespace != typeof(SchedulerDatabaseContract).Namespace)
            .SelectMany(t => t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .SelectMany(c => c.GetParameters()).Select(p => (t, p.ParameterType)))
            .Where(x => schedulerTypes.Contains(x.ParameterType)
                     || (x.ParameterType.IsGenericType && x.ParameterType.GetGenericArguments().Any(schedulerTypes.Contains)))
            .Select(x => x.t.FullName)
            .ToList();
        offenders.Should().BeEmpty();

        // Controllers may see the verdict at most — and only the connectors controller does (capabilities).
        typeof(OrqentraApiServiceRegistration).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .Where(t => t.GetConstructors().SelectMany(c => c.GetParameters())
                .Any(p => p.ParameterType.Namespace == typeof(SchedulerDatabaseContract).Namespace))
            .Should().Equal([typeof(OrqentraApi.Controllers.ConnectorsController)]);
    }

    [Fact]
    public void OnlyTheSchedulerReadsTheSchedulerConnectionString()
    {
        var src = Path.Combine(RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi");
        var readers = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"GetConnectionString\(SchedulerDatabaseContract\.ConnectionStringName\)|""ConnectionStrings:Scheduler""|GetConnectionString\(""Scheduler""\)|""[^""\n]*pg_try_advisory_lock|""orqentra_scheduler""|= 'orqentra_scheduler'"))
            .Select(f => Path.GetRelativePath(src, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        readers.Should().Equal(
            "Connectors/Scheduling/PostgresSchedulerFleetAuthority.cs",
            "Connectors/Scheduling/SchedulerDatabaseContract.cs");
    }

    // ── The scheduler reaches only the shared funnel ────────────────────────────────────────

    [Fact]
    public void TheScheduler_HoldsNoExecutionMachinery_AndMintsScheduledIntoTheSharedFunnel()
    {
        var parameterTypes = typeof(OdooSchedulerService).GetConstructors()
            .SelectMany(c => c.GetParameters()).Select(p => p.ParameterType).Distinct().ToList();
        foreach (var t in parameterTypes)
            t.Namespace.Should().NotBe("OrqentraApi.Connectors.Framework.Execution");
        parameterTypes.Should().NotContain(t =>
            t == typeof(OrqentraApi.Secrets.ISecretStore) || t == typeof(IConnectorRepository)
            || t.Name.Contains("Executor") || t.Name.Contains("Dispatcher") || t.Name.Contains("Eligibility")
            || t.Name.Contains("Resolver"));

        var scheduler = Source("Connectors", "Odoo", "OdooSchedulerService.cs");
        scheduler.Should().Contain("GetRequiredService<IOdooConnectorService>()");
        scheduler.Should().Contain("new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Scheduled }");
        scheduler.Should().Contain("provenance: ConnectorRequestProvenance.System");
        Regex.Matches(scheduler, @"GetRequiredService<").Count.Should().Be(1, "the scheduler resolves the shared funnel and nothing else");
        scheduler.Should().NotContain("Task.WhenAll", "candidates run sequentially under the held lock");
        scheduler.Should().NotContain("ISecretStore");

        // No HTTP surface can mint Scheduled.
        var controllers = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi", "Controllers"), "*.cs");
        foreach (var c in controllers)
            File.ReadAllText(c).Should().NotContain("ConnectorSyncTrigger.Scheduled", Path.GetFileName(c));
    }

    [Fact]
    public void BusinessCentral_HasNoScheduler_AndNoPolling()
    {
        var bc = Path.Combine(RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi", "Connectors", "Dynamics365BusinessCentral");
        Directory.EnumerateFiles(bc, "*Scheduler*").Should().BeEmpty();
        File.ReadAllText(Path.Combine(bc, "BusinessCentralConnectorAdapter.cs")).Should().NotContain("ConnectorCapabilities.Polling");
        typeof(OrqentraApiServiceRegistration).Assembly.GetTypes()
            .Where(t => typeof(BackgroundService).IsAssignableFrom(t) && t.Name.Contains("Scheduler"))
            .Should().Equal([typeof(OdooSchedulerService)]);
    }

    // ── D-SI-1: one ownership read carries `enabled`; the orchestrator decides it ───────────

    [Fact]
    public void TheOneOwnershipRead_SelectsEnabled_AndTheOrchestratorRefusesOnlyEmittingPlans_BeforeCoverage()
    {
        var repository = Source("Connectors", "PostgresConnectorRepository.cs");
        var ownership = Regex.Match(repository, @"(?s)SELECT c\.source_system,\s*c\.credential_ref,.*?FROM connectors c").Value;
        ownership.Should().Contain("c.enabled                                AS enabled");

        var eligibility = Source("Connectors", "Framework", "Execution", "ConnectorExecutionEligibilityService.cs");
        Regex.Matches(eligibility, @"configuration\.\w+Async\(").Count.Should().Be(1, "exactly one repository read: GetOwnershipRowAsync");
        eligibility.Should().Contain("enabled: row.Enabled == true");

        var orchestrator = Source("Connectors", "Framework", "Execution", "ConnectorOperationOrchestrator.cs");
        var emits = orchestrator.IndexOf("if (plan.Emits)", StringComparison.Ordinal);
        var disabled = orchestrator.IndexOf("if (!resolution.Enabled)", StringComparison.Ordinal);
        var coverage = orchestrator.IndexOf("await coverage.AdmitAsync(", StringComparison.Ordinal);
        var freeze = orchestrator.IndexOf("await executor.FreezePlanAsync(", StringComparison.Ordinal);
        var execute = orchestrator.IndexOf("await executor.ExecuteAsync(", StringComparison.Ordinal);
        new[] { freeze, emits, disabled, coverage, execute }.Should().BeInAscendingOrder();
        freeze.Should().BePositive();
        Regex.Matches(orchestrator, @"resolution\.Enabled").Count.Should().Be(1, "read once, at admission, never mid-run");
        Regex.Matches(orchestrator, @"await eligibility\.\w+Async\(").Count.Should().Be(1, "one gate call, one ownership read");

        typeof(OrqentraApi.Connectors.Framework.Execution.ConnectorDisabledException).IsSubclassOf(typeof(InvalidOperationException)).Should().BeFalse();
        typeof(OrqentraApi.Connectors.Framework.Execution.ConnectorDisabledException).IsSubclassOf(typeof(ArgumentException)).Should().BeFalse();
    }

    // ── Truthful Polling ────────────────────────────────────────────────────────────────────

    [Fact]
    public void Polling_IsReported_OnlyWhenDeclared_AndExecutable()
    {
        var odoo = ConnectorCapabilities.Sync | ConnectorCapabilities.Polling;
        ConnectorCapabilitiesResponse.EffectiveCapabilities(odoo, pollingExecutable: false)
            .HasFlag(ConnectorCapabilities.Polling).Should().BeFalse();
        ConnectorCapabilitiesResponse.EffectiveCapabilities(odoo, pollingExecutable: true)
            .HasFlag(ConnectorCapabilities.Polling).Should().BeTrue();
        ConnectorCapabilitiesResponse.EffectiveCapabilities(ConnectorCapabilities.Sync, pollingExecutable: true)
            .HasFlag(ConnectorCapabilities.Polling).Should().BeFalse("runtime state never ADDS Polling");
        ConnectorCapabilitiesResponse.EffectiveCapabilities(odoo, pollingExecutable: false)
            .Should().Be(ConnectorCapabilities.Sync, "every other flag is reported as declared");

        var status = new SchedulerRuntimeStatus();
        status.IsPollingExecutable("odoo").Should().BeFalse("a fresh process is Disabled");
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────

    private static string Normalize(string sql) => Regex.Replace(sql, @"\s+", " ").Trim();

    private static string Source(params string[] parts) => File.ReadAllText(
        Path.Combine([RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi", .. parts])).Replace("\r\n", "\n");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull();
        return dir!.FullName;
    }

    internal static ServiceCollection ProductionServices(bool pollingEnabled)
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
                ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=1;Database=never;Username=orqentra_api;Password=not-used;",
                ["Jwt:PublicKey"] = CompositionKeys.PublicKeyPem,
                ["Jwt:Issuer"] = "orqentra-iam-composition-test",
                ["Vault:Address"] = "http://127.0.0.1:1",
                ["Vault:EnvironmentSegment"] = "development",
                ["IamServiceToken:BaseUrl"] = ApiWebApplicationFactory.UnusedTestIamBaseUrl,
                ["IamServiceToken:ClientId"] = ApiWebApplicationFactory.TestServicePrincipalClientId,
                ["IamServiceToken:ClientSecret"] = ApiWebApplicationFactory.TestServicePrincipalClientSecret,
                ["Odoo:PollingEnabled"] = pollingEnabled ? "true" : "false",
            })
            .Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddOrqentraApiServices(configuration);
        return services;
    }
}
