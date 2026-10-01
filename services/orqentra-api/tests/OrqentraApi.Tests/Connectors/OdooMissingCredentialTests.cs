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

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C2a invariant: a CONFIGURED connector (one that has a canonical credential_ref) whose
/// required api_key is missing from the secret store must FAIL CLOSED. It must never be reported
/// as a successful mock connection and must never silently degrade into a mock sync, because a
/// mock sync fabricates events into the real pipeline (ingest -> Kafka -> ClickHouse).
///
/// A connector that was NEVER configured (empty credential_ref) keeps its existing, legitimate
/// local-development mock behavior — "secret absent" alone must not be read as "this connector is
/// intentionally a mock connector".
///
/// All tests use in-memory doubles. No real credential, no real Odoo, no database.
/// </summary>
public sealed class OdooMissingCredentialTests
{
    private const string OrgId = "00000000-0000-0000-0000-000000000001";
    private const string FakeApiKey = "fake-test-api-key";

    private const string IngestSuccessResponse =
        """{"event_id":"evt-001","source_idempotency_key":"sik-001"}""";

    // ── Builders ──────────────────────────────────────────────────────────────

    private sealed record Harness(
        OdooConnectorService Service,
        InMemoryConnectorRepository Repo,
        InMemorySecretStore Store,
        InMemoryOdooSyncHistoryRepository History,
        CountingHttpMessageHandler IngestHandler,
        Microsoft.Extensions.Configuration.IConfiguration Config,
        CountingOdooApiClientFactory OdooFactory);

    /// <summary>
    /// Counts how many Odoo API clients were created, so a test can prove that NO Odoo call was
    /// attempted when the credential is missing.
    /// </summary>
    private sealed class CountingOdooApiClientFactory : IOdooApiClientFactory
    {
        public int CreatedClients { get; private set; }

        public IOdooApiClient Create(string baseUrl, string apiMode)
        {
            CreatedClients++;
            return new StubOdooApiClient();
        }
    }

    /// <summary>Counts ingest dispatches so a test can prove NOTHING was published.</summary>
    private sealed class CountingHttpMessageHandler(string body) : HttpMessageHandler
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

    private static Harness BuildHarness()
    {
        var repo        = new InMemoryConnectorRepository();
        var store       = new InMemorySecretStore();
        var history     = new InMemoryOdooSyncHistoryRepository();
        var odooFactory = new CountingOdooApiClientFactory();

        var ingestHandler = new CountingHttpMessageHandler(IngestSuccessResponse);
        var httpFactory   = new MapHttpClientFactory(
            new Dictionary<string, HttpClient> { [ConnectorRawEventDispatcher.ClientName] = new(ingestHandler) });

        var cfg          = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var orchestrator = new OdooModelSyncOrchestrator(
            history, new NoOpDiscoveryRepository(), OdooSyncDispatchHarness.Real(httpFactory),
            NullLogger<OdooModelSyncOrchestrator>.Instance);

        var svc = D5TestWiring.BuildOdooService(repo, store, odooFactory, cfg, history, orchestrator);

        return new Harness(svc, repo, store, history, ingestHandler, cfg, odooFactory);
    }

    /// <summary>Seeds a connector that has never been configured (empty credential_ref).</summary>
    private static async Task<Guid> SeedUnconfiguredConnectorAsync(InMemoryConnectorRepository repo)
    {
        var record = new ConnectorRecord
        {
            // H1b: the run plan here is the sale.order fallback (no usable discovery snapshot), so the smallest truthful declaration is exactly its three types.
            EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
            ConnectorId    = Guid.NewGuid(),
            OrganizationId = OrgId,
            ConnectorType  = "erp",
            SourceSystem   = "odoo",
            CredentialRef  = "",          // the "never configured" sentinel
            AuthMethod     = "api_key",
            TransportMode  = "polling",
            Enabled        = true,
            CreatedAt      = DateTimeOffset.UtcNow,
            UpdatedAt      = DateTimeOffset.UtcNow,
        };
        await repo.CreateAsync(record);
        return record.ConnectorId;
    }

    /// <summary>
    /// Produces a fully CONFIGURED connector (canonical credential_ref + non-secret config) and
    /// then removes the stored api_key, reproducing the exact Phase C risk state.
    /// </summary>
    private static async Task<Guid> ConfigureThenRemoveSecretAsync(Harness h)
    {
        var connectorId = await SeedUnconfiguredConnectorAsync(h.Repo);

        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = FakeApiKey,
        });

        var connector = (await h.Service.GetConnectorAsync(OrgId))!;
        var reference = CredentialReference.Parse(
            connector.CredentialRef, "development", Guid.Parse(OrgId), connector.ConnectorId);

            // The credential disappears from the store while credential_ref stays canonical.
        // Cleared through the batch path - a field-scoped delete no longer exists.
        await h.Store.ApplySecretChangesAsync(reference, [SecretFieldChange.Clear("api_key")]);
        (await h.Store.HasSecretAsync(reference, "api_key")).Should().BeFalse();

        return connectorId;
    }

    private static async Task ConfigureWithSecretAsync(Harness h)
    {
        await SeedUnconfiguredConnectorAsync(h.Repo);
        await h.Repo.SeedLegacyOdooAsync(OrgId, h.Store, new OdooConfigureRequest
        {
            Url = "https://odoo.example.com", Database = "odoo_db",
            Username = "admin", ApiKey = FakeApiKey,
        });
    }

    // ── 1. TestConnection: configured + missing secret ────────────────────────

    [Fact]
    public async Task TestConnection_ConfiguredConnectorWithMissingSecret_FailsAndIsNotMock()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        var result = await h.Service.TestConnectionAsync(OrgId);

        result.Success.Should().BeFalse("a configured connector with no stored credential must not report success");
        result.MockMode.Should().BeFalse("a missing credential must never activate mock mode");
        result.OdooVersion.Should().BeNull();
        result.DetectedApiMode.Should().BeNull();
        result.Message.Should().NotContain(FakeApiKey);
    }

    [Fact]
    public async Task TestConnection_ConfiguredConnectorWithMissingSecret_DoesNotCallOdoo()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        await h.Service.TestConnectionAsync(OrgId);

        h.OdooFactory.CreatedClients.Should().Be(0,
            "no Odoo API call may be attempted when the credential is missing");
    }

    [Fact]
    public async Task TestConnection_ConfiguredConnectorWithMissingSecret_MarksHealthFailed()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        await h.Service.TestConnectionAsync(OrgId);

        var connector = await h.Service.GetConnectorAsync(OrgId);
        connector!.Health.HealthStatus.Should().Be("failed");
    }

    // ── 2 & 3. SyncNow: configured + missing secret ───────────────────────────

    [Fact]
    public async Task SyncNow_ConfiguredConnectorWithMissingSecret_FailsWithZeroEvents()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        var result = await h.Service.SyncNowAsync(OrgId);

        result.Status.Should().Be("failed");
        result.EventsDispatched.Should().Be(0);
        result.RecordsFetched.Should().Be(0);
        result.SyncMode.Should().NotBe("mock", "a configured connector must not fall back to mock sync");
        result.Error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task SyncNow_ConfiguredConnectorWithMissingSecret_DispatchesNoMockEvents()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        await h.Service.SyncNowAsync(OrgId);

        h.IngestHandler.RequestCount.Should().Be(0,
            "no fabricated event may reach the ingest pipeline when the credential is missing");
    }

    [Fact]
    public async Task SyncNow_ConfiguredConnectorWithMissingSecret_RecordsFailedRunInHistory()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        var result = await h.Service.SyncNowAsync(OrgId);

        var runs = await h.History.GetHistoryPageAsync(
            OrgId, (await h.Service.GetConnectorAsync(OrgId))!.ConnectorId, 20, null, null);
        runs.Should().Contain(r => r.SyncRunId == result.SyncRunId && r.Status == "failed",
            "sync history must record the credential failure, not a successful mock run");
    }

    // ── 4. Legitimate mock behavior is preserved ──────────────────────────────

    [Fact]
    public async Task TestConnection_NeverConfiguredConnector_StillReturnsMockSuccess()
    {
        var h = BuildHarness();
        await SeedUnconfiguredConnectorAsync(h.Repo);

        var result = await h.Service.TestConnectionAsync(OrgId);

        result.Success.Should().BeTrue();
        result.MockMode.Should().BeTrue(
            "a connector that was never configured keeps the existing local-dev mock behavior");
    }

    [Fact]
    public async Task SyncNow_NeverConfiguredConnector_IsBlocked_AndDispatchesNothing()
    {
        // SUPERSEDES SyncNow_NeverConfiguredConnector_StillRunsMockSync.
        //
        // The property this test has always protected is the important half and it is UNCHANGED:
        // a connector with no credential must not put events into the real pipeline. What changed
        // is that it no longer claims success while doing so.
        var h = BuildHarness();
        await SeedUnconfiguredConnectorAsync(h.Repo);

        var result = await h.Service.SyncNowAsync(OrgId);

        result.SyncMode.Should().Be("blocked");
        result.Status.Should().Be("skipped");
        result.BlockedReason.Should().Be(OdooBlockedReason.Unconfigured);
        result.EventsDispatched.Should().Be(0);
        h.IngestHandler.RequestCount.Should().Be(0, "no ingest call may be made at all");
    }

    // ── 5. Real credential path unchanged ─────────────────────────────────────

    [Fact]
    public async Task TestConnection_ConfiguredConnectorWithSecret_StillSucceedsAsReal()
    {
        var h = BuildHarness();
        await ConfigureWithSecretAsync(h);

        var result = await h.Service.TestConnectionAsync(OrgId);

        result.Success.Should().BeTrue();
        result.MockMode.Should().BeFalse();
    }

    [Fact]
    public async Task SyncNow_ConfiguredConnectorWithSecret_StillRunsRealSync()
    {
        var h = BuildHarness();
        await ConfigureWithSecretAsync(h);

        var result = await h.Service.SyncNowAsync(OrgId);

        result.SyncMode.Should().Be("real");
        result.Status.Should().NotBe("failed");
    }

    // ── 6. Scheduler-triggered path ───────────────────────────────────────────

    [Fact]
    public async Task ScheduledSync_ConfiguredConnectorWithMissingSecret_EmitsNoMockEvents()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        // The scheduler drives exactly this call (trigger: ConnectorSyncTrigger.Scheduled).
        var result = await h.Service.SyncNowAsync(OrgId, trigger: ConnectorSyncTrigger.Scheduled);

        result.Status.Should().Be("failed");
        result.EventsDispatched.Should().Be(0);
        result.SyncMode.Should().NotBe("mock");
        h.IngestHandler.RequestCount.Should().Be(0,
            "a scheduled tick must never fabricate events for a configured connector");
    }

    // ── Last-error lifecycle: current error clears on a later success ─────────
    // LastError models the CURRENT unresolved problem. A failure sets it; a subsequent successful
    // real operation must clear it, or a healthy connector shows a stale error badge forever.
    // Historical failures remain in sync-run history (asserted below).

    /// <summary>Restores the api_key that ConfigureThenRemoveSecretAsync deleted.</summary>
    private static async Task RestoreSecretAsync(Harness h)
    {
        var connector = (await h.Service.GetConnectorAsync(OrgId))!;
        var reference = CredentialReference.Parse(
            connector.CredentialRef, "development", Guid.Parse(OrgId), connector.ConnectorId);
        await h.Store.StoreSecretAsync(reference, "api_key", FakeApiKey);
    }

    [Fact]
    public async Task LastError_IsSet_WhenOperationFails()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        await h.Service.TestConnectionAsync(OrgId);

        var connector = await h.Service.GetConnectorAsync(OrgId);
        connector!.Health.LastError.Should().NotBeNull("a failure must record the current error");
        connector.Health.HealthStatus.Should().Be("failed");
    }

    [Fact]
    public async Task LastError_IsCleared_BySubsequentSuccessfulTestConnection()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);
        await h.Service.TestConnectionAsync(OrgId);
        (await h.Service.GetConnectorAsync(OrgId))!.Health.LastError.Should().NotBeNull();

        await RestoreSecretAsync(h);
        var result = await h.Service.TestConnectionAsync(OrgId);

        result.Success.Should().BeTrue();
        var connector = await h.Service.GetConnectorAsync(OrgId);
        connector!.Health.HealthStatus.Should().Be("healthy");
        connector.Health.LastError.Should().BeNull(
            "a successful test connection resolves the current error");
    }

    [Fact]
    public async Task LastError_IsCleared_BySuccessfulSync_EvenWhenNothingWasDispatched()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);
        await h.Service.TestConnectionAsync(OrgId);
        (await h.Service.GetConnectorAsync(OrgId))!.Health.LastError.Should().NotBeNull();

        await RestoreSecretAsync(h);
        // The stub Odoo client returns no records, so this sync dispatches zero events —
        // exactly the real-world case that previously left the stale error in place.
        var sync = await h.Service.SyncNowAsync(OrgId);

        sync.Status.Should().Be("success");
        sync.EventsDispatched.Should().Be(0);

        var connector = await h.Service.GetConnectorAsync(OrgId);
        connector!.Health.HealthStatus.Should().Be("healthy");
        connector.Health.LastError.Should().BeNull(
            "a successful real sync resolves the current error even with nothing new to dispatch");
    }

    [Fact]
    public async Task LastError_IsNotCleared_WhenTheOperationStillFails()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        await h.Service.TestConnectionAsync(OrgId);
        await h.Service.SyncNowAsync(OrgId);   // still no credential

        var connector = await h.Service.GetConnectorAsync(OrgId);
        connector!.Health.LastError.Should().NotBeNull("an unresolved problem must stay visible");
        connector.Health.HealthStatus.Should().Be("failed");
    }

    [Fact]
    public async Task HistoricalFailures_RemainInSyncHistory_AfterTheCurrentErrorIsCleared()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);
        var failed = await h.Service.SyncNowAsync(OrgId);
        failed.Status.Should().Be("failed");

        await RestoreSecretAsync(h);
        await h.Service.SyncNowAsync(OrgId);

        var connector = (await h.Service.GetConnectorAsync(OrgId))!;
        connector.Health.LastError.Should().BeNull("current error is resolved");

        var runs = await h.History.GetHistoryPageAsync(OrgId, connector.ConnectorId, 20, null, null);
        runs.Should().Contain(r => r.SyncRunId == failed.SyncRunId && r.Status == "failed",
            "the historical failure must remain in sync-run history");
        runs.Should().Contain(r => r.Status == "success",
            "the later success is recorded alongside it");
    }

    // ── 7. Discovery remains safe ─────────────────────────────────────────────

    [Fact]
    public async Task Discovery_ConfiguredConnectorWithMissingSecret_FailsWithoutFabricatingData()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        var discovery = D5TestWiring.BuildDiscoveryService(
            new NoOpDiscoveryRepository(), h.Store, h.OdooFactory,
            D5TestWiring.BuildResolver(h.Repo, h.Config).Configuration, h.Config);

        var snapshot = await discovery.RunDiscoveryAsync(h.Service, OrgId);

        snapshot.Status.Should().Be("failed");
        snapshot.Error.Should().NotBeNullOrWhiteSpace();
        h.IngestHandler.RequestCount.Should().Be(0);
    }

    // ── 8. Backfill remains safe ──────────────────────────────────────────────

    [Fact]
    public async Task Backfill_ConfiguredConnectorWithMissingSecret_ThrowsAndDispatchesNothing()
    {
        var h = BuildHarness();
        await ConfigureThenRemoveSecretAsync(h);

        var httpFactory = new MapHttpClientFactory(
            new Dictionary<string, HttpClient> { [ConnectorRawEventDispatcher.ClientName] = new(h.IngestHandler) });

        var backfill = D5TestWiring.BuildBackfillService(
            h.Repo, h.Store, h.OdooFactory, new NoOpDiscoveryRepository(), h.History,
            new InMemoryEventRepository(), httpFactory, h.Config,
            D5TestWiring.BuildResolver(h.Repo, h.Config).Configuration);

        var act = async () => await backfill.RunBackfillAsync(
            h.Service, OrgId,
            new OdooBackfillRequest { Mode = "rebuild_missing_events", DryRun = true }, actorUserId: null);

        // The guarantee under test is that backfill FAILS CLOSED and fabricates nothing.
        // The specific exception type is deliberately not asserted: RunBackfillAsync writes its
        // audit-log entry before resolving credentials, so in this database-less unit context the
        // audit precondition (itself fail-closed) throws first, and the credential guard
        // (InvalidOperationException) throws when a database is available. Either way the run is
        // refused and nothing is dispatched.
        await act.Should().ThrowAsync<Exception>("backfill must refuse to run without credentials");
        h.IngestHandler.RequestCount.Should().Be(0,
            "backfill must never dispatch fabricated events when the credential is missing");
    }
}

// ── File-scoped test doubles (matching the repository's existing convention) ──

file sealed class StubOdooApiClient : IOdooApiClient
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

file sealed class MapHttpClientFactory(Dictionary<string, HttpClient> map) : IHttpClientFactory
{
    // ITEM 11, O4: the map is keyed on the GENERIC client directly. The O3c alias bridged
    // connector-ingest onto a legacy-keyed entry; with odoo-ingest retired there is nothing to bridge.
    public HttpClient CreateClient(string name)
        => map.TryGetValue(name, out var c) ? c : new HttpClient();
}

file sealed class NoOpDiscoveryRepository : IOdooDiscoveryRepository
{
    public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
        => Task.FromResult(Guid.NewGuid());

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooDiscoverySnapshot?>(null);
}
