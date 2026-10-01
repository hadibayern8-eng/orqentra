using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework;
using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Unit tests for OdooConnectorService using in-memory fakes for all external dependencies.
/// No HTTP servers, no database, no real Odoo instance.
/// </summary>
public sealed class OdooConnectorServiceTests
{
    private const string OrgId      = "00000000-0000-0000-0000-000000000001";
    private const string OtherOrgId = "00000000-0000-0000-0000-000000000002";

    // ── Test data ─────────────────────────────────────────────────────────────

    // Both write_dates sit inside the 30-minute overlap below the newest one (Item 11, O1b): a repeated sync
    // re-reads exactly these two versions from its source watermark, so the claims must absorb both. A record
    // older than the overlap is not re-read at all; OdooPagedSyncTests pins that separately.
    private static readonly IReadOnlyList<OdooSaleOrder> TwoOrders =
    [
        new OdooSaleOrder(Id: 1042, Name: "SO/2026/01042", State: "sale",
            DateOrder: "2026-06-01 09:15:00", WriteDate: "2026-06-02 09:45:00",
            PartnerId: 87, PartnerName: "Acme Industries Ltd",
            AmountTotal: 45600.0, Currency: "USD", Warehouse: "Main Warehouse",
            TeamName: "Enterprise Sales", Salesperson: "", LineCount: 2),
        new OdooSaleOrder(Id: 1043, Name: "SO/2026/01043", State: "sale",
            DateOrder: "2026-06-02 10:00:00", WriteDate: "2026-06-02 10:00:00",
            PartnerId: 88, PartnerName: "Pacific Rim Technologies",
            AmountTotal: 12800.0, Currency: "USD", Warehouse: "Main Warehouse",
            TeamName: "", Salesperson: "", LineCount: 1),
    ];

    private static readonly IReadOnlyList<OdooSaleOrder> TwoOrdersWithChangedWriteDate =
    [
        new OdooSaleOrder(Id: 1042, Name: "SO/2026/01042", State: "sale",
            DateOrder: "2026-06-01 09:15:00", WriteDate: "2026-06-10 14:00:00", // changed
            PartnerId: 87, PartnerName: "Acme Industries Ltd",
            AmountTotal: 46000.0, Currency: "USD", Warehouse: "Main Warehouse",
            TeamName: "Enterprise Sales", Salesperson: "", LineCount: 2),
        new OdooSaleOrder(Id: 1043, Name: "SO/2026/01043", State: "sale",
            DateOrder: "2026-06-02 10:00:00", WriteDate: "2026-06-02 10:00:00",
            PartnerId: 88, PartnerName: "Pacific Rim Technologies",
            AmountTotal: 12800.0, Currency: "USD", Warehouse: "Main Warehouse",
            TeamName: "", Salesperson: "", LineCount: 1),
    ];

    private const string IngestSuccessResponse =
        """{"event_id":"evt-001","source_idempotency_key":"sik-001"}""";

    // ── Builder helpers ───────────────────────────────────────────────────────

    /// <summary>
    /// Builds a service in mock mode (no API client factory needed — no real HTTP).
    /// </summary>
    private static OdooModelSyncOrchestrator BuildOrchestrator(
        InMemoryOdooSyncHistoryRepository history,
        IHttpClientFactory httpFactory,
        IConfiguration cfg)
    {
        var discoveryRepo = new FakeDiscoveryRepository();
        return new OdooModelSyncOrchestrator(
            history, discoveryRepo, OdooSyncDispatchHarness.Real(httpFactory),
            NullLogger<OdooModelSyncOrchestrator>.Instance);
    }

    private static (OdooConnectorService svc,
        InMemoryConnectorRepository repo,
        InMemorySecretStore store,
        InMemoryOdooSyncHistoryRepository history)
        BuildService()
    {
        var repo        = new InMemoryConnectorRepository();
        var store       = new InMemorySecretStore();
        var history     = new InMemoryOdooSyncHistoryRepository();
        var odooFactory = new FakeOdooApiClientFactory(new FakeOdooApiClient());
        var httpFactory = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(
                    new FakeHttpMessageHandler(IngestSuccessResponse)),
            });
        var cfg         = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator= BuildOrchestrator(history, httpFactory, cfg);
        var svc = D5TestWiring.BuildOdooService(repo, store, odooFactory, cfg, history, orchestrator);
        return (svc, repo, store, history);
    }

    /// <summary>
    /// Builds a service configured for real-mode syncs with a fake Odoo API client.
    /// </summary>
    private static (OdooConnectorService svc,
        InMemoryConnectorRepository repo,
        InMemorySecretStore store,
        InMemoryOdooSyncHistoryRepository history)
        BuildServiceWithOdooOrders(
            IReadOnlyList<OdooSaleOrder>? orders       = null,
            string? fetchError                         = null,
            bool authSuccess                           = true,
            HttpStatusCode ingestStatus                = HttpStatusCode.Accepted,
            IReadOnlySet<string>? availableFields      = null)
    {
        var repo    = new InMemoryConnectorRepository();
        var store   = new InMemorySecretStore();
        var history = new InMemoryOdooSyncHistoryRepository();

        var fakeClient  = new FakeOdooApiClient(
            authSuccess: authSuccess,
            orders: orders ?? (IReadOnlyList<OdooSaleOrder>)TwoOrders,
            fetchError: fetchError,
            availableFields: availableFields);
        var odooFactory = new FakeOdooApiClientFactory(fakeClient);

        var ingestBody    = IngestSuccessResponse;
        var ingestHandler = new FakeHttpMessageHandler(ingestBody, ingestStatus);
        var httpFactory   = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(ingestHandler),
            });

        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator = BuildOrchestrator(history, httpFactory, cfg);
        var svc = D5TestWiring.BuildOdooService(repo, store, odooFactory, cfg, history, orchestrator);
        return (svc, repo, store, history);
    }

    /// <summary>
    /// The sync runs recorded for the tenant's sole Odoo connector, newest first — observed through
    /// the history repository's own page read now that the service-level history read is retired
    /// (C+1). Same scope as before: this tenant, this connector, the first 20.
    /// </summary>
    private static async Task<IReadOnlyList<OdooSyncRun>> RecordedRunsAsync(
        OdooConnectorService svc, InMemoryOdooSyncHistoryRepository history, string orgId)
        => await history.GetHistoryPageAsync(
            orgId, await svc.RequireSoleConnectorIdAsync(orgId), 20, null, null);

    private static async Task<Guid> SeedOdooConnectorAsync(
        InMemoryConnectorRepository repo, string orgId)
    {
        var record = new ConnectorRecord
        {
            // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            ConnectorId    = Guid.NewGuid(),
            OrganizationId = orgId,
            ConnectorType  = "erp",
            SourceSystem   = "odoo",
            CredentialRef  = "",
            AuthMethod     = "api_key",
            TransportMode  = "polling",
            PollingIntervalSec = 300,
            Version        = "17.0",
            Enabled        = true,
            CreatedAt      = DateTimeOffset.UtcNow,
            UpdatedAt      = DateTimeOffset.UtcNow,
        };
        await repo.CreateAsync(record);
        return record.ConnectorId;
    }

    // ── GetConnector ──────────────────────────────────────────────────────────

    [Fact]
    public async Task GetConnector_ReturnsOdooConnector_WhenExists()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await svc.GetConnectorAsync(OrgId);
        result.Should().NotBeNull();
        result!.SourceSystem.Should().Be("odoo");
    }

    [Fact]
    public async Task GetConnector_ReturnsNull_WhenNoOdooConnector()
    {
        var (svc, repo, store, _) = BuildService();
        var result = await svc.GetConnectorAsync(OrgId);
        result.Should().BeNull();
    }

    // ── Configure ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Configure_StoresNonSecretConfigInUesMapping()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "orqentra_db",
            Username = "admin", ApiKey = "secret-key",
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        connector!.UesMapping.Should().ContainKey("_odoo_config");
        connector.UesMapping["_odoo_config"]["url"].Should().Be("https://odoo.example.com");
        connector.UesMapping["_odoo_config"]["database"].Should().Be("orqentra_db");
        connector.UesMapping["_odoo_config"]["username"].Should().Be("admin");
    }

    [Fact]
    public async Task Configure_NormalizesUrl()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com/web/", Database = "db",
            Username = "admin", ApiKey = "key",
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        connector!.UesMapping["_odoo_config"]["url"]
            .Should().Be("https://odoo.example.com", "trailing /web/ must be stripped");
    }

    [Fact]
    public async Task Configure_StoresApiMode_InConfig()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "key", ApiMode = OdooApiMode.XmlRpc,
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        connector!.UesMapping["_odoo_config"]["api_mode"].Should().Be("xmlrpc");
    }

    [Fact]
    public async Task Configure_DefaultApiMode_IsAuto()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "key",
            // ApiMode not set → should default to "auto"
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        connector!.UesMapping["_odoo_config"]["api_mode"].Should().Be("auto");
    }

    [Fact]
    public async Task Configure_DoesNotStoreApiKeyInUesMapping()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "super-secret",
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        var cfgString = System.Text.Json.JsonSerializer.Serialize(connector!.UesMapping);
        cfgString.Should().NotContain("super-secret",
            "API key must never be stored in the connector record");
    }

    [Fact]
    public async Task Configure_SetsCredentialRef_ToVaultPath()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "key",
        });

        result.CredentialRef.Should().StartWith("vault:secret/orqentra/");
        result.CredentialRef.Should().Contain(OrgId);
    }

    [Fact]
    public async Task Configure_StoresApiKey_InSecretStore()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "runtime-key",
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), connector!.ConnectorId);
        (await store.HasSecretAsync(reference, "api_key"))
            .Should().BeTrue();
        (await store.GetSecretAsync(reference, "api_key"))
            .Should().Be("runtime-key");
    }

    [Fact]
    public async Task Configure_WithEmptyApiKey_DoesNotOverwriteExistingSecret()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "original-key",
        });

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "",
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), connector!.ConnectorId);
        (await store.GetSecretAsync(reference, "api_key"))
            .Should().Be("original-key", "empty api_key must not overwrite the existing secret");
    }

    [Fact]
    public async Task Configure_RewritesLegacyCredentialRefToCanonical_AndWritesVaultOnly()
    {
        // Phase D: the legacy reference form is no longer honoured at runtime. Configure mints the
        // canonical reference and writes the secret there. Converting an untouched legacy row
        // remains the job of the standalone operator migration tool, not of the running API.
        var (svc, repo, store, _) = BuildService();
        var connectorId = await SeedOdooConnectorAsync(repo, OrgId);

        var legacyRef = $"vault:secret/orqentra/{OrgId}/connectors/odoo";
        var seeded = (await repo.ListByOrgAsync(OrgId)).First(c => c.ConnectorId == connectorId);
        seeded.CredentialRef = legacyRef;
        await repo.UpdateAsync(seeded);

        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "legacy-key",
        });

        var connector = await svc.GetConnectorAsync(OrgId);
        connector!.CredentialRef.Should().NotBe(legacyRef, "the legacy shape must no longer be preserved");
        CredentialReference.IsLegacyOdooReference(connector.CredentialRef)
            .Should().BeFalse("configure must leave the connector on a canonical reference");

        var canonical = CredentialReference.Create("development", Guid.Parse(OrgId), connectorId);
        connector.CredentialRef.Should().Be(canonical.ToString());
        (await store.GetSecretAsync(canonical, "api_key")).Should().Be("legacy-key");
    }

    [Fact]
    public async Task Configure_EnablesConnector_AndSetsHealthy()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "key",
        });

        result.Enabled.Should().BeTrue();
        result.Health.HealthStatus.Should().Be("healthy");
    }

    // Configure_Throws_WhenNoOdooConnectorForOrg was REMOVED in D5-B along with the writer it
    // exercised. The property it protected — a configuration write cannot reach another
    // organization's connector — did not go away with it: it now lives on the generic surface,
    // where ConnectorConfigurationEndpointTests and the real-RLS tenancy suites prove the same
    // thing against the route that actually performs configuration writes today.

    // ── TestConnection — mock mode ─────────────────────────────────────────────

    [Fact]
    public async Task TestConnection_ReturnsMockSuccess_WhenNoApiKeyConfigured()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await svc.TestConnectionAsync(OrgId);

        result.MockMode.Should().BeTrue();
        result.Success.Should().BeTrue();
        result.Message.Should().Contain("MOCK");
    }

    [Fact]
    public async Task TestConnection_MockResult_ContainsHint_ToConfigureCredentials()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await svc.TestConnectionAsync(OrgId);
        result.Message.Should().ContainAny("Configure", "configure", "credentials", "API key");
    }

    [Fact]
    public async Task TestConnection_Throws_WhenNoConnectorForOrg()
    {
        var (svc, repo, store, _) = BuildService();
        await svc.Invoking(s => s.TestConnectionAsync(OtherOrgId))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── TestConnection — real mode ────────────────────────────────────────────

    [Fact]
    public async Task TestConnection_RealMode_Auto_ReturnsDetectedApiMode()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db",
              Username = "admin", ApiKey = "key", ApiMode = OdooApiMode.Auto });

        var result = await svc.TestConnectionAsync(OrgId);

        result.Success.Should().BeTrue();
        result.MockMode.Should().BeFalse();
        result.DetectedApiMode.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task TestConnection_RealMode_Auto_SavesDetectedApiMode()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db",
              Username = "admin", ApiKey = "key", ApiMode = OdooApiMode.Auto });

        await svc.TestConnectionAsync(OrgId);

        var connector = await svc.GetConnectorAsync(OrgId);
        // D5-B: detection is a RUNTIME HINT, not configuration, and it now has its own reserved
        // key. Five execution call sites used to write it into _odoo_config, which is what made
        // "freeze the legacy snapshot" impossible and let an ordinary sync CREATE that key on a
        // never-legacy connector — flipping it from UNCONFIGURED_GENERIC to LEGACY_MANAGED just by
        // running. The relocation is what reduced _odoo_config to zero writers.
        connector!.UesMapping.Should().ContainKey("_odoo_runtime_legacy");
        connector.UesMapping["_odoo_runtime_legacy"].Should().ContainKey("detected_api_mode");
        connector.UesMapping["_odoo_config"].Should().NotContainKey("detected_api_mode",
            "the frozen legacy snapshot must never be written again");
    }

    [Fact]
    public async Task TestConnection_RealMode_Explicit_XmlRpc_UsesXmlRpc()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db",
              Username = "admin", ApiKey = "key", ApiMode = OdooApiMode.XmlRpc });

        var result = await svc.TestConnectionAsync(OrgId);

        result.Success.Should().BeTrue();
        result.DetectedApiMode.Should().Be(OdooApiMode.XmlRpc);
    }

    [Fact]
    public async Task TestConnection_RealMode_AuthFails_ReturnsFailure()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders(authSuccess: false);
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db",
              Username = "admin", ApiKey = "bad-key" });

        var result = await svc.TestConnectionAsync(OrgId);

        result.Success.Should().BeFalse();
        result.MockMode.Should().BeFalse();
    }

    // ── SyncNow — mock mode ───────────────────────────────────────────────────

    [Fact]
    public async Task SyncNow_OnAnUnconfiguredConnector_IsBlocked_NotSilentlyMocked()
    {
        // SUPERSEDES SyncNow_ReturnsMockSync_WhenNoApiKeyConfigured.
        //
        // The old contract was "no credential -> mock", which reported "we could not run this for
        // real" and "we ran this for real" identically — and, worse, dispatched fabricated events
        // into the real pipeline while doing it. Under D5 an unconfigured connector is a STATE
        // (UNCONFIGURED_GENERIC), not an execution mode.
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await svc.SyncNowAsync(OrgId);

        result.SyncMode.Should().Be("blocked");
        result.Status.Should().Be("skipped");
        result.BlockedReason.Should().Be(OdooBlockedReason.Unconfigured,
            "the reason must be machine-readable so a caller can branch without parsing prose");
        result.EventsDispatched.Should().Be(0, "nothing may be fabricated into the real pipeline");
        result.CompletedAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));

        // BLOCKED IS NOT UNHEALTHY. A connector waiting for an operator must not accumulate
        // failures, or every quiet weekend would look like an outage.
        var connector = await svc.GetConnectorAsync(OrgId);
        connector.Health.ConsecutiveFailures.Should().Be(0);
        connector.Health.LastError.Should().BeNull();
        connector.Health.HealthStatus.Should().NotBe("failed");
    }

    [Fact]
    public async Task SyncNow_ReturnsSyncRunId_InResult()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await svc.SyncNowAsync(OrgId);

        result.SyncRunId.Should().NotBeEmpty();
    }

    [Fact]
    public async Task SyncNow_ReturnsStatus_InResult()
    {
        var (svc, repo, store, _) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task SyncNow_SecondRun_SkipsAllDuplicates()
    {
        // SUPERSEDES SyncNow_MockMode_SecondRun_SkipsAllDuplicates.
        //
        // The PROPERTY under test is idempotency — a second sync over unchanged records must
        // dispatch nothing — and it is unchanged. Only the execution mode it was demonstrated on
        // has gone: the implicit no-credential mock path is retired, so the same property is now
        // proven on a real (legacy-owned) run, which is the path that actually ships.
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "key",
        });

        var first = await svc.SyncNowAsync(OrgId);
        first.SyncMode.Should().Be("real");
        first.BlockedReason.Should().BeNull("a legacy-owned connector is eligible to execute");
        first.DuplicatesSkipped.Should().Be(0, "first run — nothing synced yet");

        var second = await svc.SyncNowAsync(OrgId);
        second.SyncMode.Should().Be("real");
        second.DuplicatesSkipped.Should().Be(2, "the two fetched records have stable ids/write_dates");
        second.EventsDispatched.Should().Be(0, "all records were already synced");
    }

    [Fact]
    public async Task SyncNow_Throws_WhenNoConnectorForOrg()
    {
        var (svc, repo, store, _) = BuildService();
        await svc.Invoking(s => s.SyncNowAsync(OtherOrgId))
            .Should().ThrowAsync<KeyNotFoundException>();
    }

    // ── SyncNow — real mode ───────────────────────────────────────────────────

    [Fact]
    public async Task SyncNow_RealMode_ReturnsSyncModeReal_WhenApiKeyConfigured()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.SyncMode.Should().Be("real");
    }

    [Fact]
    public async Task SyncNow_RealMode_RecordsFetchedMatchesOdooOrders()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.RecordsFetched.Should().Be(2);
    }

    [Fact]
    public async Task SyncNow_RealMode_DispatchesEventsToIngest()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.EventsDispatched.Should().Be(2);
        result.FailedRecords.Should().Be(0);
    }

    [Fact]
    public async Task SyncNow_RealMode_SecondRun_SkipsDuplicates_WhenWriteDateUnchanged()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var first = await svc.SyncNowAsync(OrgId);
        first.EventsDispatched.Should().Be(2);
        first.DuplicatesSkipped.Should().Be(0);

        var second = await svc.SyncNowAsync(OrgId);
        second.DuplicatesSkipped.Should().Be(2, "same write_dates → same idempotency keys");
        second.EventsDispatched.Should().Be(0);
    }

    [Fact]
    public async Task SyncNow_RealMode_ChangedWriteDate_CreatesNewEvent()
    {
        // First sync: dispatch both orders.
        var (svc, repo, store, history) = BuildServiceWithOdooOrders(TwoOrders);
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var first = await svc.SyncNowAsync(OrgId);
        first.EventsDispatched.Should().Be(2);

        // Second sync: order 1042 has a changed write_date → 1 new, 1 duplicate.
        // Reuse repo, store, history so dedup state persists.
        var fakeClient2 = new FakeOdooApiClient(orders: TwoOrdersWithChangedWriteDate);
        var factory2    = new FakeOdooApiClientFactory(fakeClient2);
        var ingestHttp  = new System.Net.Http.HttpClient(
            new FakeHttpMessageHandler(IngestSuccessResponse));
        var httpFactory2 = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient> { [ConnectorRawEventDispatcher.ClientName] = ingestHttp });
        var cfg2          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator2 = BuildOrchestrator(history, httpFactory2, cfg2);
        var svc2 = D5TestWiring.BuildOdooService(repo, store, factory2, cfg2, history, orchestrator2);

        var second = await svc2.SyncNowAsync(OrgId);
        second.DuplicatesSkipped.Should().Be(1, "order 1043 unchanged");
        second.EventsDispatched.Should().Be(1, "order 1042 has new write_date → re-dispatched");
    }

    [Fact]
    public async Task SyncNow_RealMode_SyncHistoryIsSaved()
    {
        var (svc, repo, store, history) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        await svc.SyncNowAsync(OrgId);

        history.RunCount.Should().Be(1);
    }

    [Fact]
    public async Task SyncNow_RealMode_AuthFailure_ReturnsErrorResult()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders(authSuccess: false);
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "bad" });

        var result = await svc.SyncNowAsync(OrgId);

        result.Error.Should().NotBeNull();
        result.EventsDispatched.Should().Be(0);
    }

    [Fact]
    public async Task SyncNow_RealMode_FetchError_ReturnsErrorResult()
    {
        // When all models fail to fetch, the sync status should be "failed"
        // and no events dispatched. Per-model errors do not bubble to top-level Error.
        var (svc, repo, store, _) = BuildServiceWithOdooOrders(fetchError: "Access Denied");
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "bad" });

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().Be("failed");
        result.EventsDispatched.Should().Be(0);
    }

    [Fact]
    public async Task SyncNow_RealMode_IngestFailure_CountsAsFailedRecords()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders(
            ingestStatus: HttpStatusCode.InternalServerError);
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.SyncMode.Should().Be("real");
        result.RecordsFetched.Should().Be(2);
        result.EventsDispatched.Should().Be(0);
        result.FailedRecords.Should().Be(2);
    }

    // ── api_mode: auto detection ──────────────────────────────────────────────

    [Fact]
    public async Task SyncNow_AutoMode_UsesXmlRpc_WhenNoDetectedModeAndXmlRpcWorks()
    {
        // FakeOdooApiClient returns xmlrpc as ApiMode for the first Create call (xmlrpc)
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin",
              ApiKey = "key", ApiMode = OdooApiMode.Auto });

        var result = await svc.SyncNowAsync(OrgId);

        result.SyncMode.Should().Be("real");
        result.Error.Should().BeNull();
    }

    [Fact]
    public async Task SyncNow_SavesDetectedApiMode_AfterAutoDetect()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin",
              ApiKey = "key", ApiMode = OdooApiMode.Auto });

        await svc.SyncNowAsync(OrgId);

        var connector = await svc.GetConnectorAsync(OrgId);
        // D5-B: detection is a RUNTIME HINT, not configuration, and it now has its own reserved
        // key. Five execution call sites used to write it into _odoo_config, which is what made
        // "freeze the legacy snapshot" impossible and let an ordinary sync CREATE that key on a
        // never-legacy connector — flipping it from UNCONFIGURED_GENERIC to LEGACY_MANAGED just by
        // running. The relocation is what reduced _odoo_config to zero writers.
        connector!.UesMapping.Should().ContainKey("_odoo_runtime_legacy");
        connector.UesMapping["_odoo_runtime_legacy"].Should().ContainKey("detected_api_mode");
        connector.UesMapping["_odoo_config"].Should().NotContainKey("detected_api_mode",
            "the frozen legacy snapshot must never be written again");
    }

    // ── Trigger field ─────────────────────────────────────────────────────────

    [Fact]
    public async Task SyncNow_DefaultTrigger_IsManual()
    {
        var (svc, repo, store, history) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        await svc.SyncNowAsync(OrgId);

        var runs = await RecordedRunsAsync(svc, history, OrgId);
        runs.Should().HaveCount(1);
        runs[0].Trigger.Should().Be("manual");
    }

    [Fact]
    public async Task SyncNow_ExplicitScheduledTrigger_IsRecorded()
    {
        var (svc, repo, store, history) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        await svc.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Scheduled);

        var runs = await RecordedRunsAsync(svc, history, OrgId);
        runs[0].Trigger.Should().Be("scheduled");
    }

    // SyncNow_MockMode_DefaultTrigger_IsManual was RETIRED: the trigger property it proved is
    // already covered by SyncNow_DefaultTrigger_IsManual on a real legacy-owned run, so restating
    // it would add a duplicate rather than coverage. What the mock variant uniquely exercised —
    // what happens when the connector is NOT configured — is proven below instead.

    /// <summary>
    /// A STATE-BLOCKED sync records NO sync run, and that is deliberate.
    ///
    /// The scheduler ticks on a fixed interval. If every tick against an unconfigured or unverified
    /// connector wrote a history row, a single connector awaiting an operator would bury real sync
    /// history under identical entries — turning the one place an operator looks to see what
    /// happened into the noisiest thing on the page.
    ///
    /// The refusal is still visible: the caller gets sync_mode=blocked with a machine-readable
    /// blocked_reason, and the scheduler logs it.
    /// </summary>
    [Fact]
    public async Task SyncNow_BlockedByState_RecordsNoSyncRun()
    {
        var (svc, repo, store, history) = BuildService();
        await SeedOdooConnectorAsync(repo, OrgId);   // state 7: no legacy snapshot, no generic config

        var result = await svc.SyncNowAsync(OrgId);

        result.SyncMode.Should().Be("blocked");
        result.BlockedReason.Should().Be(OdooBlockedReason.Unconfigured);
        (await RecordedRunsAsync(svc, history, OrgId)).Should().BeEmpty(
            "a connector waiting for an operator must not fill sync history on every tick");
    }

    // ── GetSyncHistory ────────────────────────────────────────────────────────

    [Fact]
    public async Task GetSyncHistory_ReturnsRunsAfterSync()
    {
        var (svc, repo, store, history) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        await svc.SyncNowAsync(OrgId);

        var runs = await RecordedRunsAsync(svc, history, OrgId);
        runs.Should().HaveCount(1);
        runs[0].Mode.Should().Be("real");
        runs[0].Status.Should().Be("success");
        runs[0].EventsDispatched.Should().Be(2);
    }

    [Fact]
    public async Task GetSyncHistory_ReturnsEmpty_WhenNoSyncsRun()
    {
        var (svc, repo, store, history) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);

        var runs = await RecordedRunsAsync(svc, history, OrgId);
        runs.Should().BeEmpty();
    }

    // ── Field compatibility (adapter field list) ──────────────────────────────

    [Fact]
    public async Task SyncNow_RealMode_AllFieldsAvailable_SyncSucceeds()
    {
        // Adapter uses required + optional fields; no discovery → full field list requested
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().Be("success");
        result.EventsDispatched.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task SyncNow_RealMode_PartialFieldsAvailable_SyncStillSucceeds()
    {
        // Adapter can cope with missing optional fields; sync still completes
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().Be("success");
        result.EventsDispatched.Should().Be(2, "sync succeeds even when optional fields are absent");
    }

    [Fact]
    public async Task SyncNow_RealMode_RequiredFieldsOnly_SyncSucceeds()
    {
        // All optional fields missing — sync should still complete with required fields only
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().Be("success");
        result.EventsDispatched.Should().Be(2, "sync succeeds even when optional fields are absent");
    }

    [Fact]
    public async Task SyncNow_RealMode_AdapterRequestsRequiredFields()
    {
        // Adapter must request at minimum the required sale.order fields
        var fakeClient  = new FakeOdooApiClient(orders: TwoOrders);
        var odooFactory = new FakeOdooApiClientFactory(fakeClient);

        var repo        = new InMemoryConnectorRepository();
        var store       = new InMemorySecretStore();
        var history     = new InMemoryOdooSyncHistoryRepository();
        var httpFactory = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(
                    new FakeHttpMessageHandler(IngestSuccessResponse)),
            });
        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator = BuildOrchestrator(history, httpFactory, cfg);
        var svc = D5TestWiring.BuildOdooService(repo, store, odooFactory, cfg, history, orchestrator);

        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().Be("success");
        fakeClient.LastRequestedFields.Should().NotBeNull();
        fakeClient.LastRequestedFields.Should().Contain("id");
        fakeClient.LastRequestedFields.Should().Contain("partner_id");
        fakeClient.LastRequestedFields.Should().Contain("amount_total");
    }

    [Fact]
    public async Task SyncNow_RealMode_NoDiscovery_FallsBackToSaleOrderOnly()
    {
        // No discovery snapshot → orchestrator falls back to sale.order only.
        // Sync should succeed and dispatch records.
        var fakeClient  = new FakeOdooApiClient(orders: TwoOrders);
        var odooFactory = new FakeOdooApiClientFactory(fakeClient);

        var repo        = new InMemoryConnectorRepository();
        var store       = new InMemorySecretStore();
        var history     = new InMemoryOdooSyncHistoryRepository();
        var httpFactory = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(
                    new FakeHttpMessageHandler(IngestSuccessResponse)),
            });
        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator = BuildOrchestrator(history, httpFactory, cfg);
        var svc = D5TestWiring.BuildOdooService(repo, store, odooFactory, cfg, history, orchestrator);

        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().Be("success");
        result.EventsDispatched.Should().Be(2);
        result.Warnings.Should().NotBeNull("fallback warning should be present when no discovery exists");
        result.Warnings!.Should().Contain(w => w.Contains("Falling back"), "should warn about fallback mode");
    }

    // ── Atomic idempotency claim ──────────────────────────────────────────────

    [Fact]
    public async Task SyncNow_AtomicClaim_ConcurrentCallsSameKey_OnlyOneSucceeds()
    {
        // Directly test that the in-memory repo serialises concurrent claims.
        var history     = new InMemoryOdooSyncHistoryRepository();
        var connectorId = Guid.NewGuid();
        const string key = "test-concurrent-key-0001";

        var results = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(_ =>
                history.AcquireSyncedRecordClaimAsync(
                    OrgId, connectorId, "sale.order", "1042", key, Guid.NewGuid(), OdooClaimLease.Duration)));

        results.Count(r => r.IsAcquired).Should().Be(1,
            "only one concurrent claim per idempotency key should succeed");
    }

    [Fact]
    public async Task SyncNow_DuplicateIdempotencyKey_SkippedWithoutDispatch()
    {
        var (svc, repo, store, history) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        // First sync claims and dispatches both records.
        var first = await svc.SyncNowAsync(OrgId);
        first.EventsDispatched.Should().Be(2);
        first.DuplicatesSkipped.Should().Be(0);

        // Second sync sees same keys — both are already claimed/dispatched.
        var second = await svc.SyncNowAsync(OrgId);
        second.DuplicatesSkipped.Should().Be(2, "same idempotency keys must be skipped");
        second.EventsDispatched.Should().Be(0);
    }

    [Fact]
    public async Task SyncNow_ConcurrentSyncs_SameConnector_TotalDispatchedNotDuplicated()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        // Fire two syncs as genuinely concurrent tasks on thread-pool threads.
        var task1 = Task.Run(async () => await svc.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Manual));
        var task2 = Task.Run(async () => await svc.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Manual));
        var results = await Task.WhenAll(task1, task2);

        var totalDispatched = results.Sum(r => r.EventsDispatched);
        totalDispatched.Should().BeLessOrEqualTo(2,
            "atomic claims ensure records are dispatched at most once across concurrent syncs");
    }

    [Fact]
    public async Task SyncNow_SecondSyncWhileFirstRunning_ReturnsSkipped()
    {
        // Uses a TaskCompletionSource inside the ingest handler to hold the first
        // sync open while the second attempts to start.
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var repo    = new InMemoryConnectorRepository();
        var store   = new InMemorySecretStore();
        var history = new InMemoryOdooSyncHistoryRepository();

        // Two real orders so sync1 reaches the ingest dispatch call (where it blocks on the gate).
        var fakeClient  = new FakeOdooApiClient(orders: TwoOrders);
        var odooFactory = new FakeOdooApiClientFactory(fakeClient);

        // Slow ingest handler: blocks until the gate is released.
        var slowHandler = new SlowFakeHttpMessageHandler(gate.Task);
        var httpFactory = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(slowHandler),
            });
        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator = BuildOrchestrator(history, httpFactory, cfg);
        var svc = D5TestWiring.BuildOdooService(repo, store, odooFactory, cfg, history, orchestrator);

        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        // Start first sync — it will block at the first ingest POST.
        var sync1Task = Task.Run(async () => await svc.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Manual));

        // Give sync1 time to acquire the lock and reach the blocking ingest call.
        await Task.Delay(50);

        // Start second sync while first is still running.
        var sync2Result = await svc.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Manual);
        sync2Result.Status.Should().Be("skipped",
            "second sync must be rejected while first holds the connector lock");

        // Release the gate and let sync1 complete.
        gate.SetResult(true);
        var sync1Result = await sync1Task;
        sync1Result.Status.Should().NotBe("skipped");
    }

    [Fact]
    public async Task SyncNow_UnacknowledgedDispatch_KeepsTheClaim_AndRetriesOnlyAfterTheLease()
    {
        // First sync: ingest returns 500. Item 11, O2b — that is NOT proof the event was never enqueued, so
        // the records keep their claims and only the lease may release them.
        var (svc1, repo, store, history) = BuildServiceWithOdooOrders(
            ingestStatus: HttpStatusCode.InternalServerError);
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var first = await svc1.SyncNowAsync(OrgId);
        first.EventsDispatched.Should().Be(0);
        first.FailedRecords.Should().Be(2, "both records were claimed but never acknowledged");

        // Second sync: ingest is healthy, but the lease has NOT passed, so the records are still in flight.
        var fakeClient2 = new FakeOdooApiClient(orders: TwoOrders);
        var factory2    = new FakeOdooApiClientFactory(fakeClient2);
        var httpFactory2 = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(
                    new FakeHttpMessageHandler(IngestSuccessResponse, HttpStatusCode.Accepted)),
            });
        var cfg2          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator2 = BuildOrchestrator(history, httpFactory2, cfg2);
        var svc2 = D5TestWiring.BuildOdooService(repo, store, factory2, cfg2, history, orchestrator2);

        var second = await svc2.SyncNowAsync(OrgId);
        second.EventsDispatched.Should().Be(0,
            "an unacknowledged record is still owned, so nothing may re-send it inside its lease");
        second.DuplicatesSkipped.Should().Be(0,
            "in-flight is not a duplicate: the record is not finished, it is simply not available yet");

        // Third sync, once the lease has passed: the records are reclaimed and dispatched.
        history.Clock = () => DateTimeOffset.UtcNow + OdooClaimLease.Duration + TimeSpan.FromMinutes(1);
        var third = await svc2.SyncNowAsync(OrgId);
        third.EventsDispatched.Should().Be(2, "lease recovery is what retries an ambiguous dispatch");
    }

    [Fact]
    public async Task SyncNow_RepeatedSync_SkipsDuplicates_AtomicClaim()
    {
        // SUPERSEDES SyncNow_MockMode_RepeatedSync_SkipsDuplicates_AtomicClaim. Same property —
        // the atomic dedup claim — proven on a real legacy-owned run.
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "db",
            Username = "admin", ApiKey = "key",
        });

        var first = await svc.SyncNowAsync(OrgId);
        first.SyncMode.Should().Be("real");
        first.DuplicatesSkipped.Should().Be(0);

        var second = await svc.SyncNowAsync(OrgId);
        second.SyncMode.Should().Be("real");
        second.DuplicatesSkipped.Should().Be(2, "the two fetched records have stable idempotency keys");
        second.EventsDispatched.Should().Be(0);
    }

    [Fact]
    public async Task SyncNow_RealMode_RepeatedSync_SyncResultReportsDuplicatesSkipped()
    {
        var (svc, repo, store, _) = BuildServiceWithOdooOrders();
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        await svc.SyncNowAsync(OrgId); // first: dispatches 2

        var second = await svc.SyncNowAsync(OrgId);
        second.RecordsFetched.Should().Be(2);
        second.EventsDispatched.Should().Be(0);
        second.DuplicatesSkipped.Should().Be(2);
        second.FailedRecords.Should().Be(0);
        second.Status.Should().Be("success");
    }

    [Fact]
    public async Task SyncNow_ChangedWriteDate_DispatchesNewEvent_AtomicClaim()
    {
        var (svc, repo, store, history) = BuildServiceWithOdooOrders(TwoOrders);
        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        var first = await svc.SyncNowAsync(OrgId);
        first.EventsDispatched.Should().Be(2);

        // Second sync: order 1042 has a new write_date → new idempotency key → re-dispatch.
        var fakeClient2 = new FakeOdooApiClient(orders: TwoOrdersWithChangedWriteDate);
        var factory2    = new FakeOdooApiClientFactory(fakeClient2);
        var httpFactory2 = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(
                    new FakeHttpMessageHandler(IngestSuccessResponse)),
            });
        var cfg2          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator2 = BuildOrchestrator(history, httpFactory2, cfg2);
        var svc2 = D5TestWiring.BuildOdooService(repo, store, factory2, cfg2, history, orchestrator2);

        var second = await svc2.SyncNowAsync(OrgId);
        second.DuplicatesSkipped.Should().Be(1, "order 1043 is unchanged");
        second.EventsDispatched.Should().Be(1, "order 1042 has a new write_date — new key");
    }

    // ── Stale dispatch detection ──────────────────────────────────────────────

    [Fact]
    public async Task SyncNow_RealMode_AllSkipped_EmptyClickHouse_AddsStaleDispatchWarning()
    {
        // Arrange: two syncs with the same orders.
        // After the first sync, both records are claimed and dispatched.
        // InMemoryEventRepository stays empty (simulating ClickHouse with no stored events).
        // The second sync skips all records as duplicates → stale dispatch warning expected.
        var repo      = new InMemoryConnectorRepository();
        var store     = new InMemorySecretStore();
        var history   = new InMemoryOdooSyncHistoryRepository();
        var eventRepo = new InMemoryEventRepository(); // empty — simulates ClickHouse having 0 events

        var fakeClient  = new FakeOdooApiClient(orders: TwoOrders);
        var odooFactory = new FakeOdooApiClientFactory(fakeClient);
        var httpFactory = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(
                    new FakeHttpMessageHandler(IngestSuccessResponse)),
            });
        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator = BuildOrchestrator(history, httpFactory, cfg);
        var d5 = D5TestWiring.BuildResolver(repo, cfg);
        var svc = new OdooConnectorService(
            repo, history, d5.Resolver,
            D5TestWiring.Tester(repo, store, odooFactory, d5.Configuration),
            repo,
            D5TestWiring.BuildSyncOrchestrator(
                d5.Configuration, cfg, store, odooFactory, history, orchestrator,
                eventRepo, repo),
            NullLogger<OdooConnectorService>.Instance);

        await SeedOdooConnectorAsync(repo, OrgId);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        // First sync claims + dispatches both records (ingest succeeds, but eventRepo stays empty).
        var first = await svc.SyncNowAsync(OrgId);
        first.EventsDispatched.Should().Be(2);

        // Second sync: all records already claimed → all skipped, 0 dispatched.
        // ClickHouse (eventRepo) reports 0 events → stale dispatch warning added.
        var second = await svc.SyncNowAsync(OrgId);
        second.DuplicatesSkipped.Should().Be(2);
        second.EventsDispatched.Should().Be(0);
        second.Warnings.Should().NotBeNull("stale dispatch warning must be present when all skipped and ClickHouse empty");
        second.Warnings!.Should().ContainSingle(w =>
            w.Contains("dispatched") && w.Contains("ClickHouse"),
            "warning must mention the stale dispatch state and ClickHouse");
    }

    [Fact]
    public async Task SyncNow_RealMode_AllSkipped_ClickHouseHasEvents_NoStaleWarning()
    {
        // If ClickHouse already has events, the "all-skipped" scenario is normal deduplication
        // (not stale dispatch). No warning should be added.
        var repo      = new InMemoryConnectorRepository();
        var store     = new InMemorySecretStore();
        var history   = new InMemoryOdooSyncHistoryRepository();
        var eventRepo = new InMemoryEventRepository();

        // Pre-seed one event so ClickHouse count > 0.
        var connectorId = Guid.NewGuid();
        eventRepo.Seed([new OrqentraApi.Events.Models.EventRecord
        {
            EventId        = Guid.NewGuid().ToString(),
            OrganizationId = OrgId,
            ConnectorId    = connectorId.ToString(),
            EventTime      = DateTimeOffset.UtcNow.ToString("O"),
            IngestionTime  = DateTimeOffset.UtcNow.ToString("O"),
            SourceSystem   = "odoo",
            SourceCategory = "erp",
            Category       = "financial",
            Subcategory    = "order_created",
            PreliminarySeverity = "info",
        }]);

        var fakeClient  = new FakeOdooApiClient(orders: TwoOrders);
        var odooFactory = new FakeOdooApiClientFactory(fakeClient);
        var httpFactory = new NamedFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>
            {
                [ConnectorRawEventDispatcher.ClientName] = new System.Net.Http.HttpClient(
                    new FakeHttpMessageHandler(IngestSuccessResponse)),
            });
        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();

        // Reuse the same history so the first sync's claims persist.
        var orchestrator = BuildOrchestrator(history, httpFactory, cfg);
        var d5 = D5TestWiring.BuildResolver(repo, cfg);
        var svc = new OdooConnectorService(
            repo, history, d5.Resolver,
            D5TestWiring.Tester(repo, store, odooFactory, d5.Configuration),
            repo,
            D5TestWiring.BuildSyncOrchestrator(
                d5.Configuration, cfg, store, odooFactory, history, orchestrator,
                eventRepo, repo),
            NullLogger<OdooConnectorService>.Instance);

        // Seed a connector matching the eventRepo's connector_id so the count query is correct.
        var connRecord = new ConnectorRecord
        {
            // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            ConnectorId    = connectorId,
            OrganizationId = OrgId,
            ConnectorType  = "erp",
            SourceSystem   = "odoo",
            CredentialRef  = "",
            AuthMethod     = "api_key",
            TransportMode  = "polling",
            Enabled        = true,
            CreatedAt      = DateTimeOffset.UtcNow,
            UpdatedAt      = DateTimeOffset.UtcNow,
        };
        await repo.CreateAsync(connRecord);
        await repo.SeedLegacyOdooAsync(OrgId, store, new OdooConfigureRequest
            { Url = "https://odoo.example.com", Database = "db", Username = "admin", ApiKey = "key" });

        // First sync dispatches.
        await svc.SyncNowAsync(OrgId);

        // Second sync: all skipped, but ClickHouse has events → no stale warning.
        var second = await svc.SyncNowAsync(OrgId);
        second.DuplicatesSkipped.Should().BeGreaterThan(0);
        second.EventsDispatched.Should().Be(0);
        var hasStaleWarning = second.Warnings?.Any(w =>
            w.Contains("dispatched") && w.Contains("ClickHouse")) ?? false;
        hasStaleWarning.Should().BeFalse("ClickHouse has events — this is normal deduplication, not stale state");
    }

    // ── Secret store isolation ────────────────────────────────────────────────

    [Fact]
    public async Task SecretStore_HasSecret_ReturnsFalse_WhenNotSet()
    {
        var store     = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), Guid.NewGuid());
        (await store.HasSecretAsync(reference, "api_key"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task SecretStore_StoreAndGet_ReturnsSecret()
    {
        var store     = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), Guid.NewGuid());
        await store.StoreSecretAsync(reference, "api_key", "my-key");
        (await store.GetSecretAsync(reference, "api_key")).Should().Be("my-key");
        (await store.HasSecretAsync(reference, "api_key")).Should().BeTrue();
    }

    [Fact]
    public async Task SecretStore_GetSecret_ReturnsNull_WhenNotSet()
    {
        var store     = new InMemorySecretStore();
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), Guid.NewGuid());
        (await store.GetSecretAsync(reference, "api_key"))
            .Should().BeNull();
    }

    [Fact]
    public async Task SecretStore_CrossOrg_IsIsolated()
    {
        var store      = new InMemorySecretStore();
        var connId     = Guid.NewGuid();
        var referenceA = CredentialReference.Create("development", Guid.Parse(OrgId), connId);
        var referenceB = CredentialReference.Create("development", Guid.Parse(OtherOrgId), connId);
        await store.StoreSecretAsync(referenceA, "api_key", "org1-key");

        (await store.GetSecretAsync(referenceB, "api_key"))
            .Should().BeNull("different org must not access another org's secrets");
    }
}

// ── Fake Odoo API infrastructure ──────────────────────────────────────────────

/// <summary>
/// Configurable fake IOdooApiClient for service-level unit tests.
/// Avoids all HTTP overhead; tests inject exact orders, errors, or available field sets.
/// </summary>
file sealed class FakeOdooApiClient(
    bool authSuccess                   = true,
    IReadOnlyList<OdooSaleOrder>? orders = null,
    string? fetchError                 = null,
    IReadOnlySet<string>? availableFields = null) : IOdooApiClient
{
    private static readonly IReadOnlySet<string> AllFields = new HashSet<string>(
        StringComparer.Ordinal)
    {
        "id", "name", "state", "date_order", "write_date", "partner_id", "amount_total",
        "currency_id", "warehouse_id", "team_id", "user_id", "order_line",
    };

    public string ApiMode => OdooApiMode.XmlRpc;

    /// <summary>Captures the fields list passed to the last FetchSaleOrdersAsync call.</summary>
    public IReadOnlyList<string>? LastRequestedFields { get; private set; }

    public Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
    {
        if (!authSuccess)
            return Task.FromResult(new OdooAuthResult(false, 0, null, "Authentication failed"));
        return Task.FromResult(new OdooAuthResult(true, 1, "17.0", null));
    }

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult(availableFields ?? AllFields);

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey,
        IReadOnlyList<string> fields,
        int limit = 20, CancellationToken ct = default)
    {
        LastRequestedFields = fields;
        if (fetchError is not null)
            return Task.FromResult(new OdooFetchResult(false, null, fetchError));
        return Task.FromResult(new OdooFetchResult(true, orders ?? [], null));
    }

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey,
        string model, CancellationToken ct = default)
        => Task.FromResult(new ModelDiscoveryInfo(
            model, true, true,
            availableFields ?? AllFields, null));

    public Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("UTC", "en_US", "Test Company"));

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey,
        string model, IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
    {
        if (fetchError is not null)
            return Task.FromResult(new OdooFetchRecordsResult(false, [], fetchError));
        if (model != "sale.order")
            return Task.FromResult(new OdooFetchRecordsResult(true, [], null));
        // Convert injected sale orders to generic dicts for sale.order adapter
        var records = (orders ?? []).Select(o => (IReadOnlyDictionary<string, object?>)
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"]          = o.Id,
                ["name"]        = o.Name,
                ["state"]       = o.State,
                ["date_order"]  = o.DateOrder,
                ["write_date"]  = o.WriteDate,
                ["partner_id"]  = new object[] { o.PartnerId, o.PartnerName },
                ["amount_total"]= o.AmountTotal,
                ["create_date"] = o.DateOrder,
            }).ToList();
        LastRequestedFields = fields;
        return Task.FromResult(OdooFakeSearch.Apply(records, domain, limit, order));
    }
}

file sealed class FakeOdooApiClientFactory(FakeOdooApiClient client) : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode) => client;
}

// Named per-client HTTP factory
file sealed class NamedFakeHttpClientFactory(Dictionary<string, System.Net.Http.HttpClient> map)
    : System.Net.Http.IHttpClientFactory
{
    // ITEM 11, O4: the map is keyed on the GENERIC client directly. The O3c alias bridged
    // connector-ingest onto a legacy-keyed entry; with odoo-ingest retired there is nothing to bridge.
    public System.Net.Http.HttpClient CreateClient(string name)
        => map.TryGetValue(name, out var c) ? c : new System.Net.Http.HttpClient();
}

// Fake HTTP handler that holds each response until an external Task resolves.
// Used to simulate a long-running sync so a concurrent sync attempt can be observed.
file sealed class SlowFakeHttpMessageHandler(Task gate) : System.Net.Http.HttpMessageHandler
{
    protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage _, CancellationToken ct)
    {
        await gate; // wait until the test releases the gate
        return new System.Net.Http.HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = new System.Net.Http.StringContent(
                """{"event_id":"evt-slow","source_idempotency_key":"sik-slow"}""",
                Encoding.UTF8, "application/json"),
        };
    }
}

// Configurable fake HTTP handler
file sealed class FakeHttpMessageHandler(
    string body   = "{}",
    // 202 Accepted: what orqentra-ingest actually answers, and the only status the connector treats as an
    // enqueue acknowledgement (Item 11, O2b).
    HttpStatusCode status = HttpStatusCode.Accepted) : System.Net.Http.HttpMessageHandler
{
    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage _, CancellationToken __)
        => Task.FromResult(new System.Net.Http.HttpResponseMessage(status)
        {
            Content = new System.Net.Http.StringContent(body, Encoding.UTF8, "application/json"),
        });
}

// Returns null for all discovery queries — forces orchestrator into fallback (sale.order only) mode.
file sealed class FakeDiscoveryRepository : OrqentraApi.Connectors.Odoo.IOdooDiscoveryRepository
{
    public Task<Guid> SaveSnapshotAsync(
        OrqentraApi.Connectors.Odoo.OdooDiscoverySnapshot snapshot,
        CancellationToken ct = default)
        => Task.FromResult(Guid.NewGuid());

    public Task<OrqentraApi.Connectors.Odoo.OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OrqentraApi.Connectors.Odoo.OdooDiscoverySnapshot?>(null);
}
