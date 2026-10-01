using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;
using OrqentraApi.Tests.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C2b: exercises the connector service with <see cref="VaultSecretStore"/> as the runtime
/// <see cref="ISecretStore"/> — the binding the API now uses — over a recording fake IVaultClient.
///
/// Proves the post-cutover contract:
///   • Configure with an api_key writes to Vault (and only Vault)
///   • Configure without an api_key never touches Vault
///   • credential_ref stays canonical
///   • the C2a fail-closed guard still holds when the Vault field is missing
///   • the scheduler-triggered path resolves through Vault
///
/// No real Odoo credential, no real Vault server, no database. Secret values are synthetic.
/// </summary>
public sealed class OdooVaultRuntimeStoreTests
{
    private const string OrgId = "00000000-0000-0000-0000-000000000001";
    private const string TestApiKey = "synthetic-test-key-not-real";

    private const string IngestSuccessResponse =
        """{"event_id":"evt-001","source_idempotency_key":"sik-001"}""";

    private sealed record Harness(
        OdooConnectorService Service,
        InMemoryConnectorRepository Repo,
        FakeVaultClient Vault,
        VaultSecretStore Store,
        InMemoryOdooSyncHistoryRepository History,
        CountingIngestHandler Ingest,
        Microsoft.Extensions.Configuration.IConfiguration Config);

    private sealed class CountingIngestHandler(string body) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Accepted)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>Builds the connector service wired to the REAL VaultSecretStore (fake transport).</summary>
    private static Harness BuildHarness()
    {
        var repo    = new InMemoryConnectorRepository();
        var vault   = new FakeVaultClient();
        var store   = new VaultSecretStore(vault);          // the Phase C runtime store
        var history = new InMemoryOdooSyncHistoryRepository();

        var ingest      = new CountingIngestHandler(IngestSuccessResponse);
        var httpFactory = new VaultRuntimeHttpClientFactory(
            new Dictionary<string, HttpClient> { [ConnectorRawEventDispatcher.ClientName] = new(ingest) });

        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator = new OdooModelSyncOrchestrator(
            history, new VaultRuntimeNoOpDiscoveryRepo(), OdooSyncDispatchHarness.Real(httpFactory),
            NullLogger<OdooModelSyncOrchestrator>.Instance);

        var d5 = D5TestWiring.BuildResolver(repo, cfg);

        var odooFactory = new VaultRuntimeOdooApiClientFactory();
        var svc = new OdooConnectorService(
            repo, history, d5.Resolver,
            D5TestWiring.Tester(repo, store, odooFactory, d5.Configuration),
            repo,
            D5TestWiring.BuildSyncOrchestrator(
                d5.Configuration, cfg, store, odooFactory, history, orchestrator,
                new InMemoryEventRepository(), repo),
            NullLogger<OdooConnectorService>.Instance);

        return new Harness(svc, repo, vault, store, history, ingest, cfg);
    }

    private static async Task SeedConnectorAsync(InMemoryConnectorRepository repo)
    {
        await repo.CreateAsync(new ConnectorRecord
        {
            // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            ConnectorId    = Guid.NewGuid(),
            OrganizationId = OrgId,
            ConnectorType  = "erp",
            SourceSystem   = "odoo",
            CredentialRef  = "",
            AuthMethod     = "api_key",
            TransportMode  = "polling",
            Enabled        = true,
            CreatedAt      = DateTimeOffset.UtcNow,
            UpdatedAt      = DateTimeOffset.UtcNow,
        });
    }

    // ── Configure write path (§5) ─────────────────────────────────────────────

    [Fact]
    public async Task Configure_WithApiKey_WritesToVault()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);

        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        h.Vault.PatchCallCount.Should().BeGreaterThan(0,
            "a submitted api_key must be written through VaultSecretStore to Vault KV v2");
    }

    [Fact]
    public async Task Configure_WithApiKey_StoresRetrievableSecretAtCanonicalReference()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);

        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var connector = (await h.Service.GetConnectorAsync(OrgId))!;
        var reference = CredentialReference.Parse(
            connector.CredentialRef, "development", Guid.Parse(OrgId), connector.ConnectorId);

        (await h.Store.HasSecretAsync(reference, "api_key")).Should().BeTrue();
        (await h.Store.GetSecretAsync(reference, "api_key")).Should().Be(TestApiKey);
    }

    [Fact]
    public async Task Configure_WithApiKey_KeepsCredentialRefCanonical()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);

        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var connector = (await h.Service.GetConnectorAsync(OrgId))!;
        connector.CredentialRef.Should().StartWith("vault:secret/orqentra/development/organizations/");
        CredentialReference.IsLegacyOdooReference(connector.CredentialRef).Should().BeFalse();
    }

    [Fact]
    public async Task Configure_DoesNotDisturbOtherSecretFieldsAtSameReference()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);

        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var connector = (await h.Service.GetConnectorAsync(OrgId))!;
        var reference = CredentialReference.Parse(
            connector.CredentialRef, "development", Guid.Parse(OrgId), connector.ConnectorId);

        // An unrelated field written at the same reference must survive a later api_key update
        // (VaultSecretStore uses a server-side KV v2 patch, never a read-merge-overwrite).
        await h.Store.StoreSecretAsync(reference, "unrelated_field", "keep-me");

        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = "second-synthetic-key",
        });

        (await h.Store.GetSecretAsync(reference, "unrelated_field")).Should().Be("keep-me");
        (await h.Store.GetSecretAsync(reference, "api_key")).Should().Be("second-synthetic-key");
    }

    // ── Non-secret Configure (§6) ─────────────────────────────────────────────

    [Fact]
    public async Task Configure_WithoutApiKey_NeverTouchesVault()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);

        var patchesBefore = h.Vault.PatchCallCount;

        // Non-secret update only — no api_key submitted.
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com/changed", Database = "odoo_db",
            Username = "admin",
        });

        h.Vault.PatchCallCount.Should().Be(patchesBefore,
            "a configuration update without an api_key must not write to Vault");

        var connector = (await h.Service.GetConnectorAsync(OrgId))!;
        connector.UesMapping["_odoo_config"]["url"].Should().Be("https://odoo.example.com/changed");
    }

    // ── Fail-closed with Vault as the runtime store (§12) ─────────────────────

    [Fact]
    public async Task TestConnection_VaultFieldMissing_FailsClosedAndIsNotMock()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        // Simulate the Vault path/field being absent while credential_ref stays canonical.
        var emptyVault = new FakeVaultClient();
        var svc = RebuildServiceWithVault(h, emptyVault);

        var result = await svc.TestConnectionAsync(OrgId);

        result.Success.Should().BeFalse();
        result.MockMode.Should().BeFalse("a missing Vault secret must never become a mock success");
    }

    [Fact]
    public async Task SyncNow_VaultFieldMissing_FailsClosedWithNoFabricatedEvents()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var emptyVault = new FakeVaultClient();
        var svc = RebuildServiceWithVault(h, emptyVault);

        var result = await svc.SyncNowAsync(OrgId);

        result.Status.Should().Be("failed");
        result.EventsDispatched.Should().Be(0);
        result.SyncMode.Should().NotBe("mock");
        h.Ingest.RequestCount.Should().Be(0, "no fabricated event may reach the pipeline");
    }

    // ── Scheduler-triggered resolution through Vault (§11) ────────────────────

    [Fact]
    public async Task ScheduledSync_ResolvesCredentialThroughVault()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var readsBefore = h.Vault.ReadCallCount;

        // The scheduler drives exactly this call (trigger: ConnectorSyncTrigger.Scheduled).
        var result = await h.Service.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Scheduled);

        h.Vault.ReadCallCount.Should().BeGreaterThan(readsBefore,
            "the scheduled path must resolve its credential through the Vault-backed store");
        result.SyncMode.Should().Be("real");
    }

    [Fact]
    public async Task ScheduledSync_VaultFieldMissing_EmitsNoMockEvents()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var emptyVault = new FakeVaultClient();
        var svc = RebuildServiceWithVault(h, emptyVault);

        var result = await svc.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Scheduled);

        result.Status.Should().Be("failed");
        result.EventsDispatched.Should().Be(0);
        h.Ingest.RequestCount.Should().Be(0);
    }

    // ── Vault outage fails closed, never falls back (§13) ─────────────────────

    [Fact]
    public async Task TestConnection_VaultUnavailable_PropagatesFailureWithoutFallback()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var brokenVault = new FakeVaultClient
        {
            ThrowOnNextRead = new VaultSecretStoreException("Vault read failed: simulated outage"),
        };
        var svc = RebuildServiceWithVault(h, brokenVault);

        var before = (await h.Service.GetConnectorAsync(OrgId))!.Health;
        var statusBefore = before.HealthStatus;
        var failuresBefore = before.ConsecutiveFailures;

        var act = async () => await svc.TestConnectionAsync(OrgId);

        await act.Should().ThrowAsync<VaultSecretStoreException>(
            "a Vault outage must fail closed — never silently fall back to the legacy store or mock mode");
        h.Ingest.RequestCount.Should().Be(0);

        // A PLATFORM OUTAGE IS NOT A CONNECTOR FAULT, AND MUST NOT BE RECORDED AS ONE.
        //
        // Vault being unreachable says nothing about this connector: its credential reference is valid
        // and its source was never dialled. Blaming the connector would turn ONE infrastructure
        // incident into a fleet of false connector failures — every connector red, none of them broken,
        // and the real cause invisible on the dashboard. The exception propagates to a 503 instead,
        // which is the layer that actually failed.
        var after = (await h.Service.GetConnectorAsync(OrgId))!.Health;
        after.HealthStatus.Should().Be(statusBefore, "no health status change for a Vault outage");
        after.ConsecutiveFailures.Should().Be(failuresBefore,
            "the SOURCE-reachability streak must not advance when no source was contacted");
        after.LastError.Should().BeNull("no connector last_error may blame a platform outage");
    }

    // ── C4: invalid credential reference fails BEFORE any Vault call (§8D) ────

    [Theory]
    [InlineData("not-a-reference")]                                                             // malformed
    [InlineData("vault:secret/orqentra/staging/organizations/00000000-0000-0000-0000-000000000001/connectors/33333333-3333-3333-3333-333333333333")]   // wrong environment
    [InlineData("vault:secret/orqentra/development/organizations/99999999-9999-9999-9999-999999999999/connectors/33333333-3333-3333-3333-333333333333")] // cross-tenant org
    public async Task InvalidCredentialReference_FailsBeforeAnyVaultRequest(string badReference)
    {
        var h = BuildHarness();
        var connectorId = Guid.NewGuid();
        await h.Repo.CreateAsync(new ConnectorRecord
        {
            // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            ConnectorId    = connectorId,
            OrganizationId = OrgId,
            ConnectorType  = "erp",
            SourceSystem   = "odoo",
            CredentialRef  = badReference,
            AuthMethod     = "api_key",
            TransportMode  = "polling",
            Enabled        = true,
            UesMapping     = new Dictionary<string, Dictionary<string, string>>
            {
                ["_odoo_config"] = new()
                {
                    ["url"] = "https://odoo.example.com",
                    ["database"] = "odoo_db",
                    ["username"] = "admin",
                    ["api_mode"] = "auto",
                },
            },
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        });

        var readsBefore = h.Vault.ReadCallCount;

        // THE SECURITY PROPERTY IS UNCHANGED AND IS STILL THE POINT OF THIS TEST: a reference
        // that cannot be trusted must be refused BEFORE any Vault request is issued.
        //
        // What changed is the MECHANISM. It used to surface as a CredentialReferenceException
        // thrown from deep inside execution; the resolver now catches it and returns a typed
        // Invalid resolution instead. A typed refusal is what lets the caller distinguish "this
        // connector's configuration is broken" from "the credential service is down" without
        // catching exceptions by type — and it is why a blocked connector no longer produces a 500.
        var result = await h.Service.TestConnectionAsync(OrgId);

        result.Success.Should().BeFalse("an unusable credential reference is a configuration fault");
        result.MockMode.Should().BeFalse(
            "and it must never be softened into a mock success, which is what would hide it");

        h.Vault.ReadCallCount.Should().Be(readsBefore,
            "validation must reject the reference BEFORE any Vault request is issued");
        h.Ingest.RequestCount.Should().Be(0);
    }

    // ── C4: scheduler continues safely under Vault outage (§7) ───────────────

    [Fact]
    public async Task ScheduledSync_VaultOutage_FailsClosedWithoutFabricatingEvents()
    {
        var h = BuildHarness();
        await SeedConnectorAsync(h.Repo);
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = TestApiKey,
        });

        var brokenVault = new FakeVaultClient
        {
            ThrowOnNextRead = new VaultSecretStoreException("Vault read failed: simulated outage"),
        };
        var svc = RebuildServiceWithVault(h, brokenVault);

        // The scheduler invokes exactly this call and catches per-connector exceptions, so the
        // scheduler loop survives; what matters here is that nothing is fabricated.
        var act = async () => await svc.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Scheduled);

        await act.Should().ThrowAsync<VaultSecretStoreException>();
        h.Ingest.RequestCount.Should().Be(0,
            "a Vault outage on a scheduled tick must never dispatch mock events");
    }

    /// <summary>Rebuilds the service over the SAME connector repository with a different Vault.</summary>
    private static OdooConnectorService RebuildServiceWithVault(Harness h, FakeVaultClient vault)
    {
        var httpFactory = new VaultRuntimeHttpClientFactory(
            new Dictionary<string, HttpClient> { [ConnectorRawEventDispatcher.ClientName] = new(h.Ingest) });
        var orchestrator = new OdooModelSyncOrchestrator(
            h.History, new VaultRuntimeNoOpDiscoveryRepo(), OdooSyncDispatchHarness.Real(httpFactory),
            NullLogger<OdooModelSyncOrchestrator>.Instance);

        var d5 = D5TestWiring.BuildResolver(h.Repo, h.Config);
        var store = new VaultSecretStore(vault);
        var odooFactory = new VaultRuntimeOdooApiClientFactory();
        return new OdooConnectorService(
            h.Repo, h.History, d5.Resolver,
            D5TestWiring.Tester(h.Repo, store, odooFactory, d5.Configuration),
            h.Repo,
            D5TestWiring.BuildSyncOrchestrator(
                d5.Configuration, h.Config, store, odooFactory, h.History, orchestrator,
                new InMemoryEventRepository(), h.Repo),
            NullLogger<OdooConnectorService>.Instance);
    }
}

// ── File-scoped test doubles ─────────────────────────────────────────────────

file sealed class VaultRuntimeOdooApiClientFactory : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode) => new VaultRuntimeStubOdooClient();
}

file sealed class VaultRuntimeStubOdooClient : IOdooApiClient
{
    private static readonly IReadOnlySet<string> Fields =
        new HashSet<string>(StringComparer.Ordinal) { "id", "name", "state", "write_date" };

    public string ApiMode => OdooApiMode.XmlRpc;

    public Task<OdooAuthResult> AuthenticateAsync(
        string db, string username, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooAuthResult(true, 1, "17.0", null));

    public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult(Fields);

    public Task<OdooFetchResult> FetchSaleOrdersAsync(
        string db, int uid, string apiKey, IReadOnlyList<string> fields,
        int limit = 20, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchResult(true, [], null));

    public Task<ModelDiscoveryInfo> DiscoverModelAsync(
        string db, int uid, string apiKey, string model, CancellationToken ct = default)
        => Task.FromResult(new ModelDiscoveryInfo(model, true, true, Fields, null));

    public Task<OdooContextInfo> GetContextInfoAsync(
        string db, int uid, string apiKey, CancellationToken ct = default)
        => Task.FromResult(new OdooContextInfo("UTC", "en_US", "Test Company"));

    public Task<OdooFetchRecordsResult> FetchRecordsAsync(
        string db, int uid, string apiKey, string model,
        IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
        int limit, string order, CancellationToken ct = default)
        => Task.FromResult(new OdooFetchRecordsResult(true, [], null));
}

file sealed class VaultRuntimeHttpClientFactory(Dictionary<string, HttpClient> map) : IHttpClientFactory
{
    // ITEM 11, O4: the map is keyed on the GENERIC client directly. The O3c alias bridged
    // connector-ingest onto a legacy-keyed entry; with odoo-ingest retired there is nothing to bridge.
    public HttpClient CreateClient(string name)
        => map.TryGetValue(name, out var c) ? c : new HttpClient();
}

file sealed class VaultRuntimeNoOpDiscoveryRepo : IOdooDiscoveryRepository
{
    public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
        => Task.FromResult(Guid.NewGuid());

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooDiscoverySnapshot?>(null);
}
