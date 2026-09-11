using OrqentraApi.Connectors.Framework;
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
        CountingSchedulerSecretStore secretStore)
        BuildScheduler(
            bool pollingEnabled   = true,
            bool enableMockPolling = false,
            int intervalMinutes   = 5)
    {
        var repo        = new InMemoryConnectorRepository();
        var odooSvc     = new InMemoryOdooConnectorService();
        // COUNTING, so "the scheduler touched Vault zero times" is an assertion and not an assumption.
        var secretStore = new CountingSchedulerSecretStore();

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

        odooSvc.SyncCalls.Should().ContainSingle(c => c.Trigger == ConnectorSyncTrigger.Scheduled);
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

    // ── B-3: no Vault work before eligibility ─────────────────────────────────

    /// <summary>
    /// THE SCHEDULER NO LONGER DECIDES CREDENTIAL POLICY, AND NO LONGER TOUCHES VAULT.
    ///
    /// It used to resolve a credential reference and call <c>HasSecretAsync</c> for EVERY enumerated
    /// connector on EVERY tick, before anything had decided the connector was eligible — so a connector
    /// blocked by a pending secret mutation, an unverified epoch or an unsupported schema had its secret
    /// read anyway, forever, on a timer. It then applied its own policy on the answer: "no key and mock
    /// polling off means skip", which duplicated and could disagree with the gate's own
    /// CredentialInvalid verdict, and gated a mock branch that has been unreachable all along.
    ///
    /// Now it delegates unconditionally and the GATE decides. Vault is reached only after admission and
    /// after the overlap lock is held, inside the executor.
    ///
    /// These two cases replace tests that asserted the old skip and the fictional mock run. Both are
    /// written from the SAME rig with opposite EnableMockPolling values to show the flag no longer
    /// changes anything the scheduler does.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scheduler_DelegatesRegardlessOfCredentialState_AndNeverTouchesVault(
        bool enableMockPolling)
    {
        var (scheduler, repo, odooSvc, secretStore) = BuildScheduler(enableMockPolling: enableMockPolling);
        await SeedEnabledOdooConnectorAsync(repo);     // deliberately NO api_key in the store

        await scheduler.TickAsync(CancellationToken.None);

        odooSvc.SyncCalls.Should().HaveCount(1,
            "the scheduler delegates and lets the generic gate decide runnability — it no longer " +
            "pre-judges a connector on whether a secret happens to be present");

        secretStore.Calls.Should().Be(0,
            "B-3: NO Vault work may happen before eligibility. Reading a secret for a connector " +
            "nobody has admitted is the ordering inversion this removed");
    }

    /// <summary>
    /// EnableMockPolling is now inert in this service. Pinned so a future reader does not restore a
    /// pre-check to "make the flag work again": the mock path it gated cannot run at all.
    /// </summary>
    [Fact]
    public async Task EnableMockPolling_ChangesNothingTheSchedulerDoes()
    {
        var (offScheduler, offRepo, offSvc, _) = BuildScheduler(enableMockPolling: false);
        await SeedEnabledOdooConnectorAsync(offRepo);
        await offScheduler.TickAsync(CancellationToken.None);

        var (onScheduler, onRepo, onSvc, _) = BuildScheduler(enableMockPolling: true);
        await SeedEnabledOdooConnectorAsync(onRepo);
        await onScheduler.TickAsync(CancellationToken.None);

        offSvc.SyncCalls.Count.Should().Be(onSvc.SyncCalls.Count);
        offSvc.SyncCalls.Should().AllSatisfy(c =>
            c.Trigger.Should().Be(ConnectorSyncTrigger.Scheduled));
        onSvc.SyncCalls.Should().AllSatisfy(c =>
            c.Trigger.Should().Be(ConnectorSyncTrigger.Scheduled));
    }

    /// <summary>
    /// THE SCHEDULED CONTEXT, AS THE SERVICE ACTUALLY RECEIVES IT. A structural guard proves the
    /// source text; this proves the value that arrives.
    /// </summary>
    [Fact]
    public async Task Scheduler_SendsASystemContextWithNoActorAndTheEnumeratedConnector()
    {
        var (scheduler, repo, odooSvc, _) = BuildScheduler();
        var connectorId = await SeedEnabledOdooConnectorAsync(repo);

        await scheduler.TickAsync(CancellationToken.None);

        var context = odooSvc.SyncContexts.Should().ContainSingle().Subject;
        context.OrganizationId.Should().Be(OrgId);
        context.ConnectorId.Should().Be(connectorId,
            "the context must name the instance the scheduler enumerated");
        context.ActorUserId.Should().BeNull("no user asked for a scheduled run");
        context.Provenance.Should().Be(ConnectorRequestProvenance.System,
            "scheduled execution is genuinely non-HTTP; inventing request metadata would be a lie");
        context.Provenance.RequestId.Should().BeNull();
        context.Provenance.IpAddress.Should().BeNull();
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

        await odooSvc.SyncNowAsync("org-test");  // no trigger argument — defaults to Manual

        odooSvc.SyncCalls.Should().ContainSingle(c => c.Trigger == ConnectorSyncTrigger.Manual);
    }
}


/// <summary>
/// Counts every secret-store call so a test can assert the scheduler performs NONE. A plain
/// InMemorySecretStore would let "the scheduler no longer touches Vault" pass vacuously.
/// </summary>
internal sealed class CountingSchedulerSecretStore : OrqentraApi.Secrets.ISecretStore
{
    public int Calls { get; private set; }

    public Task<bool> HasSecretAsync(
        OrqentraApi.Secrets.CredentialReference reference, string key, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(false);
    }

    public Task<string?> GetSecretAsync(
        OrqentraApi.Secrets.CredentialReference reference, string key, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult<string?>(null);
    }

    public Task StoreSecretAsync(
        OrqentraApi.Secrets.CredentialReference reference, string key, string value,
        CancellationToken ct = default)
    {
        Calls++;
        return Task.CompletedTask;
    }

    public Task ApplySecretChangesAsync(
        OrqentraApi.Secrets.CredentialReference reference,
        IReadOnlyList<OrqentraApi.Secrets.SecretFieldChange> changes, CancellationToken ct = default)
    {
        Calls++;
        return Task.CompletedTask;
    }

    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
        OrqentraApi.Secrets.CredentialReference reference, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));
    }
}
