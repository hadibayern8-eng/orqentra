using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using Microsoft.Extensions.Configuration;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Builds the D5 execution resolver the Odoo services now depend on.
///
/// The resolver is deliberately NOT a stub here. It is the real
/// <see cref="OdooExecutionConfigurationResolver"/> over a configuration repository backed by the
/// SAME records as the connector repository — so a legacy fixture seeded through
/// <see cref="LegacyOdooSeed"/> derives to LEGACY_MANAGED exactly as it would in production, and
/// every existing Odoo test keeps proving what it was written to prove.
///
/// Stubbing the resolver would have been easier and would have quietly removed the eligibility
/// gate from every one of those tests.
/// </summary>
public static class D5TestWiring
{
    /// <summary>The real provider set, so schema-version checks are genuine.</summary>
    public static ConnectorConfigurationProviderResolver Providers { get; } =
        new([new OdooConfigurationProvider()]);

    public static (IOdooExecutionConfigurationResolver Resolver, LegacyBackedConfigurationRepository Configuration)
        BuildResolver(InMemoryConnectorRepository repository, IConfiguration configuration)
    {
        var configRepo = new LegacyBackedConfigurationRepository(repository);
        return (new OdooExecutionConfigurationResolver(configRepo, Providers, configuration), configRepo);
    }

    /// <summary>
    /// THE OPERATIONAL AUTHORITY, composed exactly as production composes it: the real generic
    /// eligibility service, the real provider set and the real Odoo builder, over the given
    /// configuration repository.
    ///
    /// Tests that used to observe "may this connector run" through the old resolver's
    /// <c>ResolveOperationalAsync</c> ask THIS instead. That method is retired, and pointing the
    /// observations at the gate that actually decides is stronger than keeping a second engine alive
    /// purely so old tests have something to compare against.
    /// </summary>
    public static IConnectorExecutionEligibilityService<OdooRuntimeConfiguration> OperationalEligibility(
        IConnectorConfigurationRepository configuration, IConfiguration? appConfiguration = null)
        => new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            configuration, Providers,
            appConfiguration ?? OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            new OdooRuntimeConfigurationBuilder());

    /// <summary>
    /// The real hint store over the SAME configuration repository. Not a stub: the hint CAS is part
    /// of what every detection test proves.
    /// </summary>
    public static IOdooRuntimeHintStore Hints(IConnectorConfigurationRepository configuration)
        => new OdooRuntimeHintStore(
            configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooRuntimeHintStore>.Instance);

    /// <summary>
    /// The real connection tester. It holds the secret check, the Vault read, auto-detect and explicit
    /// mode, the hint patch and the health write — so the Odoo service tests still exercise exactly
    /// that code, through one shared copy rather than a stub.
    ///
    /// It takes the HEALTH WRITER, not a repository: the tester no longer reads the connector row at
    /// all. In production that writer and the repository are one PostgreSQL instance, and here they
    /// are one InMemoryConnectorRepository, so a health write still lands on the same row a hint patch
    /// touched — which is the interaction these tests need to be able to observe.
    /// </summary>
    public static OdooConnectionTester Tester(
        IConnectorHealthWriter health,
        OrqentraApi.Secrets.ISecretStore secretStore,
        IOdooApiClientFactory apiClientFactory,
        IConnectorConfigurationRepository configuration)
        => new(health, secretStore, apiClientFactory, Hints(configuration),
               Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooConnectionTester>.Instance);

    /// <summary>
    /// Composes the Odoo discovery facade the way DI composes it after the discovery cutover:
    /// the REAL generic eligibility service over the SAME configuration repository, the REAL
    /// generic operational orchestrator, and the REAL OdooDiscoveryExecutor.
    ///
    /// Nothing on the admission path is stubbed. A rig that faked the orchestrator or the gate
    /// would let a test prove discovery behaviour for a connector state the platform would have
    /// refused — which is precisely what these tests exist to rule out.
    /// </summary>
    public static OdooDiscoveryService BuildDiscoveryService(
        IOdooDiscoveryRepository discoveryRepo,
        OrqentraApi.Secrets.ISecretStore secretStore,
        IOdooApiClientFactory apiClientFactory,
        IConnectorConfigurationRepository configuration,
        IConfiguration appConfiguration)
    {
        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            configuration, Providers, appConfiguration, new OdooRuntimeConfigurationBuilder());

        var executor = new OdooDiscoveryExecutor(
            secretStore, apiClientFactory, discoveryRepo,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooDiscoveryExecutor>.Instance);

        var orchestrator = new ConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>(
                eligibility, executor, CoverageTestSupport.Admission());

        // The facade holds the orchestrator and nothing else since C+1 retired its persisted reads;
        // discoveryRepo is still needed here, by the EXECUTOR, which persists the snapshot.
        return new OdooDiscoveryService(orchestrator);
    }

    /// <summary>
    /// Composes the Odoo SYNC chain the way DI composes it after the sync cutover: the REAL generic
    /// eligibility service over the SAME configuration repository, the REAL generic operational
    /// orchestrator, and the REAL <see cref="OdooSyncExecutor"/>.
    ///
    /// Nothing on the admission path is stubbed. A rig that faked the orchestrator or the gate would
    /// let a test prove sync behaviour for a connector state the platform would have refused — which
    /// is precisely what these tests exist to rule out.
    /// </summary>
    public static IConnectorOperationOrchestrator<
        OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult> BuildSyncOrchestrator(
        IConnectorConfigurationRepository configuration,
        IConfiguration appConfiguration,
        OrqentraApi.Secrets.ISecretStore secretStore,
        IOdooApiClientFactory apiClientFactory,
        IOdooSyncHistoryRepository history,
        OdooModelSyncOrchestrator modelSync,
        OrqentraApi.Events.IEventRepository events,
        IConnectorHealthWriter health)
    {
        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            configuration, Providers, appConfiguration, new OdooRuntimeConfigurationBuilder());

        var executor = new OdooSyncExecutor(
            secretStore, apiClientFactory, history, modelSync, events,
            Hints(configuration), health,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooSyncExecutor>.Instance);

        return new ConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>(eligibility, executor, CoverageTestSupport.Admission(health));
    }

    /// <summary>
    /// Composes the Odoo BACKFILL chain the way DI composes it after the backfill cutover: the REAL
    /// generic eligibility service over the SAME configuration repository, the REAL generic operational
    /// orchestrator, and the REAL <see cref="OdooBackfillExecutor"/>.
    ///
    /// Nothing on the admission path is stubbed. Backfill is the operation that can CLEAR durable dedup
    /// state, so a rig that faked the gate could prove a reset for a connector the platform would have
    /// refused — which is exactly the defect this cutover closed.
    /// </summary>
    public static IConnectorOperationOrchestrator<
        OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult> BuildBackfillOrchestrator(
        IConnectorConfigurationRepository configuration,
        IConfiguration appConfiguration,
        OrqentraApi.Secrets.ISecretStore secretStore,
        IOdooApiClientFactory apiClientFactory,
        IOdooSyncHistoryRepository history,
        OrqentraApi.Events.IEventRepository events,
        IHttpClientFactory httpClientFactory)
    {
        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            configuration, Providers, appConfiguration, new OdooRuntimeConfigurationBuilder());

        var executor = new OdooBackfillExecutor(
            secretStore, apiClientFactory, history, events,
            OdooBackfillDispatchHarness.Real(httpClientFactory),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooBackfillExecutor>.Instance);

        return new ConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>(eligibility, executor, CoverageTestSupport.Admission());
    }

    /// <summary>The production Backfill service over the real chain above.</summary>
    public static OdooBackfillService BuildBackfillService(
        InMemoryConnectorRepository repository,
        OrqentraApi.Secrets.ISecretStore secretStore,
        IOdooApiClientFactory apiClientFactory,
        IOdooDiscoveryRepository discoveryRepo,
        IOdooSyncHistoryRepository history,
        OrqentraApi.Events.IEventRepository events,
        IHttpClientFactory httpClientFactory,
        IConfiguration appConfiguration,
        IConnectorConfigurationRepository configuration)
        => new(
            discoveryRepo, appConfiguration,
            BuildBackfillOrchestrator(
                configuration, appConfiguration, secretStore, apiClientFactory,
                history, events, httpClientFactory),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooBackfillService>.Instance);

    /// <summary>
    /// Builds the Odoo service with its D5 dependencies wired to ONE configuration repository.
    ///
    /// The single instance matters: the resolver reads the columns and the detection writer patches
    /// the hints, and in production those are the same row. Two instances would let a test observe
    /// a hint the resolver cannot see.
    /// </summary>
    public static OdooConnectorService BuildOdooService(
        InMemoryConnectorRepository repository,
        OrqentraApi.Secrets.ISecretStore secretStore,
        IOdooApiClientFactory apiClientFactory,
        IConfiguration configuration,
        IOdooSyncHistoryRepository history,
        OdooModelSyncOrchestrator orchestrator)
    {
        var (resolver, configRepo) = BuildResolver(repository, configuration);
        var events = new InMemoryEventRepository();

        return new OdooConnectorService(
            repository, history, resolver,
            Tester(repository, secretStore, apiClientFactory, configRepo),
            repository,
            BuildSyncOrchestrator(
                configRepo, configuration, secretStore, apiClientFactory,
                history, orchestrator, events, repository),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<OdooConnectorService>.Instance);
    }
}
