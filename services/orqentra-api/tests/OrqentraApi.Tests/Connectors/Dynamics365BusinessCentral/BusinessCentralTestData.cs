using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using Keys = OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralConfigurationProvider.Keys;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Shared Business Central S1 fixtures. Every identifier is canonical and obviously fake, and the
/// fixture secret is distinctive so a leak anywhere is trivially searchable.
/// </summary>
internal static class BusinessCentralTestData
{
    public const string TenantId = "0bc10000-0000-4000-8000-00000000e001";
    public const string ClientId = "0bc10000-0000-4000-8000-00000000c001";
    public const string RotatedClientId = "0bc10000-0000-4000-8000-00000000c002";
    public const string CompanyId = "0bc10000-0000-4000-8000-00000000f001";
    public const string OtherCompanyId = "0bc10000-0000-4000-8000-00000000f002";
    public const string Environment = "production";

    public const string ClientSecret = "bc-s1-fixture-secret-NOT-A-REAL-CREDENTIAL";

    /// <summary>
    /// The TRUTHFUL S1 registration. Both capability booleans are false because nothing is
    /// implemented yet — persisting "true" would be a promise about behaviour the adapter cannot
    /// deliver. polling_interval_sec is required by the existing polling rule and is inert: no
    /// scheduler exists for this connector. retry_policy and rate_limit_policy are stored, never
    /// consumed.
    /// </summary>
    public static RegisterConnectorRequest Registration(
        string sourceSystem = BusinessCentralSourceIdentity.SourceSystem,
        string connectorType = "erp",
        string authMethod = "oauth2",
        string transportMode = "polling",
        bool? backfill = false,
        bool? incremental = false,
        List<EventTypeDefinition>? eventTypes = null) => new()
    {
        ConnectorType = connectorType,
        SourceSystem = sourceSystem,
        AuthMethod = authMethod,
        TransportMode = transportMode,
        PollingIntervalSec = 900,
        EventTypeDefinitions = eventTypes ?? RequiredDeclarations(),
        UesMapping = new(),
        RetryPolicy = new RetryPolicy { MaxRetries = 0, BackoffStrategy = "exponential", DlqTopic = "" },
        RateLimitPolicy = new RateLimitPolicy { MaxRequestsPerMinute = 60, BurstCeiling = 1 },
        Version = "1",
        BackfillSupported = backfill,
        IncrementalSyncSupported = incremental,
    };

    /// <summary>
    /// The two declarations a Business Central registration must carry. The event-type strings are
    /// LITERALS here on purpose: if the test read <c>BusinessCentralEventTypes</c>, renaming a constant's
    /// value would move the implementation and the expectation together and prove nothing.
    /// </summary>
    public static List<EventTypeDefinition> RequiredDeclarations() =>
    [
        Declaration("sales_order_upserted", "commercial", "sales_order"),
        Declaration("inventory_ledger_entry_upserted", "inventory", "item_ledger_entry"),
    ];

    public static EventTypeDefinition Declaration(
        string eventType, string category = "commercial", string subcategory = "sales_order") => new()
    {
        EventType = eventType,
        DefaultCategory = category,
        DefaultSubcategory = subcategory,
        DefaultSeverity = "info",
    };

    public static OdooConnectorAdapter OdooAdapter() => new(
        new RecordingOdooConnectorService(),
        new RecordingOdooDiscoveryService(),
        new RecordingOdooBackfillService(),
        TestConnectionWiring.Unused());

    /// <summary>
    /// An orchestrator that is never invoked, for fixtures that only read the descriptor.
    ///
    /// It THROWS rather than returning a fabricated outcome: <c>ConnectorTestConnectionOutcome</c>'s
    /// factories are internal to the production assembly on purpose, so no test can mint "this epoch
    /// was tested". Adapter mapping is therefore proven through the REAL orchestrator.
    /// </summary>
    private sealed class UnusedOrchestrator
        : IConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>
    {
        public Task<ConnectorTestConnectionOutcome> TestAsync(
            ConnectorExecutionContext context, CancellationToken ct = default)
            => throw new NotSupportedException(
                "This adapter fixture exists to read the descriptor and never runs a test connection.");
    }

    /// <summary>
    /// An operational orchestrator that is never invoked, for fixtures that do not exercise discovery.
    /// It THROWS rather than returning a fabricated run: <c>ConnectorOperationalRun</c> can only be
    /// minted by the framework, so discovery mapping is proven through the REAL orchestrator.
    /// </summary>
    private sealed class UnusedDiscoveryOrchestrator
        : IConnectorOperationOrchestrator<
            BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest, ConnectorDiscoveryOutcome>
    {
        public Task<ConnectorOperationalRun<ConnectorDiscoveryOutcome>> RunAsync(
            ConnectorExecutionContext context, BusinessCentralDiscoveryRequest request, CancellationToken ct = default)
            => throw new NotSupportedException(
                "This adapter fixture does not exercise discovery.");
    }

    /// <summary>
    /// An operational orchestrator that is never invoked, for fixtures that do not exercise sync.
    /// </summary>
    private sealed class UnusedSyncOrchestrator
        : IConnectorOperationOrchestrator<
            BusinessCentralRuntimeConfiguration, ConnectorSyncRequest, ConnectorSyncOutcome>
    {
        public Task<ConnectorOperationalRun<ConnectorSyncOutcome>> RunAsync(
            ConnectorExecutionContext context, ConnectorSyncRequest request, CancellationToken ct = default)
            => throw new NotSupportedException("This adapter fixture does not exercise sync.");
    }

    /// <summary>
    /// The real adapter. Its three dependencies are the generic orchestrators: test-connection (S2) and
    /// the operational orchestrator closed over Business Central discovery (S4) and sync (S5).
    /// </summary>
    public static BusinessCentralConnectorAdapter Adapter(
        IConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>? orchestrator = null,
        IConnectorOperationOrchestrator<
            BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest, ConnectorDiscoveryOutcome>? discovery = null,
        IConnectorOperationOrchestrator<
            BusinessCentralRuntimeConfiguration, ConnectorSyncRequest, ConnectorSyncOutcome>? sync = null)
        => new(
            orchestrator ?? new UnusedOrchestrator(),
            discovery ?? new UnusedDiscoveryOrchestrator(),
            sync ?? new UnusedSyncOrchestrator());

    /// <summary>The REAL adapters, both of them, exactly as production registers them.</summary>
    public static IConnectorAdapterResolver Adapters()
        => new ConnectorAdapterResolver([OdooAdapter(), Adapter()]);

    /// <summary>The REAL providers, both of them.</summary>
    public static ConnectorConfigurationProviderResolver Providers()
        => new([new OdooConfigurationProvider(), new BusinessCentralConfigurationProvider()]);

    public static ConnectorService RegistrationService(out InMemoryConnectorRepository repo)
    {
        repo = new InMemoryConnectorRepository();
        return new ConnectorService(repo, Adapters(), OrqentraApi.Tests.Secrets.TestVaultConfig.Build(),
            NullLogger<ConnectorService>.Instance, new OrqentraApi.Tests.Connectors.EventTypeCoverage.InMemoryConnectorDeclarationReplacement(repo));
    }

    /// <summary>What a valid CREATE sends: the four identifiers. Toggles and lookback take defaults.</summary>
    public static Dictionary<string, object> CreateValues(
        string environment = Environment, string companyId = CompanyId, string clientId = ClientId) => new()
    {
        [Keys.EntraTenantId] = TenantId,
        [Keys.ClientId] = clientId,
        [Keys.EnvironmentName] = environment,
        [Keys.CompanyId] = companyId,
    };

    /// <summary>A STORED document: what the validator persists, every field present with its default.</summary>
    public static Dictionary<string, object> StoredValues() => new()
    {
        [Keys.EntraTenantId] = TenantId,
        [Keys.ClientId] = ClientId,
        [Keys.EnvironmentName] = Environment,
        [Keys.CompanyId] = CompanyId,
        [Keys.SyncSalesOrders] = true,
        [Keys.SyncInventoryLedgerEntries] = true,
        [Keys.InitialLookbackDays] = 30L,
    };

    public static ConnectorConfigurationDocument StoredDocument() => Document(StoredValues());

    public static ConnectorConfigurationDocument Document(IReadOnlyDictionary<string, object> values)
        => ConnectorConfigurationDocument.Create(values.Select(kv =>
            new KeyValuePair<string, ConnectorConfigurationValue>(kv.Key, Value(kv.Value))));

    public static ConnectorConfigurationValue Value(object value) => value switch
    {
        string s => ConnectorConfigurationValue.FromString(s),
        bool b => ConnectorConfigurationValue.FromBoolean(b),
        int i => ConnectorConfigurationValue.FromInteger(i),
        long l => ConnectorConfigurationValue.FromInteger(l),
        _ => throw new ArgumentException($"Unsupported fixture value type {value.GetType().Name}."),
    };

    /// <summary>
    /// A configuration PUT body in the wire shape. <paramref name="secretAction"/> null sends an
    /// empty secrets array (omission means retain).
    /// </summary>
    public static JsonElement Body(
        IReadOnlyDictionary<string, object> values,
        string? secretAction = "set",
        string secretValue = ClientSecret,
        int schemaVersion = BusinessCentralConfigurationProvider.CurrentSchemaVersion)
    {
        var valuesNode = new JsonObject();
        foreach (var (key, value) in values)
        {
            valuesNode[key] = value switch
            {
                string s => JsonValue.Create(s),
                bool b => JsonValue.Create(b),
                int i => JsonValue.Create(i),
                long l => JsonValue.Create(l),
                _ => throw new ArgumentException($"Unsupported fixture value type {value.GetType().Name}."),
            };
        }

        var secrets = new JsonArray();
        if (secretAction is not null)
        {
            var entry = new JsonObject { ["key"] = Keys.ClientSecret, ["action"] = secretAction };
            if (secretAction == "set") entry["value"] = secretValue;
            secrets.Add(entry);
        }

        var root = new JsonObject
        {
            ["schema_version"] = schemaVersion,
            ["values"] = valuesNode,
            ["secrets"] = secrets,
        };

        return JsonDocument.Parse(root.ToJsonString()).RootElement.Clone();
    }

    public static string CanonicalReference(string organizationId, Guid connectorId)
        => CredentialReference.Create("development", Guid.Parse(organizationId), connectorId).ToString();

    /// <summary>A connector record seeded DIRECTLY — bypassing registration, like a pre-existing row.</summary>
    public static ConnectorRecord Record(
        string organizationId,
        Guid connectorId,
        string sourceSystem = BusinessCentralSourceIdentity.SourceSystem,
        string authMethod = "oauth2",
        string transportMode = "polling") => new()
    {
        ConnectorId = connectorId,
        OrganizationId = organizationId,
        ConnectorType = "erp",
        SourceSystem = sourceSystem,
        AuthMethod = authMethod,
        TransportMode = transportMode,
        PollingIntervalSec = 900,
        // H1b: a valid Business Central connector declares the REQUIRED pair (registration refuses less); the
        // producible set stays toggle-specific and the declaration safely over-covers it.
        EventTypeDefinitions = CoverageTestSupport.BusinessCentralRequiredDefinitions(),
        CredentialRef = CanonicalReference(organizationId, connectorId),
        Version = "1",
        Enabled = true,
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
    };
}
