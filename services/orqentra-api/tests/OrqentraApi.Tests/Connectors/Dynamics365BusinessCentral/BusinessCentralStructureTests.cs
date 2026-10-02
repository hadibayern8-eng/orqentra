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
    public void TheBusinessCentralNamespace_HoldsExactlyTheApprovedTypes()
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
            "BusinessCentralTokenResult",
            // S4 — Discovery execution, snapshot persistence and the generic discovery read
            "BusinessCentralDiscoveryEntity",
            "BusinessCentralDiscoveryExecutor",
            "BusinessCentralDiscoveryReadProvider",
            "BusinessCentralDiscoveryRequest",
            "BusinessCentralEntityAccess",
            "BusinessCentralEntityProbeResult",
            // S5 prerequisite — the emitted event vocabulary, declared at registration
            "BusinessCentralEventTypes",
            // S5 — manual incremental sync, raw-event mapping and sync history
            "BusinessCentralConnectorHistoryProvider",
            "BusinessCentralDelay",
            "BusinessCentralEventMapper",
            "BusinessCentralField",
            "BusinessCentralItemLedgerEntryRow",
            "BusinessCentralPageFailure",
            "BusinessCentralPageResponse",
            "BusinessCentralParsedPage",
            "BusinessCentralParseResult",
            "BusinessCentralSalesOrderRow",
            "BusinessCentralSourceRetryPolicy",
            "BusinessCentralSourceRow",
            "BusinessCentralStreamIncompletion",
            "BusinessCentralStreamKeys",
            "BusinessCentralStreamOutcome",
            "BusinessCentralSyncExecutor",
            "BusinessCentralSyncLimits",
            "BusinessCentralSyncQueryPolicy",
            "BusinessCentralSyncRowParser",
            "BusinessCentralSyncRunStatusPolicy",
            "BusinessCentralSyncStream",
            "BusinessCentralValue",
            "BusinessCentralValueKind",
            "IBusinessCentralDelay",
            // Runtime Event-Type H1a — the pure producible-set calculation (enabled streams)
            "BusinessCentralProducibleEventTypes",
            // Runtime Event-Type H1c — the current-plan source for declaration replacement (stored toggles; no network)
            "BusinessCentralCurrentPlanCoverageSource");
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

    // ── The adapter declares exactly what is implemented: Test Connection and Discovery ──

    [Fact]
    public void TheAdapter_DeclaresExactlyTheFourLiveCapabilities_AndImplementsOnlyThose()
    {
        var descriptor = BusinessCentralTestData.Adapter().Descriptor;

        descriptor.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        descriptor.ConnectorType.Should().Be("erp");
        descriptor.Capabilities.Should().Be(
            ConnectorCapabilities.TestConnection
            | ConnectorCapabilities.Discovery
            | ConnectorCapabilities.Sync
            | ConnectorCapabilities.IncrementalSync,
            "S2 implements Test Connection, S4 Discovery and S5 manual incremental Sync; Polling, " +
            "Backfill, Webhook and GrpcStreaming become live only in their own slices");
        descriptor.SupportedAuthMethods.Should().BeEquivalentTo(["oauth2"]);
        descriptor.SupportedTransportModes.Should().BeEquivalentTo(["polling"],
            "polling is a registration transport; the Polling CAPABILITY stays false until a scheduler exists");

        foreach (var absent in new[]
                 {
                     ConnectorCapabilities.Backfill, ConnectorCapabilities.Polling,
                     ConnectorCapabilities.Webhook, ConnectorCapabilities.GrpcStreaming,
                 })
        {
            descriptor.Supports(absent).Should().BeFalse("{0} is not implemented for Business Central", absent);
        }

        // Exactly the overrides matching exactly the declared capabilities.
        typeof(BusinessCentralConnectorAdapter)
            .GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.Name.EndsWith("CoreAsync", StringComparison.Ordinal))
            .Select(m => m.Name)
            .Should().BeEquivalentTo(
                ["TestConnectionCoreAsync", "DiscoverCoreAsync", "SyncCoreAsync"],
                "a declared capability must be implemented, and an undeclared one must not be");
    }

    /// <summary>
    /// THE ADAPTER REACHES NOTHING ITSELF. Its three dependencies are the generic orchestrators: the
    /// test-connection one (admission, verification candidate, compare-and-set, audit) and the operational
    /// one closed over Business Central discovery and over Business Central sync (admission, then the
    /// executor).
    /// </summary>
    [Fact]
    public void TheAdapter_DependsOnlyOnTheThreeGenericOrchestrators()
    {
        typeof(BusinessCentralConnectorAdapter).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Select(p => p.ParameterType).Should().Equal(
                typeof(IConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>),
                typeof(IConnectorOperationOrchestrator<
                    BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest, ConnectorDiscoveryOutcome>),
                typeof(IConnectorOperationOrchestrator<
                    BusinessCentralRuntimeConfiguration, ConnectorSyncRequest, ConnectorSyncOutcome>));

        var source = StripComments(ReadBusinessCentral("BusinessCentralConnectorAdapter.cs"));
        foreach (var forbidden in new[]
                 {
                     "ISecretStore", "HttpClient", "IHttpClientFactory", "IConnectorHealthWriter",
                     "TryMarkConfigurationVerifiedAsync", "IConnectorConfigurationRepository",
                     "IConnectorRepository", "BusinessCentralTokenClient", "BusinessCentralApiClient",
                     "IConnectorDiscoverySnapshotRepository", "IConnectorSyncStateRepository",
                     "IConnectorRawEventDispatcher", "IConnectorOperationExecutor",
                     "BusinessCentralDiscoveryExecutor", "BusinessCentralSyncExecutor",
                     "IConnectorExecutionEligibilityService",
                     "ResolveOperationalAsync", "ResolveDesiredForVerificationAsync",
                 })
        {
            source.Should().NotContain(forbidden,
                "the adapter translates; it must not reach {0}", forbidden);
        }
    }

    // ── S4: the discovery executor, the read provider and the approved entity set ──

    /// <summary>
    /// THE EXECUTOR'S DEPENDENCIES, EXACTLY. Five, and each is a source-runtime need: the secret, the
    /// token, the probes, the snapshot it appends, and a logger. No repository that could re-open
    /// admission, no health writer, no sync-state store.
    /// </summary>
    [Fact]
    public void TheDiscoveryExecutor_HoldsExactlyItsFiveSourceDependencies()
    {
        var parameters = typeof(BusinessCentralDiscoveryExecutor)
            .GetConstructors().Should().ContainSingle().Which
            .GetParameters().Select(p => p.ParameterType)
            .ToList();

        parameters.Should().Equal(
            typeof(OrqentraApi.Secrets.ISecretStore),
            typeof(BusinessCentralTokenClient),
            typeof(BusinessCentralApiClient),
            typeof(OrqentraApi.Connectors.Framework.Persistence.IConnectorDiscoverySnapshotRepository),
            typeof(ILogger<BusinessCentralDiscoveryExecutor>));

        var source = StripComments(ReadBusinessCentral("BusinessCentralDiscoveryExecutor.cs"));
        foreach (var forbidden in new[]
                 {
                     "IConnectorHealthWriter", "IConnectorRepository", "IConnectorConfigurationRepository",
                     "IConnectorExecutionEligibilityService", "IConnectorRuntimeConfigurationBuilder",
                     "TryMarkConfigurationVerifiedAsync", "ConnectorVerificationCandidate",
                     "IConnectorSyncStateRepository", "HasSecretAsync", "ConnectorRecord",
                     "RecordSuccessfulSyncAsync", "RecordSourceReachableAsync", "RecordSourceUnreachableAsync",
                     "RecordConfigurationFaultAsync", "IRawEventDispatcher", "IConnectorHistoryProvider",
                 })
        {
            source.Should().NotContain(forbidden,
                "the discovery executor owns source execution and nothing else; it must not reach {0}",
                forbidden);
        }
    }

    [Fact]
    public void TheDiscoveryReadProvider_DependsOnlyOnTheSnapshotStore()
    {
        typeof(BusinessCentralDiscoveryReadProvider).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Select(p => p.ParameterType).Should().Equal(
                typeof(OrqentraApi.Connectors.Framework.Persistence.IConnectorDiscoverySnapshotRepository));

        var source = StripComments(ReadBusinessCentral("BusinessCentralDiscoveryReadProvider.cs"));
        foreach (var forbidden in new[]
                 {
                     "ISecretStore", "BusinessCentralTokenClient", "BusinessCentralApiClient",
                     "IConnectorHealthWriter", "AppendSuccessAsync", "ConfigurationRevision", "SourceVersion",
                 })
        {
            source.Should().NotContain(forbidden,
                "the read provider is a pure projection of the persisted snapshot; it must not use {0}",
                forbidden);
        }
    }

    /// <summary>
    /// THE APPROVED ENTITY SET, EXACTLY. Adding an entity is a scope decision, and each maps to one fixed
    /// source key and path segment.
    /// </summary>
    [Fact]
    public void TheDiscoveryEntitySet_IsExactlySalesOrdersAndItemLedgerEntries()
    {
        Enum.GetValues<BusinessCentralDiscoveryEntity>().Should().Equal(
            BusinessCentralDiscoveryEntity.SalesOrders, BusinessCentralDiscoveryEntity.ItemLedgerEntries);

        Enum.GetValues<BusinessCentralDiscoveryEntity>()
            .Select(BusinessCentralEndpointPolicy.EntitySourceKey)
            .Should().Equal("salesOrders", "itemLedgerEntries");

        var undeclared = () => BusinessCentralEndpointPolicy.EntitySourceKey((BusinessCentralDiscoveryEntity)99);
        undeclared.Should().Throw<BusinessCentralOutboundPolicyException>(
            "an undeclared entity value is refused rather than mapped to a path");
    }

    /// <summary>
    /// DISCOVERY IS NOT A HEALTH WRITER. The connection tester is the only Business Central file that may
    /// name the health contract.
    /// </summary>
    [Fact]
    public void OnlyTheConnectionTesterAndTheSyncExecutor_ReferenceTheHealthWriter()
    {
        BusinessCentralFiles()
            .Where(name => StripComments(ReadBusinessCentral(name))
                .Contains("IConnectorHealthWriter", StringComparison.Ordinal))
            .Should().BeEquivalentTo(
                ["BusinessCentralConnectionTester.cs", "BusinessCentralSyncExecutor.cs"],
                "Test Connection and Sync record reachability; Discovery never writes connector health, " +
                "and no client, policy, mapper or read provider may");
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
        files.Should().HaveCount(24,
            "anti-vacuity: the guard must actually find every S1, S2, S4, S5-prerequisite, S5, H1a and H1c file");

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
                     typeof(BusinessCentralConnectionTester), typeof(BusinessCentralDiscoveryExecutor),
                     typeof(BusinessCentralDiscoveryReadProvider),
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

            // S5 adds ONE bounded, narrow retry path for sync source pages (429/502/503 only), behind an
            // injectable delay seam. Interactive Test Connection and Discovery still retry nothing, and no
            // file may reach for a general-purpose retry framework or sleep inline.
            foreach (var forbidden in new[] { "Thread.Sleep", "Polly", "RetryHandler" })
                source.Should().NotContain(forbidden, "{0} must not retry through a framework or sleep", name);

            if (name is not ("BusinessCentralApiClient.cs" or "BusinessCentralSyncContracts.cs"))
                source.Should().NotContain("Task.Delay", "{0} must not sleep", name);
        }
    }

    /// <summary>
    /// THE INGEST DESTINATION IS APPLICATION CONFIGURATION, AND NOTHING A CONNECTOR CARRIES.
    ///
    /// Business Central's configuration schema has no URL field, a source row cannot express one, and a
    /// continuation link is a vendor READ target that must never become a dispatch destination. If any
    /// of those could name the ingest service, a tenant or a compromised source could redirect another
    /// tenant's events. The authority is the validated options object, read in exactly one place.
    /// </summary>
    [Fact]
    public void NoBusinessCentralFile_NamesTheIngestDestination()
    {
        foreach (var name in BusinessCentralFiles())
        {
            var source = StripComments(ReadBusinessCentral(name));

            foreach (var forbidden in new[]
                     {
                         "IngestBaseUrl", "ConnectorIngestOptions", "/v1/events", "ingest.",
                         "INGEST_BASE_URL",
                     })
            {
                source.Should().NotContain(forbidden,
                    "{0} must not name or influence the ingest destination", name);
            }
        }

        // Anti-vacuity: the connector really does dispatch, through the generic boundary only.
        StripComments(ReadBusinessCentral("BusinessCentralSyncExecutor.cs"))
            .Should().Contain("IConnectorRawEventDispatcher");
    }

    /// <summary>
    /// THE ONLY TOKEN A CONNECTOR MAY DETACH FROM ITS CALLER IS A BOUNDED CLEANUP TOKEN.
    ///
    /// A run row must be closed even when the caller disconnects, so the terminal write deliberately does
    /// NOT use the request token — but an unbounded one would let cleanup hang forever on a wedged
    /// database, turning a fast failure into a stuck request. Both halves are pinned: the deadline is
    /// present, and CancellationToken.None is not.
    /// </summary>
    [Fact]
    public void RunCleanup_UsesABoundedDeadline_NeverAnUnboundedToken()
    {
        var source = StripComments(ReadBusinessCentral("BusinessCentralSyncExecutor.cs"));

        source.Should().Contain("new CancellationTokenSource(CleanupDeadline)",
            "the terminal run write must be bounded");
        source.Should().NotContain("new CancellationTokenSource()",
            "an unbounded cleanup token can hang a request that is already failing");
        source.Should().NotContain("CancellationToken.None",
            "every other call honours the caller's token");

        foreach (var name in BusinessCentralFiles().Where(n => n != "BusinessCentralSyncExecutor.cs"))
        {
            StripComments(ReadBusinessCentral(name)).Should().NotContain("CancellationTokenSource(",
                "{0} has no business detaching from its caller", name);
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
        // One exchange per vendor call the client makes: the token client has ONE, the API client has
        // THREE — the S2 company probe, the S4 entity-collection probe and the S5 sync page — and each
        // must send AND read under its own linked deadline. Every SendAsync/ReadBoundedAsync must match,
        // so a further, unbounded exchange cannot hide behind the counts.
        foreach (var (name, exchanges) in new[]
                 {
                     ("BusinessCentralTokenClient.cs", 1), ("BusinessCentralApiClient.cs", 3),
                 })
        {
            var source = StripComments(ReadBusinessCentral(name));

            Regex.Matches(source, @"CancellationTokenSource\.CreateLinkedTokenSource\(ct\)").Count
                .Should().Be(exchanges, "{0} links one deadline per exchange", name);
            Regex.Matches(source, @"deadline\.CancelAfter\(").Count
                .Should().Be(exchanges, "{0} arms one deadline per exchange", name);

            source.Should().NotContain("CancellationToken.None",
                "{0} must never read a vendor body outside the deadline", name);

            Regex.Matches(source, @"SendAsync\(").Count.Should().Be(exchanges, "{0}", name);
            Regex.Matches(source, @"SendAsync\([^;]*deadline\.Token\)").Count.Should().Be(exchanges,
                "{0} sends under the deadline", name);
            Regex.Matches(source, @"ReadBoundedAsync\(").Count.Should().Be(exchanges, "{0}", name);
            Regex.Matches(source, @"ReadBoundedAsync\([^;]*deadline\.Token\)").Count.Should().Be(exchanges,
                "{0} reads the body under the same deadline", name);

            // The caller still outranks it: a cancelled caller is never reported as a source timeout.
            source.Should().Contain("when (!ct.IsCancellationRequested)", "{0}", name);
        }
    }

    /// <summary>
    /// Sync and Backfill are still absent, and so is every S5 surface: S4 added Discovery and nothing
    /// else. The one executor that may exist is the discovery executor.
    /// </summary>
    [Fact]
    public void NoBusinessCentralFile_ImplementsBackfillSchedulingOrAnyS6Surface()
    {
        foreach (var name in BusinessCentralFiles())
        {
            var source = StripComments(ReadBusinessCentral(name));
            foreach (var forbidden in new[]
                     {
                         // Operations this connector does not implement, and must not quietly acquire.
                         "BackfillCoreAsync", "GetHealthCoreAsync",
                         // Scheduling: S5 is manual only. A poller is a separate, reviewed slice.
                         "BackgroundService", "IHostedService", "PeriodicTimer",
                         "ListAllEnabledBySourceSystemAsync", "Trigger = ConnectorSyncTrigger.Scheduled",
                         // Registration metadata is never consumed at execution time.
                         "event_type_definitions", "ues_mapping", "retry_policy", "rate_limit_policy",
                         "record.RetryPolicy", "record.RateLimitPolicy",
                         // Connectors reach the platform through the ingest boundary and nothing else.
                         "IProducer", "KafkaProducer", "ClickHouse", "IEventRepository",
                     })
            {
                source.Should().NotContain(forbidden, "{0} must not reach beyond S5", name);
            }
        }

        BusinessCentralFiles()
            .Where(name => StripComments(ReadBusinessCentral(name))
                .Contains("IConnectorOperationExecutor", StringComparison.Ordinal))
            .Should().BeEquivalentTo(
                ["BusinessCentralDiscoveryExecutor.cs", "BusinessCentralSyncExecutor.cs"],
                "discovery and sync are the only operational executors Business Central implements");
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
        source.Should().Contain("MissingRequiredEventTypes",
            "the required-event-type rule must be present for its absence of source literals to mean anything");
        source.Should().Contain("CountUndeclarableEventTypes",
            "the declarable-catalog rule must be present for its absence of source literals to mean anything");

        foreach (var forbidden in new[]
                 {
                     "odoo", "Odoo", "dynamics365", "business_central", "BusinessCentral",
                     // The required vocabulary is read from the descriptor, never re-typed here.
                     "sales_order_upserted", "inventory_ledger_entry_upserted",
                     // ...and so is the declarable catalog: no Odoo identifier is typed here either.
                     "sale_order_created", "invoice_paid", "customer_snapshot", "OdooEventTypes",
                 })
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
                typeof(ILogger<ConnectorService>),
                // Runtime Event-Type H1c — the source-neutral declaration replacement guard. Not a Business Central
                // dependency: registration validation itself acquired nothing.
                typeof(OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorDeclarationReplacement));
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

        // The ONE deliberate change: Odoo now publishes its 32-type declarable catalog. Its required minimum
        // stays null — declaring all 32 as REQUIRED would refuse every tenant without every module.
        descriptor.RequiredEventTypes.Should().BeNull();
        descriptor.DeclarableEventTypes.Should().HaveCount(32);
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
