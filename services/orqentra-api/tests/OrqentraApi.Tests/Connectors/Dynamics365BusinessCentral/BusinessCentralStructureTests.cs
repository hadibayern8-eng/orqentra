using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S1 — STRUCTURAL guarantees. Each protects a property a behavioural test could
/// keep passing while it quietly eroded: one identity literal, no secret on the runtime path, no
/// network code before the network slice, no source branch in generic registration, and an Odoo
/// descriptor that did not move.
/// </summary>
public sealed class BusinessCentralStructureTests
{
    private const string BusinessCentralFolder = "src/OrqentraApi/Connectors/Dynamics365BusinessCentral";

    private static readonly Assembly Api = typeof(ConnectorService).Assembly;

    // ── One identity, one constant ────────────────────────────────────────────

    [Fact]
    public void TheCanonicalIdentityLiteral_AppearsInExactlyOneProductionFile()
    {
        var files = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "src/OrqentraApi"), "*.cs", SearchOption.AllDirectories)
            .Where(path => StripComments(File.ReadAllText(path))
                .Contains("\"dynamics365_business_central\"", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        files.Should().Equal(["BusinessCentralSourceIdentity.cs"],
            "every consumer reads BusinessCentralSourceIdentity.SourceSystem; a second literal is " +
            "a second identity waiting to drift");
        BusinessCentralSourceIdentity.SourceSystem.Should().Be("dynamics365_business_central");
    }

    [Fact]
    public void NoProductionType_IsNamedMerelyDynamics365()
    {
        Api.GetTypes()
            .Where(t => t.Name.StartsWith("Dynamics365", StringComparison.Ordinal))
            .Select(t => t.FullName)
            .Should().BeEmpty("Dynamics 365 is a product family; this connector is Business Central");
    }

    [Fact]
    public void TheBusinessCentralNamespace_HoldsExactlyTheS1Types()
    {
        var types = Api.GetTypes()
            .Where(t => t.Namespace == "OrqentraApi.Connectors.Dynamics365BusinessCentral"
                        && !t.IsNested && !t.Name.Contains('<'))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        types.Should().Equal(
            "BusinessCentralConfigurationProvider",
            "BusinessCentralConfigurationRules",
            "BusinessCentralConnectorAdapter",
            "BusinessCentralRuntimeConfiguration",
            "BusinessCentralRuntimeConfigurationBuilder",
            "BusinessCentralSourceIdentity");
    }

    // ── The runtime path carries no secret ───────────────────────────────────

    [Fact]
    public void TheRuntimeConfiguration_CarriesOnlyTheApprovedNonSecretFacts()
    {
        var properties = typeof(BusinessCentralRuntimeConfiguration)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.Name != "EqualityContract")
            .ToList();

        properties.Select(p => p.Name).Should().BeEquivalentTo(
            "OrganizationId", "ConnectorId", "EntraTenantId", "ClientId", "EnvironmentName",
            "CompanyId", "SyncSalesOrders", "SyncInventoryLedgerEntries", "InitialLookbackDays",
            "CredentialReference", "ConfigurationRevision");

        foreach (var forbidden in new[] { "secret", "token", "password", "apikey", "url", "uri", "endpoint", "host" })
        {
            properties.Should().NotContain(p => p.Name.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                "the runtime configuration must never carry '{0}'", forbidden);
        }

        properties.Should().NotContain(p => p.PropertyType == typeof(ConnectorRecord));
        properties.Should().NotContain(p => (p.PropertyType.Namespace ?? "").StartsWith("System.Net", StringComparison.Ordinal));
    }

    [Fact]
    public void TheRuntimeBuilder_IsPure()
    {
        var builder = typeof(BusinessCentralRuntimeConfigurationBuilder);

        builder.GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Should().BeEmpty("a pure projection needs nothing injected");
        builder.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Should().BeEmpty("a pure projection holds no state");

        var source = StripComments(ReadBusinessCentral("BusinessCentralRuntimeConfigurationBuilder.cs"));
        foreach (var forbidden in new[]
                 {
                     "HttpClient", "IHttpClientFactory", "ISecretStore", "IConnectorConfigurationRepository",
                     "IConnectorRepository", "IConnectorExecutionEligibilityService", "GetOwnershipRowAsync",
                     "TryMarkConfigurationVerifiedAsync", "ConnectorVerificationCandidate", "ConnectorRecord",
                     "GetSecretAsync",
                 })
        {
            source.Should().NotContain(forbidden, "the builder must never reference {0}", forbidden);
        }
    }

    [Fact]
    public void TheConfigurationProvider_IsPure()
    {
        typeof(BusinessCentralConfigurationProvider).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Should().BeEmpty();

        var source = StripComments(ReadBusinessCentral("BusinessCentralConfigurationProvider.cs"));
        foreach (var forbidden in new[] { "ISecretStore", "IConnectorRepository", "IConnectorConfigurationRepository", "HttpClient" })
            source.Should().NotContain(forbidden);
    }

    // ── The adapter declares exactly what S1 implements: nothing ─────────────

    [Fact]
    public void TheAdapter_DeclaresTheExactS1Descriptor_AndOverridesNoOperation()
    {
        var adapter = new BusinessCentralConnectorAdapter();
        var descriptor = adapter.Descriptor;

        descriptor.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        descriptor.ConnectorType.Should().Be("erp");
        descriptor.Capabilities.Should().Be(ConnectorCapabilities.None,
            "TestConnection, Discovery, Sync, IncrementalSync, Polling, Backfill, Webhook and " +
            "GrpcStreaming all become live only in the slice that implements them");
        descriptor.SupportedAuthMethods.Should().BeEquivalentTo(["oauth2"]);
        descriptor.SupportedTransportModes.Should().BeEquivalentTo(["polling"]);

        typeof(BusinessCentralConnectorAdapter)
            .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.EndsWith("CoreAsync", StringComparison.Ordinal))
            .Should().BeEmpty("an operation that is not declared must not be implemented either");

        typeof(BusinessCentralConnectorAdapter).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Should().BeEmpty("the S1 adapter reaches nothing");
    }

    [Fact]
    public void TheBusinessCentralNamespace_ContainsNoNetworkCode()
    {
        var files = Directory.EnumerateFiles(Path.Combine(RepoRoot(), BusinessCentralFolder), "*.cs").ToList();

        files.Should().HaveCount(6, "anti-vacuity: the guard must actually find the S1 files");

        foreach (var file in files)
        {
            // RAW text on purpose: stripping // comments would also strip "https://".
            var text = File.ReadAllText(file);
            foreach (var forbidden in new[]
                     {
                         "HttpClient", "IHttpClientFactory", "HttpMessageHandler", "HttpRequestMessage",
                         "System.Net", "microsoftonline", "businesscentral.dynamics", "http://", "https://",
                         "WebRequest", "TcpClient", "Socket",
                     })
            {
                text.Should().NotContain(forbidden,
                    "{0} must hold no network code in S1 — OAuth and the API client are S2",
                    Path.GetFileName(file));
            }
        }

        var networkTypes = Api.GetTypes()
            .Where(t => t.Namespace == "OrqentraApi.Connectors.Dynamics365BusinessCentral")
            .SelectMany(t => t.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                .Select(f => f.FieldType)
                .Concat(t.GetConstructors().SelectMany(c => c.GetParameters()).Select(p => p.ParameterType)))
            .Where(type => (type.Namespace ?? "").StartsWith("System.Net", StringComparison.Ordinal))
            .ToList();

        networkTypes.Should().BeEmpty();
    }

    // ── Generic registration stays generic ────────────────────────────────────

    [Fact]
    public void ConnectorService_ContainsNoSourceSystemBranch()
    {
        var source = StripComments(File.ReadAllText(Path.Combine(
            RepoRoot(), "src/OrqentraApi/Connectors/ConnectorService.cs")));

        // Anti-vacuity: the consistency rule must be present for its absence of branches to mean anything.
        source.Should().Contain("AssertConsistentWithAdapter");
        source.Should().Contain("DescriptorFor");

        foreach (var forbidden in new[] { "odoo", "Odoo", "dynamics365", "business_central", "BusinessCentral" })
        {
            source.Should().NotContain(forbidden,
                "registration consistency is driven by the adapter descriptor, never by naming a source");
        }
    }

    [Fact]
    public void RegistrationValidation_AcquiredNoNewDependency()
    {
        typeof(ConnectorService).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Select(p => p.ParameterType).Should().Equal(
                typeof(IConnectorRepository),
                typeof(IConnectorAdapterResolver),
                typeof(IConfiguration),
                typeof(ILogger<ConnectorService>));
    }

    [Fact]
    public void TheUpdateVocabulary_IsExactlyTheRegistrationContract()
    {
        static IEnumerable<string?> AllowedValuesOf(string property)
            => typeof(RegisterConnectorRequest).GetProperty(property)!
                .GetCustomAttribute<AllowedValuesAttribute>()!.Values.Select(v => v as string);

        ConnectorService.ContractAuthMethods.Should().Equal(AllowedValuesOf(nameof(RegisterConnectorRequest.AuthMethod)));
        ConnectorService.ContractTransportModes.Should().Equal(AllowedValuesOf(nameof(RegisterConnectorRequest.TransportMode)));
    }

    [Fact]
    public void TheOdooDescriptor_IsUnchanged()
    {
        var descriptor = OdooAdapter().Descriptor;

        descriptor.SourceSystem.Should().Be("odoo");
        descriptor.ConnectorType.Should().Be("erp");
        descriptor.Capabilities.Should().Be(
            ConnectorCapabilities.TestConnection | ConnectorCapabilities.Discovery
            | ConnectorCapabilities.Sync | ConnectorCapabilities.IncrementalSync
            | ConnectorCapabilities.Backfill | ConnectorCapabilities.Polling);
        descriptor.SupportedAuthMethods.Should().BeNull("Odoo keeps the unchecked compatibility default in S1");
        descriptor.SupportedTransportModes.Should().BeNull();
    }

    [Fact]
    public void NoProductionConstructor_TakesASingleAdapterOrProvider()
    {
        var offenders = Api.GetTypes()
            .Where(t => t.IsClass)
            .SelectMany(t => t.GetConstructors().SelectMany(c => c.GetParameters())
                .Where(p => p.ParameterType == typeof(IConnectorAdapter)
                            || p.ParameterType == typeof(IConnectorConfigurationProvider))
                .Select(p => $"{t.FullName}({p.ParameterType.Name} {p.Name})"))
            .ToList();

        offenders.Should().BeEmpty(
            "with two adapters registered, a single-instance injection silently resolves whichever was " +
            "registered last; every consumer must go through a resolver");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static string ReadBusinessCentral(string fileName)
        => File.ReadAllText(Path.Combine(RepoRoot(), BusinessCentralFolder, fileName));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//.*?$", "", RegexOptions.Multiline);
    }
}
