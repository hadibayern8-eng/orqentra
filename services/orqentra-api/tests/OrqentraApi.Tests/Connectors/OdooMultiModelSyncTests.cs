using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Tests for the Odoo multi-model sync feature (Odoo Multi-Model Sync v1).
/// Covers orchestrator behavior, adapter registry, per-model results, fallback mode,
/// idempotency key uniqueness, and SaaS tenant isolation.
/// </summary>
public sealed class OdooMultiModelSyncTests
{
    private const string OrgId  = "11000000-0000-0000-0000-000000000001";
    private const string OrgId2 = "11000000-0000-0000-0000-000000000002";

    // ── Adapter registry ──────────────────────────────────────────────────────

    [Fact]
    public void AdapterRegistry_ContainsAllExpectedModels()
    {
        var expected = new[]
        {
            "res.partner", "product.template", "product.product",
            "product.pricelist", "product.pricelist.item",
            "sale.order", "sale.order.line",
            "crm.lead",
            "account.move", "account.payment", "account.move.line",
            "mail.activity",
            "stock.picking", "stock.move",
            "purchase.order",
            "pos.order",
            "mrp.production",
            "project.task", "helpdesk.ticket",
        };

        foreach (var model in expected)
        {
            OdooAdapterRegistry.TryGet(model, out _)
                .Should().BeTrue($"adapter for '{model}' must be registered");
        }
    }

    [Fact]
    public void AdapterRegistry_All_HasNoDuplicateModelNames()
    {
        var modelNames = OdooAdapterRegistry.All.Keys.ToList();
        modelNames.Should().OnlyHaveUniqueItems("each model must have exactly one adapter");
    }

    [Fact]
    public void Adapters_RequiredFields_AreNonEmpty()
    {
        foreach (var (model, adapter) in OdooAdapterRegistry.All)
        {
            adapter.RequiredFields.Should().NotBeEmpty(
                $"adapter '{model}' must declare at least one required field");
            adapter.RequiredFields.Should().Contain("id",
                $"adapter '{model}' must always require 'id'");
        }
    }

    [Fact]
    public void Adapters_BuildSearchDomain_WithSince_ReturnsWriteDateFilter()
    {
        var since = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        foreach (var (model, adapter) in OdooAdapterRegistry.All)
        {
            if (!adapter.SupportsIncrementalSync) continue;
            var domain = adapter.BuildSearchDomain(since);
            domain.Should().NotBeNull(
                $"adapter '{model}' with SupportsIncrementalSync=true must return a domain for since");
            domain!.Should().HaveCount(1);
            domain[0][0].Should().Be("write_date");
            domain[0][1].Should().Be(">=");
        }
    }

    [Fact]
    public void Adapters_BuildSearchDomain_WithNullSince_ReturnsNullOrEmpty()
    {
        foreach (var (model, adapter) in OdooAdapterRegistry.All)
        {
            var domain = adapter.BuildSearchDomain(null);
            if (adapter.SupportsIncrementalSync)
            {
                // Incremental adapters with null since should return null (full snapshot)
                domain.Should().BeNullOrEmpty(
                    $"adapter '{model}' with null since should return null domain");
            }
        }
    }

    [Fact]
    public void OdooRecordReader_IntersectFields_EmptyAvailable_IncludesAllOptional()
    {
        var required  = new[] { "id", "name" };
        var optional  = new[] { "email", "phone" };
        var available = new HashSet<string>(StringComparer.Ordinal);

        var result = OdooRecordReader.IntersectFields(required, optional, available);

        result.Should().Contain("id");
        result.Should().Contain("name");
        result.Should().Contain("email", "empty available means best-effort: include all optional");
        result.Should().Contain("phone");
    }

    [Fact]
    public void OdooRecordReader_IntersectFields_PartialAvailable_OnlyIncludesPresent()
    {
        var required  = new[] { "id", "name" };
        var optional  = new[] { "email", "phone" };
        var available = new HashSet<string>(["id", "name", "email"], StringComparer.Ordinal);

        var result = OdooRecordReader.IntersectFields(required, optional, available);

        result.Should().Contain("id");
        result.Should().Contain("name");
        result.Should().Contain("email");
        result.Should().NotContain("phone", "not in available set");
    }

    // ── OdooSaleOrderAdapter mapping ──────────────────────────────────────────

    [Fact]
    public void SaleOrderAdapter_MapRecord_ProducesExpectedEvent()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record  = new Dictionary<string, object?>
        {
            ["id"]           = 42,
            ["name"]         = "SO/2026/00042",
            ["state"]        = "sale",
            ["date_order"]   = "2026-01-15 10:00:00",
            ["write_date"]   = "2026-01-15 12:00:00",
            ["partner_id"]   = new object[] { 10, "Acme Corp" },
            ["amount_total"] = 5000.0,
            ["create_date"]  = "2026-01-10 08:00:00",
        };

        var evt = adapter.MapRecord(record, "conn-1", OrgId, null, null);

        evt.Should().NotBeNull();
        evt!.RecordId.Should().Be("42");
        evt.EventType.Should().Be("sale_order_confirmed");
    }

    [Fact]
    public void SaleOrderAdapter_MapRecord_CancelledState_ProducesCancelledEvent()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record  = new Dictionary<string, object?>
        {
            ["id"] = 99, ["name"] = "SO/2026/00099", ["state"] = "cancel",
            ["write_date"] = "2026-01-20 10:00:00", ["partner_id"] = new object[] { 5, "Beta" },
            ["amount_total"] = 0.0, ["create_date"] = "2026-01-20 09:00:00",
        };

        var evt = adapter.MapRecord(record, "conn-1", OrgId, null, null);

        evt!.EventType.Should().Be("sale_order_cancelled");
    }

    // ── Idempotency key uniqueness ────────────────────────────────────────────

    [Fact]
    public async Task Idempotency_DifferentModels_SameRecordId_DoNotCollide()
    {
        // sale.order id=100 and account.move id=100 must have different idempotency keys.
        var history = new InMemoryOdooSyncHistoryRepository();
        var connId  = Guid.NewGuid();

        // Claim sale.order id=100
        var key1 = ComputeKey(OrgId, connId.ToString(), "sale.order", "100", "sale_order_confirmed", "2026-01-15 10:00:00");
        // Claim account.move id=100
        var key2 = ComputeKey(OrgId, connId.ToString(), "account.move", "100", "invoice_posted", "2026-01-15 10:00:00");

        key1.Should().NotBe(key2, "model name is part of the idempotency key");

        var claimed1 = await history.AcquireSyncedRecordClaimAsync(
            OrgId, connId, "sale.order", "100", key1, Guid.NewGuid(), OdooClaimLease.Duration);
        var claimed2 = await history.AcquireSyncedRecordClaimAsync(
            OrgId, connId, "account.move", "100", key2, Guid.NewGuid(), OdooClaimLease.Duration);

        claimed1.IsAcquired.Should().BeTrue();
        claimed2.IsAcquired.Should().BeTrue("different model → different key → not a duplicate");
    }

    // ── Orchestrator — fallback mode ──────────────────────────────────────────

    [Fact]
    public async Task Orchestrator_NoDiscovery_FallsBackToSaleOrder()
    {
        var orchestrator = BuildOrchestrator();
        var fakeClient = new MultiModelFakeApiClient(orderCount: 2);

        var outcome = await orchestrator.RunAsync(
            Guid.NewGuid(), Guid.NewGuid(), OrgId,
            fakeClient, 1, "key", "db",
            null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, CancellationToken.None);

        outcome.FallbackMode.Should().BeTrue("no discovery snapshot → fallback to sale.order");
        outcome.Warnings.Should().NotBeEmpty();
        outcome.Warnings.Should().Contain(w => w.Contains("Falling back"));
    }

    [Fact]
    public async Task Orchestrator_NoDiscovery_SaleOrderModelsReturned()
    {
        var orchestrator = BuildOrchestrator();
        var fakeClient = new MultiModelFakeApiClient(orderCount: 2);

        var outcome = await orchestrator.RunAsync(
            Guid.NewGuid(), Guid.NewGuid(), OrgId,
            fakeClient, 1, "key", "db",
            null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, CancellationToken.None);

        outcome.Models.Should().Contain(m => m.Model == "sale.order",
            "fallback mode always syncs sale.order");
    }

    [Fact]
    public async Task Orchestrator_NoDiscovery_DispatchesExpectedCount()
    {
        var orchestrator = BuildOrchestrator(ingestSuccess: true);
        var fakeClient = new MultiModelFakeApiClient(orderCount: 3);

        var outcome = await orchestrator.RunAsync(
            Guid.NewGuid(), Guid.NewGuid(), OrgId,
            fakeClient, 1, "key", "db",
            null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, CancellationToken.None);

        outcome.TotalDispatched.Should().Be(3, "3 sale.order records dispatched");
        outcome.TotalFailed.Should().Be(0);
    }

    [Fact]
    public async Task Orchestrator_FetchError_MarksModelAsFailed()
    {
        var orchestrator = BuildOrchestrator();
        var fakeClient = new MultiModelFakeApiClient(orderCount: 0, fetchError: "Connection refused");

        var outcome = await orchestrator.RunAsync(
            Guid.NewGuid(), Guid.NewGuid(), OrgId,
            fakeClient, 1, "key", "db",
            null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, CancellationToken.None);

        // Failed fetch → model status "failed" → total failure count > 0
        outcome.TotalFailed.Should().BeGreaterThan(0, "a failed fetch must count as a failure");
    }

    // ── SaaS tenant isolation ─────────────────────────────────────────────────

    [Fact]
    public async Task Orchestrator_TenantIsolation_DifferentOrgs_DoNotShareClaimedKeys()
    {
        // Two tenants' claims on the same record ID in the same model must be separate.
        var history = new InMemoryOdooSyncHistoryRepository();
        var connId  = Guid.NewGuid();

        var key1 = ComputeKey(OrgId,  connId.ToString(), "sale.order", "1", "sale_order_confirmed", "2026-01-01 00:00:00");
        var key2 = ComputeKey(OrgId2, connId.ToString(), "sale.order", "1", "sale_order_confirmed", "2026-01-01 00:00:00");

        key1.Should().NotBe(key2, "org ID is part of idempotency key → different tenants never collide");

        var c1 = await history.AcquireSyncedRecordClaimAsync(
            OrgId,  connId, "sale.order", "1", key1, Guid.NewGuid(), OdooClaimLease.Duration);
        var c2 = await history.AcquireSyncedRecordClaimAsync(
            OrgId2, connId, "sale.order", "1", key2, Guid.NewGuid(), OdooClaimLease.Duration);

        c1.IsAcquired.Should().BeTrue();
        c2.IsAcquired.Should().BeTrue("different organization → different key → not a duplicate");
    }

    // ── Model sync state (incremental) ────────────────────────────────────────

    [Fact]
    public async Task ModelSyncState_AfterSuccessfulRun_IsStoredCorrectly()
    {
        var history  = new InMemoryOdooSyncHistoryRepository();
        var connId   = Guid.NewGuid();
        var runId    = Guid.NewGuid();
        var syncedAt = DateTimeOffset.UtcNow;

        var runs = new List<OdooSyncRunModel>
        {
            new OdooSyncRunModel(
                runId, OrgId, connId, "sale.order",
                "success", 3, 3, 0, 0, null,
                syncedAt - TimeSpan.FromSeconds(5), syncedAt, null, OdooModelStateOwnership.Absent),
        };

        await history.SaveModelRunsAsync(runs);

        var lastSync = await history.GetLastSuccessfulModelSyncAtAsync(OrgId, connId, "sale.order");
        lastSync.Should().NotBeNull("a successful run should persist the sync timestamp");
    }

    [Fact]
    public async Task ModelSyncState_FailedRun_DoesNotUpdateSyncAt()
    {
        var history = new InMemoryOdooSyncHistoryRepository();
        var connId  = Guid.NewGuid();
        var runId   = Guid.NewGuid();

        var runs = new List<OdooSyncRunModel>
        {
            new OdooSyncRunModel(
                runId, OrgId, connId, "account.move",
                "failed", 0, 0, 0, 1, null,
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "fetch error", OdooModelStateOwnership.Absent),
        };

        await history.SaveModelRunsAsync(runs);

        var lastSync = await history.GetLastSuccessfulModelSyncAtAsync(OrgId, connId, "account.move");
        lastSync.Should().BeNull("a failed run must not update the last-successful sync time");
    }

    [Fact]
    public void AdapterRegistry_Count_IsExactly19()
    {
        OdooAdapterRegistry.All.Count.Should().Be(19,
            "exactly 19 adapter implementations must be registered (one per spec model)");
    }

    [Fact]
    public void SaleOrderAdapter_MapRecord_DraftState_ProducesCreatedEvent()
    {
        var adapter = new OdooSaleOrderAdapter();
        var record  = new Dictionary<string, object?>
        {
            ["id"] = 7, ["name"] = "SO/2026/00007", ["state"] = "draft",
            ["write_date"] = "2026-03-01 08:00:00", ["partner_id"] = new object[] { 3, "Draft Co" },
            ["amount_total"] = 250.0, ["create_date"] = "2026-03-01 07:00:00",
        };

        var evt = adapter.MapRecord(record, "conn-1", OrgId, null, null);

        evt!.EventType.Should().Be("sale_order_created",
            "an unrecognized or draft state falls through to the default event type");
    }

    [Fact]
    public async Task Orchestrator_PerModelResults_ArePresentInOutcome()
    {
        var orchestrator = BuildOrchestrator(ingestSuccess: true);
        var fakeClient   = new MultiModelFakeApiClient(orderCount: 2);

        var outcome = await orchestrator.RunAsync(
            Guid.NewGuid(), Guid.NewGuid(), OrgId,
            fakeClient, 1, "key", "db",
            null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One, CancellationToken.None);

        outcome.Models.Should().NotBeEmpty("per-model results must be included in the outcome");
        var saleOrderResult = outcome.Models.FirstOrDefault(m => m.Model == "sale.order");
        saleOrderResult.Should().NotBeNull();
        saleOrderResult!.RecordsFetched.Should().Be(2);
        saleOrderResult.Status.Should().Be("success");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static OdooModelSyncOrchestrator BuildOrchestrator(bool ingestSuccess = true)
    {
        var history       = new InMemoryOdooSyncHistoryRepository();
        var discoveryRepo = new MultiModelNullDiscoveryRepo();
        var handler       = new FakeIngestHandler(
            ingestSuccess ? HttpStatusCode.Accepted : HttpStatusCode.InternalServerError);
        var httpFactory   = new MultiModelFakeHttpFactory(handler);
        var cfg           = new ConfigurationBuilder().Build();
        return new OdooModelSyncOrchestrator(
            history, discoveryRepo, OdooSyncDispatchHarness.Real(httpFactory),
            NullLogger<OdooModelSyncOrchestrator>.Instance);
    }

    private static string ComputeKey(
        string org, string connector, string model, string id, string eventType, string writeDate)
    {
        var input = $"{org}:{connector}:odoo:{model}:{id}:{eventType}:{writeDate}";
        var hash  = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

// ── Test doubles ──────────────────────────────────────────────────────────────

file sealed class MultiModelFakeApiClient(int orderCount = 2, string? fetchError = null)
    : IOdooApiClient
{
    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 1, "17.0", null));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(
            new HashSet<string>(["id", "name", "write_date"], StringComparer.Ordinal));

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey,
        IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchResult(true, [], null));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey,
        string model, CancellationToken ct = default)
        => Task.FromResult(new ModelDiscoveryInfo(model, true, true,
            new HashSet<string>(["id", "name"], StringComparer.Ordinal), null));

    public Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("UTC", "en_US", "Test Co"));

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey,
        string model, IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
    {
        if (fetchError is not null)
            return Task.FromResult(new OdooFetchRecordsResult(false, [], fetchError));
        if (model != "sale.order")
            return Task.FromResult(new OdooFetchRecordsResult(true, [], null));
        var records = Enumerable.Range(1, orderCount)
            .Select(i => (IReadOnlyDictionary<string, object?>)
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"]           = i,
                    ["name"]         = $"SO/2026/{i:D5}",
                    ["state"]        = "sale",
                    ["write_date"]   = "2026-01-15 10:00:00",
                    ["date_order"]   = "2026-01-15 09:00:00",
                    ["partner_id"]   = new object[] { 10, "Test Partner" },
                    ["amount_total"] = (double)(i * 1000),
                    ["create_date"]  = "2026-01-10 08:00:00",
                }).ToList();
        return Task.FromResult(OdooFakeSearch.Apply(records, domain, limit, order));
    }
}

file sealed class MultiModelNullDiscoveryRepo : IOdooDiscoveryRepository
{
    public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
        => Task.FromResult(Guid.NewGuid());

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooDiscoverySnapshot?>(null);
}

file sealed class FakeIngestHandler(HttpStatusCode status) : System.Net.Http.HttpMessageHandler
{
    public int CallCount { get; private set; }

    protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage _, CancellationToken __)
    {
        CallCount++;
        return Task.FromResult(new System.Net.Http.HttpResponseMessage(status)
        {
            Content = new System.Net.Http.StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        });
    }
}

file sealed class MultiModelFakeHttpFactory(FakeIngestHandler handler) : IHttpClientFactory
{
    public System.Net.Http.HttpClient CreateClient(string name)
        => new(handler);
}
