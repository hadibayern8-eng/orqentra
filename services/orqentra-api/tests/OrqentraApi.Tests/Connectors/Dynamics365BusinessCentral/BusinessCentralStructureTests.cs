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
using OrqentraApi.Connectors.Framework.Execution;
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

        // Set equality, so the S1/S2 grouping below stays readable rather than ordinal-sorted.
        types.Should().BeEquivalentTo(
            // S1 — identity, configuration, registration
            "BusinessCentralConfigurationProvider",
            "BusinessCentralConfigurationRules",
            "BusinessCentralConnectorAdapter",
            "BusinessCentralRuntimeConfiguration",
            "BusinessCentralRuntimeConfigurationBuilder",
            "BusinessCentralSourceIdentity",
            // S2 — OAuth, client security, Test Connection
            "BusinessCentralAccessToken",
            "BusinessCentralApiClient",
            "BusinessCentralApiGuardHandler",
            "BusinessCentralConnectionTester",
            "BusinessCentralEndpointPolicy",
            "BusinessCentralHttpDeadlines",
            "BusinessCentralOutboundGuardHandler",
            "BusinessCentralOutboundOptions",
            "BusinessCentralOutboundPolicyException",
            "BusinessCentralResponseReader",
            "BusinessCentralSourceMessages",
            "BusinessCentralSourceResult",
            "BusinessCentralTokenClient",
            "BusinessCentralTokenGuardHandler",
            "BusinessCentralTokenResult");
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
    public void TheAdapter_DeclaresExactlyTestConnection_AndImplementsOnlyThat()
    {
        var descriptor = BusinessCentralTestData.Adapter().Descriptor;

        descriptor.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        descriptor.ConnectorType.Should().Be("erp");
        descriptor.Capabilities.Should().Be(ConnectorCapabilities.TestConnection,
            "S2 implements Test Connection and nothing else; Discovery, Sync, IncrementalSync, " +
            "Polling, Backfill, Webhook and GrpcStreaming become live only in their own slices");
        descriptor.SupportedAuthMethods.Should().BeEquivalentTo(["oauth2"]);
        descriptor.SupportedTransportModes.Should().BeEquivalentTo(["polling"]);

        // Exactly ONE override, matching exactly the one declared capability.
        typeof(BusinessCentralConnectorAdapter)
            .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.EndsWith("CoreAsync", StringComparison.Ordinal))
            .Select(m => m.Name)
            .Should().ContainSingle(
                "a declared capability must be implemented, and an undeclared one must not be")
            .Which.Should().Be("TestConnectionCoreAsync");
    }

    /// <summary>
    /// THE ADAPTER REACHES NOTHING ITSELF. Its single dependency is the generic orchestrator, which
    /// owns admission, the captured verification candidate, the compare-and-set and the audit pair.
    /// </summary>
    [Fact]
    public void TheAdapter_DependsOnlyOnTheGenericTestConnectionOrchestrator()
    {
        typeof(BusinessCentralConnectorAdapter).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Select(p => p.ParameterType).Should().Equal(
                typeof(IConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>));

        var source = StripComments(ReadBusinessCentral("BusinessCentralConnectorAdapter.cs"));
        foreach (var forbidden in new[]
                 {
                     "ISecretStore", "HttpClient", "IHttpClientFactory", "IConnectorHealthWriter",
                     "TryMarkConfigurationVerifiedAsync", "IConnectorConfigurationRepository",
                     "IConnectorRepository", "BusinessCentralTokenClient", "BusinessCentralApiClient",
                 })
        {
            source.Should().NotContain(forbidden,
                "the adapter translates; it must not reach {0}", forbidden);
        }
    }

    // ── S2: network code exists, and is confined ─────────────────────────────

    private static List<string> BusinessCentralFiles()
        => Directory.EnumerateFiles(Path.Combine(RepoRoot(), BusinessCentralFolder), "*.cs")
            .Select(Path.GetFileName)
            .Select(name => name!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// HTTP LIVES IN FOUR FILES AND NOWHERE ELSE. S1's "no network anywhere" guard became false the
    /// moment OAuth landed, so it is replaced by the stronger property: network types are confined to
    /// the two clients, the guard and the bounded reader. The provider, the rules, the runtime
    /// configuration, the builder, the identity, the endpoint policy and the adapter stay HTTP-free.
    /// </summary>
    [Fact]
    public void NetworkTypes_AppearOnlyInTheFourApprovedS2Files()
    {
        var files = BusinessCentralFiles();
        files.Should().HaveCount(12, "anti-vacuity: the guard must actually find the S1+S2 files");

        var networkTokens = new[]
        {
            "HttpClient", "IHttpClientFactory", "HttpRequestMessage", "HttpResponseMessage",
            "DelegatingHandler", "HttpMessageHandler", "WebRequest", "TcpClient", "Socket",
        };

        var withNetwork = files
            .Where(name => networkTokens.Any(token =>
                StripComments(ReadBusinessCentral(name)).Contains(token, StringComparison.Ordinal)))
            .ToList();

        withNetwork.Should().BeEquivalentTo(
            "BusinessCentralApiClient.cs",
            "BusinessCentralOutboundGuardHandler.cs",
            "BusinessCentralSourceContracts.cs",
            "BusinessCentralTokenClient.cs");
    }

    /// <summary>
    /// THE TWO VENDOR ORIGINS ARE DECLARED ONCE. A host literal anywhere else is a second source of
    /// truth for the destination policy, which is the thing the guard exists to make unforgeable.
    /// </summary>
    [Fact]
    public void TheVendorHosts_AreDeclaredOnlyInTheEndpointPolicy()
    {
        var offenders = BusinessCentralFiles()
            .Where(name => name != "BusinessCentralEndpointPolicy.cs")
            // RAW text on purpose: stripping comments would also strip the scheme in "https://".
            .Where(name => new[] { "microsoftonline", "businesscentral.dynamics", "https://", "http://" }
                .Any(token => File.ReadAllText(
                    Path.Combine(RepoRoot(), BusinessCentralFolder, name))
                    .Contains(token, StringComparison.Ordinal)))
            .ToList();

        offenders.Should().BeEmpty("every Microsoft origin is a constant in the endpoint policy");

        var policy = ReadBusinessCentral("BusinessCentralEndpointPolicy.cs");
        policy.Should().Contain("https://login.microsoftonline.com")
              .And.Contain("https://api.businesscentral.dynamics.com")
              .And.Contain("https://api.businesscentral.dynamics.com/.default");
    }

    /// <summary>
    /// NO CONFIGURABLE VENDOR HOST. An operator supplies identifiers; a URL is never read from
    /// configuration, the environment or a connector field. This is what makes an SSRF target
    /// unexpressible rather than merely validated.
    /// </summary>
    [Fact]
    public void NoBusinessCentralFile_ReadsAHostFromConfigurationOrTheEnvironment()
    {
        foreach (var name in BusinessCentralFiles())
        {
            var source = StripComments(ReadBusinessCentral(name));
            foreach (var forbidden in new[]
                     {
                         "IConfiguration", "GetEnvironmentVariable", "appsettings",
                         "IOptions", "BaseUrl", "base_url", "BaseAddress =",
                     })
            {
                source.Should().NotContain(forbidden,
                    "{0} must not source a destination from configuration", name);
            }
        }
    }

    /// <summary>
    /// NO TOKEN CACHE, AND NO STATE THAT COULD BECOME ONE. Credentials are "never cached beyond the
    /// current request", and an access token derived from one is the same material.
    /// </summary>
    [Fact]
    public void NoBusinessCentralFile_CachesAnythingAcrossRequests()
    {
        foreach (var name in BusinessCentralFiles())
        {
            var source = StripComments(ReadBusinessCentral(name));
            foreach (var forbidden in new[]
                     {
                         "IMemoryCache", "MemoryCache", "IDistributedCache", "ConcurrentDictionary",
                         "static readonly Dictionary", "ThreadStatic", "AsyncLocal",
                     })
            {
                source.Should().NotContain(forbidden, "{0} must hold no cross-request state", name);
            }
        }

        // The clients and the tester hold NO instance fields beyond their injected dependencies.
        foreach (var type in new[]
                 {
                     typeof(BusinessCentralTokenClient), typeof(BusinessCentralApiClient),
                     typeof(BusinessCentralConnectionTester),
                 })
        {
            type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(f => !f.IsLiteral)
                .Should().BeEmpty("{0} must hold no static state", type.Name);
        }
    }

    /// <summary>S2 performs one attempt per external call. No retry, no backoff, no sleep.</summary>
    [Fact]
    public void NoBusinessCentralFile_RetriesOrSleeps()
    {
        foreach (var name in BusinessCentralFiles())
        {
            var source = StripComments(ReadBusinessCentral(name));
            foreach (var forbidden in new[] { "Task.Delay", "Thread.Sleep", "Polly", "RetryHandler", "Retry(" })
                source.Should().NotContain(forbidden, "{0} must not retry or sleep", name);
        }
    }

    /// <summary>
    /// NO CERTIFICATE OR TLS WEAKENING ANYWHERE IN THE SERVICE. Platform validation and protocol
    /// negotiation are the policy; a custom validator is how certificate trust silently disappears.
    /// </summary>
    [Fact]
    public void NoProductionFile_WeakensCertificateValidationOrTls()
    {
        var offenders = Directory
            .EnumerateFiles(Path.Combine(RepoRoot(), "src/OrqentraApi"), "*.cs", SearchOption.AllDirectories)
            .Where(file => new[]
            {
                "ServerCertificateCustomValidationCallback",
                "DangerousAcceptAnyServerCertificateValidator",
                "SslProtocols",
                "CheckCertificateRevocationList",
            }.Any(token => StripComments(File.ReadAllText(file)).Contains(token, StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        offenders.Should().BeEmpty("certificate validation and TLS negotiation stay at platform defaults");
    }

    /// <summary>
    /// TWO NAMED CLIENTS, BOTH WITH REDIRECTS DISABLED. A redirect is the one mechanism that can move
    /// a request off an approved host after the code built the URL.
    /// </summary>
    [Fact]
    public void BothNamedClients_AreRegisteredWithRedirectsDisabled()
    {
        var registration = File.ReadAllText(
            Path.Combine(RepoRoot(), "src/OrqentraApi/OrqentraApiServiceRegistration.cs"));

        registration.Should().Contain("BusinessCentralEndpointPolicy.TokenClientName")
                    .And.Contain("BusinessCentralEndpointPolicy.ApiClientName");

        BusinessCentralEndpointPolicy.TokenClientName.Should().Be("bc-token");
        BusinessCentralEndpointPolicy.ApiClientName.Should().Be("bc-api");
        BusinessCentralEndpointPolicy.TokenClientName.Should().NotBe(BusinessCentralEndpointPolicy.ApiClientName);

        // CODE ONLY: the registration's own comment explains the policy, and prose is not a handler.
        var registrationCode = StripComments(registration);
        Regex.Matches(registrationCode, @"AllowAutoRedirect\s*=\s*false").Count.Should().Be(2,
            "one primary handler per named client, each with redirects disabled");
        registrationCode.Should().NotContain("AllowAutoRedirect = true");

        registration.Should().Contain("BusinessCentralTokenGuardHandler")
                    .And.Contain("BusinessCentralApiGuardHandler");

        // The narrow proxy invariant: no override at all, so deployment proxy behaviour is untouched
        // and tenant configuration still cannot influence the destination.
        registration.Should().NotContain("UseProxy");
    }

    /// <summary>
    /// ONE TIMER, AND IT BELONGS TO THE CONNECTOR. Under ResponseHeadersRead an HttpClient.Timeout
    /// would stop at the response HEADERS, and MaxResponseContentBufferSize bounds only the buffering
    /// HttpClient performs under ResponseContentRead — on this streamed path it would never see a
    /// byte. Neither may be present, because either would imply a protection that does not apply.
    /// </summary>
    [Fact]
    public void BothNamedClients_LeaveTheWholeDeadlineToTheConnector()
    {
        var registrationCode = StripComments(File.ReadAllText(
            Path.Combine(RepoRoot(), "src/OrqentraApi/OrqentraApiServiceRegistration.cs")));

        Regex.Matches(registrationCode, @"client\.Timeout\s*=\s*Timeout\.InfiniteTimeSpan").Count
            .Should().Be(2, "one infinite HttpClient timeout per Business Central named client");

        registrationCode.Should().NotContain("MaxResponseContentBufferSize",
            "the size authority is the Content-Length precheck plus the limit+1 streaming read");

        registrationCode.Should().Contain("AddSingleton(BusinessCentralHttpDeadlines.Default)");

        BusinessCentralHttpDeadlines.Default.Token.Should().Be(TimeSpan.FromSeconds(10));
        BusinessCentralHttpDeadlines.Default.Api.Should().Be(TimeSpan.FromSeconds(15));
    }

    /// <summary>
    /// EVERY VENDOR BODY READ CARRIES THE OPERATION DEADLINE. A body read on CancellationToken.None,
    /// or on the bare caller token, is precisely the unbounded stall the deadline exists to end.
    /// </summary>
    [Fact]
    public void NeitherClient_TouchesAVendorResponseOutsideItsDeadline()
    {
        foreach (var name in new[] { "BusinessCentralTokenClient.cs", "BusinessCentralApiClient.cs" })
        {
            var source = StripComments(ReadBusinessCentral(name));

            source.Should().Contain("CancellationTokenSource.CreateLinkedTokenSource(ct)", "{0}", name)
                  .And.Contain("deadline.CancelAfter(", "{0}", name);

            source.Should().NotContain("CancellationToken.None",
                "{0} must never read a vendor body outside the deadline", name);

            Regex.Matches(source, @"SendAsync\([^;]*deadline\.Token\)").Count.Should().Be(1,
                "{0} sends under the deadline", name);
            Regex.Matches(source, @"ReadBoundedAsync\([^;]*deadline\.Token\)").Count.Should().Be(1,
                "{0} reads the body under the same deadline", name);

            // The caller still outranks it: a cancelled caller is never reported as a source timeout.
            source.Should().Contain("when (!ct.IsCancellationRequested)", "{0}", name);
        }
    }

    /// <summary>Discovery, Sync and Backfill are still absent — S2 added exactly one operation.</summary>
    [Fact]
    public void NoBusinessCentralFile_ImplementsDiscoverySyncOrBackfill()
    {
        foreach (var name in BusinessCentralFiles())
        {
            var source = StripComments(ReadBusinessCentral(name));
            foreach (var forbidden in new[]
                     {
                         // Not "salesOrders"/"itemLedgerEntries": those substrings legitimately appear in
                         // the provider's and builder's local variable names. The endpoint-level
                         // assertion belongs to the API client test, which inspects the request URI.
                         "DiscoverCoreAsync", "SyncCoreAsync", "BackfillCoreAsync", "GetHealthCoreAsync",
                         "IRawEventDispatcher", "IConnectorHistoryProvider", "IConnectorOperationExecutor",
                     })
            {
                source.Should().NotContain(forbidden, "{0} must not reach beyond S2", name);
            }
        }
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
