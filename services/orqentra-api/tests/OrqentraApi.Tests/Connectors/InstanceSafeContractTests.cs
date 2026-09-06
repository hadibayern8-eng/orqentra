using System.Reflection;
using FluentAssertions;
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
        nameof(IOdooConnectorService.GetSyncHistoryAsync),
        // ConfigureAsync and GetConfigAsync were RETIRED in D5-B. They are absent rather than
        // excluded: configuration is no longer part of the Odoo execution contract at all.
    ];

    /// <summary>The two sanctioned legacy escape hatches, by name. Nothing else may resolve a sole instance.</summary>
    private static readonly string[] LegacyResolvers =
    [
        nameof(IOdooConnectorService.TryResolveSoleConnectorIdAsync),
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

            var connectorIdParam = method!.GetParameters()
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
            var connectorIdParam = method.GetParameters()
                .SingleOrDefault(p => p.Name is "connectorId");

            connectorIdParam.Should().NotBeNull(
                $"{serviceType.Name}.{method.Name} is instance-addressed");
            connectorIdParam!.ParameterType.Should().Be<Guid>();
            connectorIdParam.HasDefaultValue.Should().BeFalse();
        }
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

        // Exactly the two sanctioned ones, and both say "Sole" out loud in their names so a caller
        // cannot reach sole-instance behaviour without visibly asking for it.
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
        schedulerSource.Should().Contain("SyncNowAsync(\n                connector.OrganizationId, connectorId,",
            "the scheduler must pass the connector id it enumerated — passing only the organization " +
            "is the defect that made one instance sync twice while another never synced");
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
