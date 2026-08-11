using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Unit tests for OdooSchedulerService.
/// Uses a real IServiceScopeFactory built from a ServiceCollection so scoped
/// resolution works correctly, while all external dependencies are in-memory fakes.
/// TickAsync is called directly (bypassing the timer loop) to test scheduling logic.
/// </summary>
public sealed class OdooSchedulerServiceTests
{
    private const string OrgId = "00000000-0000-0000-0000-000000000001";

    // ── Builder helpers ───────────────────────────────────────────────────────

    private static (OdooSchedulerService scheduler,
        InMemoryConnectorRepository repo,
        InMemoryOdooConnectorService odooSvc,
        InMemorySecretStore secretStore)
        BuildScheduler(
            bool pollingEnabled   = true,
            bool enableMockPolling = false,
            int intervalMinutes   = 5)
    {
        var repo        = new InMemoryConnectorRepository();
        var odooSvc     = new InMemoryOdooConnectorService();
        var secretStore = new InMemorySecretStore();

        var services = new ServiceCollection();
        services.AddSingleton<IConnectorRepository>(repo);
        services.AddSingleton<IOdooConnectorService>(odooSvc);
        services.AddSingleton<ISecretStore>(secretStore);
        services.AddSingleton<IConfiguration>(OrqentraApi.Tests.Secrets.TestVaultConfig.Build());
        var provider = services.BuildServiceProvider();

        var opts = Options.Create(new OdooPollingOptions
        {
            PollingEnabled        = pollingEnabled,
            PollingIntervalMinutes = intervalMinutes,
            EnableMockPolling     = enableMockPolling,
        });

        var scheduler = new OdooSchedulerService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            opts,
            NullLogger<OdooSchedulerService>.Instance);

        return (scheduler, repo, odooSvc, secretStore);
    }

    private static async Task<Guid> SeedEnabledOdooConnectorAsync(
        InMemoryConnectorRepository repo, string orgId = OrgId)
    {
        var record = new ConnectorRecord
        {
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

    private static async Task<Guid> SeedDisabledOdooConnectorAsync(
        InMemoryConnectorRepository repo, string orgId = OrgId)
    {
        var record = new ConnectorRecord
        {
            ConnectorId    = Guid.NewGuid(),
            OrganizationId = orgId,
            ConnectorType  = "erp",
            SourceSystem   = "odoo",
            CredentialRef  = "",
            AuthMethod     = "api_key",
            TransportMode  = "polling",
            PollingIntervalSec = 300,
            Version        = "17.0",
            Enabled        = false,
            CreatedAt      = DateTimeOffset.UtcNow,
            UpdatedAt      = DateTimeOffset.UtcNow,
        };
        await repo.CreateAsync(record);
        return record.ConnectorId;
    }

    // ── Enabled connector discovery ───────────────────────────────────────────

    [Fact]
    public async Task Scheduler_CallsSyncNow_ForEnabledOdooConnector()
    {
        var (scheduler, repo, odooSvc, secretStore) = BuildScheduler(enableMockPolling: true);
        await SeedEnabledOdooConnectorAsync(repo);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().HaveCount(1);
    }

    [Fact]
    public async Task Scheduler_SyncsWithScheduledTrigger()
    {
        var (scheduler, repo, odooSvc, _) = BuildScheduler(enableMockPolling: true);
        await SeedEnabledOdooConnectorAsync(repo);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().ContainSingle(c => c.Trigger == "scheduled");
    }

    [Fact]
    public async Task Scheduler_SyncsWithCorrectOrgId()
    {
        var (scheduler, repo, odooSvc, _) = BuildScheduler(enableMockPolling: true);
        await SeedEnabledOdooConnectorAsync(repo, OrgId);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().ContainSingle(c => c.OrgId == OrgId);
    }

    [Fact]
    public async Task Scheduler_SyncsMultipleEnabledConnectors()
    {
        var org2 = "00000000-0000-0000-0000-000000000002";
        var (scheduler, repo, odooSvc, _) = BuildScheduler(enableMockPolling: true);
        await SeedEnabledOdooConnectorAsync(repo, OrgId);
        await SeedEnabledOdooConnectorAsync(repo, org2);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().HaveCount(2);
        odooSvc.SyncCalls.Select(c => c.OrgId).Should().BeEquivalentTo([OrgId, org2]);
    }

    // ── Disabled connector skip ───────────────────────────────────────────────

    [Fact]
    public async Task Scheduler_SkipsDisabledConnectors()
    {
        var (scheduler, repo, odooSvc, _) = BuildScheduler(enableMockPolling: true);
        await SeedDisabledOdooConnectorAsync(repo);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task Scheduler_SkipsDisabledButSyncsEnabled_WhenBothExist()
    {
        var org2 = "00000000-0000-0000-0000-000000000002";
        var (scheduler, repo, odooSvc, _) = BuildScheduler(enableMockPolling: true);
        await SeedDisabledOdooConnectorAsync(repo, OrgId);
        await SeedEnabledOdooConnectorAsync(repo, org2);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().ContainSingle(c => c.OrgId == org2);
    }

    // ── No connectors ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Scheduler_DoesNothing_WhenNoConnectors()
    {
        var (scheduler, _, odooSvc, _) = BuildScheduler(enableMockPolling: true);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().BeEmpty();
    }

    // ── Mock polling guard ────────────────────────────────────────────────────

    [Fact]
    public async Task Scheduler_SkipsMockSync_WhenEnableMockPollingFalse_AndNoKey()
    {
        var (scheduler, repo, odooSvc, secretStore) =
            BuildScheduler(enableMockPolling: false);  // mock polling disabled
        await SeedEnabledOdooConnectorAsync(repo);     // no API key in secretStore

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().BeEmpty(
            "connector has no API key and EnableMockPolling=false");
    }

    [Fact]
    public async Task Scheduler_RunsMockSync_WhenEnableMockPollingTrue_AndNoKey()
    {
        var (scheduler, repo, odooSvc, _) =
            BuildScheduler(enableMockPolling: true);   // mock polling enabled
        await SeedEnabledOdooConnectorAsync(repo);     // no API key

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().HaveCount(1);
    }

    [Fact]
    public async Task Scheduler_RunsRealSync_WhenApiKeyPresent_RegardlessOfMockFlag()
    {
        var (scheduler, repo, odooSvc, secretStore) =
            BuildScheduler(enableMockPolling: false);
        var connectorId = await SeedEnabledOdooConnectorAsync(repo);

        // Establish the connector's credential reference (normally done by ConfigureAsync)
        // before storing the secret, so the scheduler's lookup of connector.CredentialRef
        // resolves to the same reference used here.
        var reference = CredentialReference.Create("development", Guid.Parse(OrgId), connectorId);
        var connector = (await repo.ListByOrgAsync(OrgId)).First(c => c.ConnectorId == connectorId);
        connector.CredentialRef = reference.ToString();
        await repo.UpdateAsync(connector);

        await secretStore.StoreSecretAsync(reference, "api_key", "real-api-key");

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().HaveCount(1,
            "real API key is present so sync should run even with EnableMockPolling=false");
    }

    // ── Overlap prevention ────────────────────────────────────────────────────

    [Fact]
    public async Task Scheduler_SkipsConnector_WhenAlreadyActiveInActiveSyncs()
    {
        var (scheduler, repo, odooSvc, _) = BuildScheduler(enableMockPolling: true);
        var connectorId = await SeedEnabledOdooConnectorAsync(repo);

        // Pre-populate the active-syncs set to simulate an in-progress run.
        scheduler.ActiveSyncs.TryAdd(connectorId, 0);

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().BeEmpty(
            "connector is already locked in ActiveSyncs — tick should skip it");
    }

    [Fact]
    public async Task Scheduler_ClearsActiveSyncs_AfterSyncCompletes()
    {
        var (scheduler, repo, odooSvc, _) = BuildScheduler(enableMockPolling: true);
        var connectorId = await SeedEnabledOdooConnectorAsync(repo);

        await scheduler.TickAsync(CancellationToken.None);

        scheduler.ActiveSyncs.ContainsKey(connectorId).Should().BeFalse(
            "active sync slot must be released after completion");
    }

    // ── Scheduled trigger vs manual trigger ──────────────────────────────────

    [Fact]
    public async Task ManualSyncNow_UsesTriggerManual()
    {
        // This is tested indirectly: OdooConnectorServiceTests already verify that
        // SyncNow with no trigger argument defaults to "manual" in the history record.
        // Here we just verify InMemoryOdooConnectorService records the trigger correctly.
        var odooSvc = new InMemoryOdooConnectorService();

        await odooSvc.SyncNowAsync("org-test");  // no trigger argument — defaults to "manual"

        odooSvc.SyncCalls.Should().ContainSingle(c => c.Trigger == "manual");
    }
}
