using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Unit tests for OdooDiscoveryService using in-memory fakes for all external dependencies.
/// Verifies SaaS-safe discovery: handles missing models, access denied, partial fields,
/// tenant isolation, and confirms API keys are never exposed in responses.
/// </summary>
public sealed class OdooDiscoveryServiceTests
{
    private const string OrgId      = "00000000-0000-0000-0000-000000000001";
    private const string OtherOrgId = "00000000-0000-0000-0000-000000000002";

    // ── 1. Happy path: sale.order available ───────────────────────────────────

    [Fact]
    public async Task RunDiscovery_SaleOrderAvailable_ReturnsAvailableSalesDomain()
    {
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        snap.Status.Should().Be("success");
        var salesDomain = snap.SyncPlan.Domains.FirstOrDefault(d => d.Domain == "sales");
        salesDomain.Should().NotBeNull();
        salesDomain!.Status.Should().Be("available");

        var saleOrder = salesDomain.Models.FirstOrDefault(m => m.Model == "sale.order");
        saleOrder.Should().NotBeNull();
        saleOrder!.Available.Should().BeTrue();
        saleOrder.Accessible.Should().BeTrue();
    }

    // ── 2. Missing model does not crash discovery ─────────────────────────────

    [Fact]
    public async Task RunDiscovery_ModelMissing_MarksModelUnavailable()
    {
        var missing = new HashSet<string>(StringComparer.Ordinal) { "mrp.production" };
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true, missingModels: missing));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        snap.Status.Should().Be("success");
        var mfgDomain = snap.SyncPlan.Domains.FirstOrDefault(d => d.Domain == "manufacturing");
        mfgDomain.Should().NotBeNull();
        var mrpModel = mfgDomain!.Models.FirstOrDefault(m => m.Model == "mrp.production");
        mrpModel.Should().NotBeNull();
        mrpModel!.Available.Should().BeFalse();
        mrpModel.Accessible.Should().BeFalse();
    }

    // ── 3. Access denied does not crash discovery ─────────────────────────────

    [Fact]
    public async Task RunDiscovery_AccessDenied_MarksModelNoAccess()
    {
        var denied = new HashSet<string>(StringComparer.Ordinal) { "account.move" };
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true, accessDeniedModels: denied));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        snap.Status.Should().Be("success");
        var financeDomain = snap.SyncPlan.Domains.FirstOrDefault(d => d.Domain == "finance");
        financeDomain.Should().NotBeNull();
        var acctMove = financeDomain!.Models.FirstOrDefault(m => m.Model == "account.move");
        acctMove.Should().NotBeNull();
        acctMove!.Available.Should().BeTrue();   // model exists
        acctMove.Accessible.Should().BeFalse();  // but not accessible
        acctMove.AccessError.Should().NotBeNullOrEmpty();
    }

    // ── 4. Partial fields: model available but missing recommended fields ─────

    [Fact]
    public async Task RunDiscovery_PartialFields_MarksRequiredFieldsUnavailable()
    {
        // sale.order missing amount_total
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true,
                partialFieldsModel: "sale.order",
                partialFieldsSet: new HashSet<string>(StringComparer.Ordinal)
                {
                    "id", "name", "state", "date_order", "partner_id"
                    // missing: amount_total
                }));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        var saleOrder = snap.SyncPlan.Domains
            .SelectMany(d => d.Models)
            .FirstOrDefault(m => m.Model == "sale.order");
        saleOrder.Should().NotBeNull();
        saleOrder!.RequiredFieldsAvailable.Should().BeFalse();
        saleOrder.MissingFields.Should().Contain("amount_total");
        saleOrder.Warnings.Should().NotBeEmpty();
    }

    // ── 5. Core models appear in recommended sync list ────────────────────────

    [Fact]
    public async Task RunDiscovery_BuildsSyncPlanWithCoreModels()
    {
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        snap.SyncPlan.RecommendedNextSyncs.Should().Contain("sale.order");
        snap.SyncPlan.RecommendedNextSyncs.Should().Contain("res.partner");
    }

    // ── 6. Unavailable domains are marked unavailable ─────────────────────────

    [Fact]
    public async Task RunDiscovery_SkipsUnavailableDomains()
    {
        // All POS models unavailable
        var missing = new HashSet<string>(StringComparer.Ordinal)
        {
            "pos.order", "pos.order.line", "pos.session", "pos.config",
        };
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true, missingModels: missing));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        var pos = snap.SyncPlan.Domains.FirstOrDefault(d => d.Domain == "pos");
        pos.Should().NotBeNull();
        pos!.Status.Should().Be("unavailable");
    }

    // ── 7. Snapshot is persisted ──────────────────────────────────────────────

    [Fact]
    public async Task RunDiscovery_PersistsSnapshot()
    {
        var (svc, repo, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        repo.SavedSnapshots.Should().HaveCount(1);
        repo.SavedSnapshots[0].OrganizationId.Should().Be(OrgId);
        repo.SavedSnapshots[0].Status.Should().Be("success");
    }

    // ── 8. API key never appears in snapshot ──────────────────────────────────

    [Fact]
    public async Task RunDiscovery_NeverExposesApiKey()
    {
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        // Serialize the snapshot and check that no field contains the test API key
        var json = System.Text.Json.JsonSerializer.Serialize(snap);
        json.Should().NotContain("super-secret-key",
            "API key must never appear in discovery responses");
    }

    // ── 9. Multi-tenant: organization_id is respected ─────────────────────────

    [Fact]
    public async Task RunDiscovery_MultiTenant_OrganizationIdRespected()
    {
        var (svc, repo, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true));

        await svc.RunDiscoveryAsync(conn, OrgId);
        await svc.RunDiscoveryAsync(conn, OtherOrgId);

        repo.SavedSnapshots.Should().HaveCount(2);
        repo.SavedSnapshots.Select(s => s.OrganizationId)
            .Should().BeEquivalentTo(new[] { OrgId, OtherOrgId });
    }

    // ── 10. Sync plan marks partial models correctly ──────────────────────────

    [Fact]
    public async Task SyncPlan_MarksPartialDomain_WhenSomeModelsInaccessible()
    {
        // account.move accessible, account.payment denied
        var denied = new HashSet<string>(StringComparer.Ordinal) { "account.payment" };
        var (svc, _, conn) = BuildService(
            new DiscoveryFakeApiClient(allAccessible: true, accessDeniedModels: denied));

        var snap = await svc.RunDiscoveryAsync(conn, OrgId);

        var finance = snap.SyncPlan.Domains.FirstOrDefault(d => d.Domain == "finance");
        finance.Should().NotBeNull();
        finance!.Status.Should().Be("partial");
    }

    // ── Builder ───────────────────────────────────────────────────────────────

    private static (OdooDiscoveryService svc, DiscoveryRepoCapture repo, IOdooConnectorService connectors)
        BuildService(IOdooApiClient apiClient)
    {
        var repo        = new DiscoveryRepoCapture();
        var connRepo    = new InMemoryConnectorRepository();
        var store       = new InMemorySecretStore();
        var odooFactory = new DiscoveryFakeApiClientFactory(apiClient);
        var cfg         = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();

        // Set up an Odoo connector for each test org
        foreach (var orgId in new[] { OrgId, OtherOrgId })
        {
            var connector = MakeConnector(orgId);
            connRepo.CreateAsync(connector).Wait();
            // Store a fake API key (not the real one — never logged)
            var reference = OrqentraApi.Secrets.CredentialReference.Parse(
                connector.CredentialRef, "development", Guid.Parse(orgId), connector.ConnectorId);
            store.StoreSecretAsync(reference, "api_key", "super-secret-key").Wait();
        }

        var httpFactory  = new DiscoveryFakeHttpClientFactory(
            new Dictionary<string, System.Net.Http.HttpClient>());
        var historyRepo  = new InMemoryOdooSyncHistoryRepository();
        var discoverRepo = new NullDiscoveryRepository();
        var orchestrator = new OdooModelSyncOrchestrator(
            historyRepo, discoverRepo, OdooSyncDispatchHarness.Real(httpFactory),
            NullLogger<OdooModelSyncOrchestrator>.Instance);
        var d5 = D5TestWiring.BuildResolver(connRepo, cfg);
        var connSvc = new OdooConnectorService(
            connRepo, httpFactory, cfg, historyRepo, d5.Resolver,
            D5TestWiring.Tester(connRepo, store, odooFactory, d5.Configuration),
            connRepo,
            D5TestWiring.BuildSyncOrchestrator(
                d5.Configuration, cfg, store, odooFactory, historyRepo, orchestrator,
                new InMemoryEventRepository(), connRepo),
            NullLogger<OdooConnectorService>.Instance);

        // ONE resolver for the service and for discovery: in production they read the same row, so
        // a rig that gave them separate state could prove eligibility behaviour that cannot occur.
        var svc = D5TestWiring.BuildDiscoveryService(
            repo, store, odooFactory, d5.Configuration, cfg);

        return (svc, repo, connSvc);
    }

    private static ConnectorRecord MakeConnector(string orgId)
    {
        var connectorId = Guid.NewGuid();
        var c = new ConnectorRecord
        {
            ConnectorId    = connectorId,
            OrganizationId = orgId,
            ConnectorType  = "erp",
            SourceSystem   = "odoo",
            CredentialRef  = OrqentraApi.Secrets.CredentialReference.Create(
                "development", Guid.Parse(orgId), connectorId).ToString(),
            AuthMethod     = "api_key",
            TransportMode  = "polling",
            Enabled        = true,
            UpdatedAt      = DateTimeOffset.UtcNow,
            CreatedAt      = DateTimeOffset.UtcNow,
            Health         = new ConnectorHealth { HealthStatus = "healthy" },
        };
        c.UesMapping["_odoo_config"] = new Dictionary<string, string>
        {
            ["url"]      = "https://odoo.example.com",
            ["database"] = "testdb",
            ["username"] = "admin",
            ["api_mode"] = OdooApiMode.XmlRpc,
        };
        return c;
    }
}

// ── In-memory discovery repository for tests (non-file-local so it can be in return signature) ──

internal sealed class DiscoveryRepoCapture : IOdooDiscoveryRepository
{
    public List<OdooDiscoverySnapshot> SavedSnapshots { get; } = new();

    public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snap, CancellationToken ct = default)
    {
        SavedSnapshots.Add(snap);
        return Task.FromResult(snap.SnapshotId);
    }

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooDiscoverySnapshot?>(
            SavedSnapshots.LastOrDefault(s => s.OrganizationId == organizationId));
}

// ── Configurable fake API client for discovery tests ──────────────────────────

file sealed class DiscoveryFakeApiClient(
    bool allAccessible                      = true,
    IReadOnlySet<string>? missingModels     = null,
    IReadOnlySet<string>? accessDeniedModels = null,
    string? partialFieldsModel              = null,
    IReadOnlySet<string>? partialFieldsSet  = null) : IOdooApiClient
{
    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 1, "17.0", null));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
    {
        if (missingModels?.Contains(model) == true)
            return Task.FromResult<IReadOnlySet<string>>(
                new HashSet<string>(StringComparer.Ordinal));
        return Task.FromResult<IReadOnlySet<string>>(
            new HashSet<string>(["id", "name", "write_date"], StringComparer.Ordinal));
    }

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey,
        IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchResult(true, [], null));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey,
        string model, CancellationToken ct = default)
    {
        if (missingModels?.Contains(model) == true)
            return Task.FromResult(new ModelDiscoveryInfo(
                model, false, false,
                new HashSet<string>(StringComparer.Ordinal),
                "Model not found"));

        if (accessDeniedModels?.Contains(model) == true)
            return Task.FromResult(new ModelDiscoveryInfo(
                model, true, false,
                new HashSet<string>(["id", "name"], StringComparer.Ordinal),
                "Access denied by Odoo record rules"));

        IReadOnlySet<string> fields = partialFieldsModel == model && partialFieldsSet is not null
            ? partialFieldsSet
            : new HashSet<string>(
                ["id", "name", "email", "phone", "state", "date_order", "write_date",
                 "partner_id", "amount_total", "currency_id",
                 "warehouse_id", "team_id", "user_id", "order_line",
                 "price_unit", "product_uom_qty", "product_id",
                 "move_type", "debit", "credit", "account_id", "move_id",
                 "payment_type", "amount", "qty_done", "picking_id",
                 "picking_type_id", "product_qty", "list_price", "type",
                 "default_code", "expected_revenue", "stage_id",
                 "sequence", "code", "symbol", "project_id", "planned_hours"],
                StringComparer.Ordinal);

        return Task.FromResult(new ModelDiscoveryInfo(
            model, true, allAccessible, fields, null));
    }

    public Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("Asia/Beirut", "en_US", "Test Company"));

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey,
        string model, IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchRecordsResult(true, [], null));
}

file sealed class DiscoveryFakeApiClientFactory(IOdooApiClient client) : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode) => client;
}

file sealed class DiscoveryFakeHttpClientFactory(Dictionary<string, System.Net.Http.HttpClient> map)
    : System.Net.Http.IHttpClientFactory
{
    public System.Net.Http.HttpClient CreateClient(string name)
        => map.TryGetValue(name, out var c) ? c
        // ITEM 11, O3c: modern Sync dispatches through the GENERIC dispatcher, which resolves its own
        // named client. This suite's map is keyed by Odoo's legacy ingest client, so the generic name is
        // aliased onto the same entry - the handler under test keeps receiving the dispatch.
        : name == OrqentraApi.Connectors.Framework.Dispatch.ConnectorRawEventDispatcher.ClientName
          && map.TryGetValue(OrqentraApi.Connectors.Odoo.Outbound.OdooIngestClient.Name, out var ingest)
            ? ingest
            : new System.Net.Http.HttpClient();
}

file sealed class NullDiscoveryRepository : OrqentraApi.Connectors.Odoo.IOdooDiscoveryRepository
{
    public Task<Guid> SaveSnapshotAsync(
        OrqentraApi.Connectors.Odoo.OdooDiscoverySnapshot snapshot,
        CancellationToken ct = default)
        => Task.FromResult(Guid.NewGuid());

    public Task<OrqentraApi.Connectors.Odoo.OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OrqentraApi.Connectors.Odoo.OdooDiscoverySnapshot?>(null);
}
