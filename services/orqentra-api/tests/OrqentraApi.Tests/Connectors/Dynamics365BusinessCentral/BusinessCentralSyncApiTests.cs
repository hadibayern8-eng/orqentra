using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralSyncFixtures;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S5 — Sync and sync-history over HTTP, through the PRODUCTION controllers, adapter,
/// operational orchestrator, eligibility gate, sync executor and history provider.
///
/// ONLY THE EDGES ARE DOUBLED, each installed through <c>TestOverrides</c> and asserted BY REFERENCE:
/// Microsoft (beneath the real outbound guard), Vault, the configuration store, the generic sync store
/// and the ingest boundary. The capability gate, admission, claims, checkpoints and the status policy are
/// all the real ones.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralSyncApiTests
{
    private const string OrgA = "0bcd0000-0000-4000-8000-0000000000a1";
    private const string OrgB = "0bcd0000-0000-4000-8000-0000000000b2";

    private sealed class Host : IDisposable
    {
        public required ApiWebApplicationFactory Factory { get; init; }
        public required RecordingHttpHandler Http { get; init; }
        public required InMemorySecretStore Vault { get; init; }
        public required StubConfigurationRepository Configuration { get; init; }
        public required RecordingSyncStateRepository SyncState { get; init; }
        public required RecordingRawEventDispatcher Ingest { get; init; }
        public required RecordingHealthWriter Health { get; init; }
        public required InMemoryConnectorRepository Connectors { get; init; }

        public void Dispose() => Factory.Dispose();
    }

    private static Host StartHost()
    {
        var http = new RecordingHttpHandler();
        var clientFactory = new BusinessCentralClientFactory(http);
        var vault = new InMemorySecretStore();
        var configuration = new StubConfigurationRepository();
        var syncState = new RecordingSyncStateRepository();
        var ingest = new RecordingRawEventDispatcher();
        var health = new RecordingHealthWriter();

        var factory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(clientFactory);
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(vault);
                services.RemoveAll<IConnectorConfigurationRepository>();
                services.AddSingleton<IConnectorConfigurationRepository>(configuration);
                services.RemoveAll<IConnectorSyncStateRepository>();
                services.AddSingleton<IConnectorSyncStateRepository>(syncState);
                services.RemoveAll<IConnectorRawEventDispatcher>();
                services.AddSingleton<IConnectorRawEventDispatcher>(ingest);
                services.RemoveAll<IConnectorHealthWriter>();
                services.AddSingleton<IConnectorHealthWriter>(health);
            },
        };

        factory.Services.GetRequiredService<IHttpClientFactory>().Should().BeSameAs(clientFactory);
        factory.Services.GetRequiredService<ISecretStore>().Should().BeSameAs(vault);
        factory.Services.GetRequiredService<IConnectorConfigurationRepository>().Should().BeSameAs(configuration);
        factory.Services.GetRequiredService<IConnectorSyncStateRepository>().Should().BeSameAs(syncState);
        factory.Services.GetRequiredService<IConnectorRawEventDispatcher>().Should().BeSameAs(ingest);
        factory.Services.GetRequiredService<IConnectorHealthWriter>().Should().BeSameAs(health);

        // The PRODUCTION composition underneath the doubles.
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IConnectorAdapterResolver>()
                .Resolve(BusinessCentralSourceIdentity.SourceSystem)
                .Should().BeOfType<BusinessCentralConnectorAdapter>();
            scope.ServiceProvider.GetRequiredService<IConnectorOperationExecutor<
                    BusinessCentralRuntimeConfiguration, ConnectorSyncRequest, ConnectorSyncOutcome>>()
                .Should().BeOfType<BusinessCentralSyncExecutor>();
        }

        var connectors = (InMemoryConnectorRepository)factory.Services.GetRequiredService<IConnectorRepository>();
        configuration.Connectors = connectors;

        return new Host
        {
            Factory = factory, Http = http, Vault = vault, Configuration = configuration,
            SyncState = syncState, Ingest = ingest, Health = health, Connectors = connectors,
        };
    }

    private static async Task<Guid> SeedConnectorAsync(
        Host host, string organizationId, long revision = 1, long? verified = 1,
        bool syncSalesOrders = true, bool syncInventoryLedgerEntries = true,
        List<OrqentraApi.Connectors.Models.EventTypeDefinition>? declaration = null)
    {
        var connectorId = Guid.NewGuid();
        var record = BusinessCentralTestData.Record(organizationId, connectorId);
        if (declaration is not null) record.EventTypeDefinitions = declaration;
        await host.Connectors.CreateAsync(record);

        var values = BusinessCentralTestData.StoredValues();
        values[BusinessCentralConfigurationProvider.Keys.SyncSalesOrders] = syncSalesOrders;
        values[BusinessCentralConfigurationProvider.Keys.SyncInventoryLedgerEntries] = syncInventoryLedgerEntries;

        host.Configuration.Rows.Add(new StubConfigurationRepository.Row
        {
            ConnectorId = connectorId,
            OrganizationId = organizationId,
            SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
            CredentialRef = BusinessCentralTestData.CanonicalReference(organizationId, connectorId),
            Revision = revision,
            SchemaVersion = BusinessCentralConfigurationProvider.CurrentSchemaVersion,
            VerifiedRevision = verified,
            Document = BusinessCentralTestData.Document(values),
        });

        await host.Vault.StoreSecretAsync(
            CredentialReference.Create("development", Guid.Parse(organizationId), connectorId),
            BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret);

        return connectorId;
    }

    private static void ScriptSync(Host host)
        => host.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                    .Respond(HttpStatusCode.OK, SalesOrderBody())
                    .Respond(HttpStatusCode.OK, LedgerBody());

    // ── Runtime Event-Type H1b: execution admission ──────────────────────────

    private static OrqentraApi.Connectors.Models.EventTypeDefinition Declared(string eventType) => new()
    {
        EventType = eventType, DefaultCategory = "commercial", DefaultSubcategory = "sales_order", DefaultSeverity = "info",
    };

    /// <summary>
    /// H1b. Both streams enabled, but the stored declaration names only sales_order_upserted: the run is refused at
    /// admission with 409 CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE before BeginRun, Vault, Entra, Business Central and
    /// ingest — a configuration fault, never a source outage, never a pipeline event.
    /// </summary>
    [Fact]
    public async Task AnUnderCoveredConnector_IsRefused409_BeforeAnyRunVaultVendorOrDispatch()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA, declaration: [Declared(BusinessCentralEventTypes.SalesOrderUpserted)]);
        ScriptSync(host);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync($"/v1/connectors/{id}/sync", null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var error = document.RootElement.GetProperty("errors")[0];
        error.GetProperty("code").GetString().Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE");
        error.GetProperty("message").GetString().Should().Contain("inventory_ledger_entry_upserted")
            .And.NotContain(ClientSecret).And.NotContain(BusinessCentralTestData.CompanyId.ToString());

        host.SyncState.Runs.Should().BeEmpty("no run row before coverage");
        host.Http.CallCount.Should().Be(0, "no Entra token request, no Business Central call");
        host.Vault.GetSecretCallCount.Should().Be(0, "no client-secret read");
        host.Ingest.Events.Should().BeEmpty("no raw event, so no validate DLQ record either");
        host.Health.Observations.Should().Equal(new[] { "configuration_fault" },
            "a coverage refusal is a configuration fault, never a reachability observation");
    }

    /// <summary>
    /// H1b. The PRODUCIBLE set follows the toggles: with inventory disabled, a declaration naming only
    /// sales_order_upserted covers the run (registration would demand both — the required minimum safely over-covers).
    /// With sales orders disabled, the same declaration does not.
    /// </summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public async Task ASalesOrderOnlyDeclaration_CoversExactlyTheRunsWhoseEnabledStreamsItNames(
        bool salesOrders, bool ledgerEntries, bool covered)
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA,
            syncSalesOrders: salesOrders, syncInventoryLedgerEntries: ledgerEntries,
            declaration: [Declared(BusinessCentralEventTypes.SalesOrderUpserted)]);
        ScriptSync(host);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync($"/v1/connectors/{id}/sync", null);

        if (covered)
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            host.SyncState.Runs.Should().ContainSingle("a covered run proceeds to normal execution");
        }
        else
        {
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            host.SyncState.Runs.Should().BeEmpty();
            host.Http.CallCount.Should().Be(0);
        }
    }

    /// <summary>
    /// H1b. With the REQUIRED declaration (both families) every valid toggle combination is covered and runs.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TheRequiredDeclaration_CoversEveryValidToggleCombination(bool salesOrders, bool ledgerEntries)
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA,
            syncSalesOrders: salesOrders, syncInventoryLedgerEntries: ledgerEntries);
        ScriptSync(host);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync($"/v1/connectors/{id}/sync", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.SyncState.Runs.Should().ContainSingle();
    }

    private static async Task<JsonElement> DataOf(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("data").Clone();
    }

    // ── POST sync, then GET sync-history ──────────────────────────────────────

    [Fact]
    public async Task PostSync_Succeeds_OnTheGenericWireShape_AndDispatchesEachRecordOnce()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        ScriptSync(host);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync($"/v1/connectors/{id}/sync", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(response);
        data.GetProperty("operation").GetString().Should().Be("sync");
        data.GetProperty("status").GetString().Should().Be("succeeded");
        data.GetProperty("source_system").GetString().Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        data.GetProperty("records_fetched").GetInt32().Should().Be(2);
        data.GetProperty("events_published").GetInt32().Should().Be(2);
        data.GetProperty("duplicates_skipped").GetInt32().Should().Be(0);
        data.GetProperty("failed_records").GetInt32().Should().Be(0);
        data.GetProperty("run_id").GetString().Should().NotBeNullOrEmpty();

        host.Ingest.Events.Should().HaveCount(2);
        host.SyncState.Runs.Should().ContainSingle()
            .Which.Trigger.Should().Be(ConnectorSyncTrigger.Manual, "the server mints the trigger");
        host.Health.Observations.Should().Equal("reachable", "successful_sync");
    }

    [Fact]
    public async Task ThePublicRoute_TakesNoBody_SoNoCallerCanChooseTheTriggerOrTheTenant()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        ScriptSync(host);
        var client = host.Factory.CreateClientForOrg(OrgA);

        // A body asking for a scheduled run against another tenant changes nothing: it is not read.
        var body = new StringContent(
            """{"trigger":"scheduled","organization_id":"0bcd0000-0000-4000-8000-0000000000b2"}""",
            System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync($"/v1/connectors/{id}/sync", body);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.SyncState.Runs.Should().ContainSingle().Which.Trigger.Should().Be(ConnectorSyncTrigger.Manual);
    }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — NO CALLER CAN CHOOSE THE FENCE. A forged <c>X-Orqentra-Event-Type-Fence</c> header and
    /// a fence-like body field on the public route are ignored: every dispatch carries the generation from the
    /// persisted ownership row, and neither the forged value nor the real one appears in the response, the run
    /// message, health or any event body.
    /// </summary>
    [Fact]
    public async Task ACallerSuppliedFence_HeaderOrBody_NeverReplacesTheDatabaseGeneration()
    {
        const long Persisted = 7_340_033;
        const string Forged = "999000999";

        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        host.Configuration.EventTypeFenceGeneration = Persisted;
        ScriptSync(host);
        var client = host.Factory.CreateClientForOrg(OrgA);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/v1/connectors/{id}/sync")
        {
            Content = new StringContent(
                $$"""{"event_type_fence_generation":{{Forged}},"fence":{{Forged}},"generation":{{Forged}}}""",
                System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Orqentra-Event-Type-Fence", Forged);
        request.Headers.Add("X-Orqentra-Event-Type-Fence-Generation", Forged);

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Ingest.Events.Should().HaveCount(2);
        host.Ingest.Fences.Should().AllSatisfy(f => f.Generation.Should().Be(Persisted,
            "the fence is built from the persisted row only; an inbound header or body is never read"));

        var responseText = await response.Content.ReadAsStringAsync();
        foreach (var leak in new[] { Forged, Persisted.ToString(System.Globalization.CultureInfo.InvariantCulture) })
        {
            responseText.Should().NotContain(leak, "the fence is not response data");
            host.Ingest.Bodies.Should().AllSatisfy(b => b.Should().NotContain(leak), "nor event payload");
            host.SyncState.Completions.Should().AllSatisfy(c => (c.Error ?? "").Should().NotContain(leak), "nor run history");
        }
    }

    [Fact]
    public async Task GetSyncHistory_ReturnsThePersistedRuns_WithModeReal()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        ScriptSync(host);
        var client = host.Factory.CreateClientForOrg(OrgA);

        await client.PostAsync($"/v1/connectors/{id}/sync", null);

        // The recording store answers history from its own rows; project the run the sync just completed.
        var completion = host.SyncState.Completions.Single();
        host.SyncState.HistoryRows.Add(new ConnectorPersistedSyncRun
        {
            SyncRunId = completion.RunId,
            OrganizationId = OrgA,
            ConnectorId = id,
            Trigger = ConnectorSyncTrigger.Manual,
            Status = completion.Status,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            FinishedAt = DateTimeOffset.UtcNow,
            Counters = completion.Counters,
            ConfigurationRevision = 1,
        });

        var response = await client.GetAsync($"/v1/connectors/{id}/sync-history");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var runs = document.RootElement.GetProperty("data");
        runs.GetArrayLength().Should().Be(1);
        runs[0].GetProperty("mode").GetString().Should().Be("real");
        runs[0].GetProperty("trigger").GetString().Should().Be("manual");
        runs[0].GetProperty("status").GetString().Should().Be("success");
        runs[0].TryGetProperty("configuration_revision", out _).Should().BeFalse();
    }

    [Fact]
    public async Task GetSyncHistory_WithNoRuns_Is200AndAnEmptyPage_NotAnError()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.GetAsync($"/v1/connectors/{id}/sync-history");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("data").GetArrayLength().Should().Be(0);
    }

    // ── Tenancy ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnotherTenant_Gets404OnBothRoutes_BeforeVaultMicrosoftOrTheSyncStore()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var intruder = host.Factory.CreateClientForOrg(OrgB);

        (await intruder.PostAsync($"/v1/connectors/{id}/sync", null)).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        (await intruder.GetAsync($"/v1/connectors/{id}/sync-history")).StatusCode
            .Should().Be(HttpStatusCode.NotFound);

        host.Http.CallCount.Should().Be(0, "a cross-tenant request reaches no vendor");
        host.SyncState.Runs.Should().BeEmpty();
        host.SyncState.Acquisitions.Should().BeEmpty();
        host.Ingest.Events.Should().BeEmpty();
    }

    // ── D-SI-1: the generic disabled-connector kill-switch applies to Business Central too ─────

    /// <summary>
    /// D-SI-1 is generic H1b semantics, not an Odoo rule: a DISABLED Business Central connector's sync is refused at
    /// admission with 409 CONNECTOR_DISABLED — before BeginRun, Vault, Entra, Business Central and ingest, with no health.
    /// Another tenant's disabled connector stays 404; re-enabling admits the next sync normally.
    /// </summary>
    [Fact]
    public async Task ADisabledConnector_IsRefused409_BeforeAnyRunVaultVendorDispatchOrHealth_AndReEnableAdmits()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var record = (await host.Connectors.FindAsync(id, OrgA))!;
        record.Enabled = false;
        await host.Connectors.UpdateAsync(record);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync($"/v1/connectors/{id}/sync", null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using (var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
        {
            var error = document.RootElement.GetProperty("errors")[0];
            error.GetProperty("code").GetString().Should().Be("CONNECTOR_DISABLED");
            error.GetProperty("message").GetString().Should().Be(
                "This connector is disabled. Enable it before running a sync or backfill.");
        }
        host.SyncState.Runs.Should().BeEmpty("no run row");
        host.Http.CallCount.Should().Be(0, "no Entra token request, no Business Central call");
        host.Vault.GetSecretCallCount.Should().Be(0, "no client-secret read");
        host.Ingest.Events.Should().BeEmpty("no dispatch");
        host.Health.Observations.Should().BeEmpty("a disabled refusal is not a health observation");

        (await host.Factory.CreateClientForOrg(OrgB).PostAsync($"/v1/connectors/{id}/sync", null)).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "tenant binding precedes any state-specific answer");

        record.Enabled = true;
        await host.Connectors.UpdateAsync(record);
        ScriptSync(host);
        var admitted = await client.PostAsync($"/v1/connectors/{id}/sync", null);
        admitted.StatusCode.Should().Be(HttpStatusCode.OK);
        host.SyncState.Runs.Should().NotBeEmpty("re-enabled: the next admission proceeds normally");
    }

    /// <summary>Business Central discovery is non-emitting: a disabled connector can still be rediscovered.</summary>
    [Fact]
    public async Task ADisabledConnector_CanStillRunDiscovery_BecauseItEmitsNothing()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var record = (await host.Connectors.FindAsync(id, OrgA))!;
        record.Enabled = false;
        await host.Connectors.UpdateAsync(record);

        var response = await host.Factory.CreateClientForOrg(OrgA).PostAsync($"/v1/connectors/{id}/discovery", null);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("CONNECTOR_DISABLED", "discovery is non-emitting: D-SI-1 does not apply to it");
        host.Http.CallCount.Should().BeGreaterThan(0, "admission passed and discovery reached the vendor boundary: {0}", body);
    }

    // ── Admission ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnUnverifiedConnector_IsAFailedSync_WithNoVaultMicrosoftIngestOrRun()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA, revision: 2, verified: 1);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync($"/v1/connectors/{id}/sync", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataOf(response)).GetProperty("status").GetString().Should().Be("failed");
        host.Http.CallCount.Should().Be(0);
        host.SyncState.Runs.Should().BeEmpty("admission is decided before any run row exists");
        host.Ingest.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Backfill_Remains422_WhileSyncIsLive()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync(
            $"/v1/connectors/{id}/backfill",
            new StringContent("""{"mode":"rebuild_missing"}""", System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("errors")[0].GetProperty("code").GetString()
            .Should().Be("CONNECTOR_OPERATION_NOT_SUPPORTED");
    }

    [Fact]
    public async Task TheCapabilitiesRoute_ReportsTheFourLiveCapabilities()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.GetAsync($"/v1/connectors/{id}/capabilities");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        document.RootElement.GetProperty("data").GetProperty("capabilities")
            .EnumerateArray().Select(c => c.GetString()).Should().Equal(
                "discovery", "incremental_sync", "sync", "test_connection");
    }
}
