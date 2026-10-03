using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Connectors.Scheduling;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>Runs only when a DISPOSABLE scheduler database is configured (scripts/test-scheduler-runtime-harness.ps1).</summary>
public sealed class RequiresSchedulerDatabaseFactAttribute : FactAttribute
{
    public RequiresSchedulerDatabaseFactAttribute()
    {
        var reason = RlsHarnessEnvironment.ApiSkipReason ?? RlsHarnessEnvironment.AdminSkipReason
                     ?? SchedulerRuntimeRlsTests.SchedulerSkipReason;
        if (reason is not null) Skip = reason;
    }
}

/// <summary>
/// CONNECTOR SCHEDULER IDENTITY SI-3 + D-SI-1 — ON REAL, DISPOSABLE POSTGRESQL.
///
/// The database is built by <c>scripts/test-scheduler-runtime-harness.ps1</c>: V042 → the SI-1 scheduler bootstrap →
/// V043 → the scheduler and API grant scripts → orqentra_scheduler's password; never the shared 5433 cluster, never
/// real development. Three identities: orqentra_api (the request runtime, RLS-bound), orqentra_scheduler (the
/// dedicated fleet reader) and the owner (fixtures and observation only).
///
/// Proves: the exact fleet (two tenants, enabled Odoo only, identity pairs only); the ordinary API still sees no fleet;
/// the identity/posture verification and its refusals; one leader among replicas, held for the whole tick on one
/// connection and released on completion, exception and cancellation; a lost leader connection stops the tick; and,
/// through the REAL H1b path, disable-after-enumeration and delete-after-enumeration with zero source-side work, plus
/// the manual D-SI-1 refusal, its tenant privacy and re-enable.
/// </summary>
[Collection("SchedulerRuntimeRls")]
public sealed class SchedulerRuntimeRlsTests
{
    private const string SchedulerVar = "ORQENTRA_SCHEDULER_TEST_CONNSTRING";

    private const string OrgA = "5c3a0000-0000-4000-8000-0000000000a1";
    private const string OrgB = "5c3a0000-0000-4000-8000-0000000000b2";
    private static readonly Guid A1 = Guid.Parse("5c3ac000-0000-4000-8000-0000000000a1");   // odoo, enabled
    private static readonly Guid A2 = Guid.Parse("5c3ac000-0000-4000-8000-0000000000a2");   // odoo, DISABLED
    private static readonly Guid A3 = Guid.Parse("5c3ac000-0000-4000-8000-0000000000a3");   // business central, enabled
    private static readonly Guid B1 = Guid.Parse("5c3ac000-0000-4000-8000-0000000000b1");   // odoo, enabled
    private static readonly Guid[] Fixture = [A1, A2, A3, B1];

    internal static string? SchedulerSkipReason
    {
        get
        {
            var value = Environment.GetEnvironmentVariable(SchedulerVar);
            if (string.IsNullOrWhiteSpace(value)) return $"{SchedulerVar} is not set — scheduler runtime harness skipped.";
            try
            {
                var b = new NpgsqlConnectionStringBuilder(value);
                if (b.Database is not { } db || !db.Contains("rls_test", StringComparison.OrdinalIgnoreCase))
                    return $"{SchedulerVar} does not target a disposable rls_test database.";
                if (b.Username != SchedulerDatabaseContract.Role)
                    return $"{SchedulerVar} is not the orqentra_scheduler identity.";
            }
            catch { return $"{SchedulerVar} is not a valid connection string."; }
            return null;
        }
    }

    private static string SchedulerConnectionString => Environment.GetEnvironmentVariable(SchedulerVar)!;

    // ── The fleet ──────────────────────────────────────────────────────────────────────────

    [RequiresSchedulerDatabaseFact]
    public async Task TheFleet_IsExactlyTheEnabledOdooConnectors_OfEveryTenant_AsIdentityPairs()
    {
        await SeedAsync();
        await using var authority = Authority();
        (await authority.VerifyAsync(CancellationToken.None)).Verified.Should().BeTrue();

        await using var leadership = (await authority.TryAcquireLeadershipAsync(CancellationToken.None))!;
        var candidates = await leadership.EnumerateOdooCandidatesAsync(CancellationToken.None);

        candidates.Should().Equal(await AdminTruthAsync(), "the scheduler reads exactly the enabled Odoo fleet, ordered");
        candidates.Should().Contain([new(Guid.Parse(OrgA), A1), new(Guid.Parse(OrgB), B1)]);
        candidates.Select(c => c.ConnectorId).Should().NotContain([A2, A3], "disabled Odoo and Business Central are never candidates");
        candidates.Select(c => c.OrganizationId).Distinct().Should().HaveCountGreaterThanOrEqualTo(2, "both tenants, no context");
    }

    [RequiresSchedulerDatabaseFact]
    public async Task TheOrdinaryApiIdentity_StillHasNoFleetAuthority()
    {
        await SeedAsync();
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        (await ScalarAsync<long>(conn, "SELECT count(*) FROM connectors")).Should().Be(0, "no tenant context = no rows");
        await using (var set = new NpgsqlCommand($"SET app.current_organization_id = '{OrgA}'", conn)) await set.ExecuteNonQueryAsync();
        (await ScalarAsync<long>(conn, $"SELECT count(*) FROM connectors WHERE organization_id <> '{OrgA}'")).Should().Be(0);
        (await ScalarAsync<long>(conn, "SELECT count(*) FROM connectors WHERE id = ANY(@ids)", ("ids", Fixture))).Should().Be(3);
        (await ScalarAsync<string>(conn, "SELECT current_user")).Should().Be("orqentra_api");
    }

    // ── Identity and posture ───────────────────────────────────────────────────────────────

    [RequiresSchedulerDatabaseFact]
    public async Task Verification_ProvesTheExactIdentity_AndRefusesEveryWrongOne_WithNoFallback()
    {
        await using (var ok = Authority()) (await ok.VerifyAsync(CancellationToken.None)).Should().Be(SchedulerVerification.Ok());

        PostgresSchedulerFleetAuthority.Create(RlsHarnessEnvironment.ApiConnectionString).Reason
            .Should().Be(SchedulerReasons.WrongIdentity, "orqentra_api is never accepted as the scheduler");
        PostgresSchedulerFleetAuthority.Create(RlsHarnessEnvironment.AdminConnectionString).Reason
            .Should().Be(SchedulerReasons.WrongIdentity);
        PostgresSchedulerFleetAuthority.Create((string?)null).Reason.Should().Be(SchedulerReasons.NotConfigured);

        var wrongPassword = new NpgsqlConnectionStringBuilder(SchedulerConnectionString) { Password = "not-the-password" };
        await using (var bad = PostgresSchedulerFleetAuthority.Create(wrongPassword.ConnectionString).Authority!)
            (await bad.VerifyAsync(CancellationToken.None)).Reason.Should().Be(SchedulerReasons.AuthFailed);

        var unreachable = new NpgsqlConnectionStringBuilder(SchedulerConnectionString) { Port = 1, Timeout = 2 };
        await using (var down = PostgresSchedulerFleetAuthority.Create(unreachable.ConnectionString).Authority!)
            (await down.VerifyAsync(CancellationToken.None)).Reason.Should().Be(SchedulerReasons.Unreachable);

        var otherDb = new NpgsqlConnectionStringBuilder(SchedulerConnectionString) { Database = "postgres" };
        await using (var wrongDb = PostgresSchedulerFleetAuthority.Create(otherDb.ConnectionString).Authority!)
            (await wrongDb.VerifyAsync(CancellationToken.None)).Verified.Should().BeFalse("no connectors table, no V043 policy");
    }

    [RequiresSchedulerDatabaseFact]
    public async Task PostureDrift_IsRefused_AtVerification_AndAtTheStartOfALeaderTick()
    {
        await SeedAsync();
        await using var tickAuthority = Authority();
        var (scheduler, funnel) = await ReadySchedulerAsync(tickAuthority);
        foreach (var (drift, restore) in new[]
                 {
                     ("GRANT SELECT ON connectors TO orqentra_scheduler",
                      // A table-level REVOKE also removes the column grants: restore the exact SI-1 grant after it.
                      "REVOKE SELECT ON connectors FROM orqentra_scheduler; GRANT SELECT (id, organization_id, source_system, enabled) ON connectors TO orqentra_scheduler"),
                     ("GRANT SELECT (configuration) ON connectors TO orqentra_scheduler", "REVOKE SELECT (configuration) ON connectors FROM orqentra_scheduler"),
                     ("ALTER POLICY orqentra_scheduler_fleet_select ON connectors TO PUBLIC", "ALTER POLICY orqentra_scheduler_fleet_select ON connectors TO orqentra_scheduler"),
                 })
        {
            await AdminAsync(drift);
            try
            {
                await using var authority = Authority();
                (await authority.VerifyAsync(CancellationToken.None)).Reason.Should().Be(SchedulerReasons.PostureMismatch, drift);

                // An already-verified scheduler re-proves the posture on its leader connection before enumerating.
                var tick = await scheduler.TickAsync(CancellationToken.None);
                tick.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed, drift);
                tick.Reason.Should().Be("posture");
                funnel.SyncCalls.Should().BeEmpty();
            }
            finally { await AdminAsync(restore); }
        }
        await using var back = Authority();
        (await back.VerifyAsync(CancellationToken.None)).Verified.Should().BeTrue("restored to the exact SI-1 posture");
    }

    // ── Leadership ─────────────────────────────────────────────────────────────────────────

    [RequiresSchedulerDatabaseFact]
    public async Task OfTwoInstances_ExactlyOneLeads_AndTheOtherLeadsOnlyAfterRelease()
    {
        await using var one = Authority();
        await using var two = Authority();

        var both = await Task.WhenAll(one.TryAcquireLeadershipAsync(CancellationToken.None), two.TryAcquireLeadershipAsync(CancellationToken.None));
        both.Count(l => l is not null).Should().Be(1, "exactly one replica leads");
        var leader = both.Single(l => l is not null)!;
        (await LeaderLocksAsync()).Should().Be(1);

        (await two.TryAcquireLeadershipAsync(CancellationToken.None) ?? await one.TryAcquireLeadershipAsync(CancellationToken.None))
            .Should().BeNull("still held");

        await leader.DisposeAsync();
        (await LeaderLocksAsync()).Should().Be(0, "released explicitly, no durable state");

        await using var next = await two.TryAcquireLeadershipAsync(CancellationToken.None);
        next.Should().NotBeNull("after release a later tick on either instance may lead");
    }

    [RequiresSchedulerDatabaseFact]
    public async Task TwoSchedulers_TickingConcurrently_OnlyTheLeaderEnumeratesAndStarts_ForTheWholeTick()
    {
        await SeedAsync();
        await using var authorityOne = Authority();
        await using var authorityTwo = Authority();
        var (leaderScheduler, leaderFunnel) = await ReadySchedulerAsync(authorityOne);
        var (otherScheduler, otherFunnel) = await ReadySchedulerAsync(authorityTwo);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockSeenDuringCandidates = new List<long>();
        leaderFunnel.SyncBehavior = _ =>
        {
            lockSeenDuringCandidates.Add(LeaderLocksAsync().GetAwaiter().GetResult());
            entered.TrySetResult();
            // Bounded: a failure below can never strand the leader (and with it the whole test host).
            release.Task.Wait(TimeSpan.FromSeconds(30));
            return null;
        };

        var leaderTick = Task.Run(() => leaderScheduler.TickAsync(CancellationToken.None));
        SchedulerTickReport tick;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

            var otherTick = await otherScheduler.TickAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            otherTick.Outcome.Should().Be(SchedulerTickOutcome.NotLeader);
            otherTick.Candidates.Should().BeEmpty("the non-leader does not enumerate");
            otherFunnel.SyncCalls.Should().BeEmpty("the non-leader starts nothing");
        }
        finally
        {
            // Always release the blocked leader — an assertion above must fail the test, never hang it.
            release.TrySetResult();
        }
        tick = await leaderTick.WaitAsync(TimeSpan.FromSeconds(60));
        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        leaderFunnel.SyncCalls.Should().HaveCount((await AdminTruthAsync()).Count, "every candidate started exactly once, by the leader");
        lockSeenDuringCandidates.Should().OnlyContain(n => n == 1, "the lock is held while every candidate runs");
        (await LeaderLocksAsync()).Should().Be(0, "released only after the last candidate");

        (await otherScheduler.TickAsync(CancellationToken.None)).Outcome.Should().Be(SchedulerTickOutcome.Completed,
            "after release the other instance may lead");
    }

    [RequiresSchedulerDatabaseFact]
    public async Task AnException_OrCancellation_StillReleasesTheLock()
    {
        await SeedAsync();
        await using var authority = Authority();
        var (scheduler, funnel) = await ReadySchedulerAsync(authority);

        funnel.SyncBehavior = _ => throw new InvalidOperationException("source fault");
        (await scheduler.TickAsync(CancellationToken.None)).Candidates.Should()
            .OnlyContain(c => c.Outcome == SchedulerCandidateOutcome.SourceFailed);
        (await LeaderLocksAsync()).Should().Be(0);

        using var cts = new CancellationTokenSource();
        funnel.SyncBehavior = _ => { cts.Cancel(); return null; };
        (await scheduler.TickAsync(cts.Token)).Outcome.Should().Be(SchedulerTickOutcome.Cancelled);
        (await LeaderLocksAsync()).Should().Be(0);
    }

    [RequiresSchedulerDatabaseFact]
    public async Task ALostLeaderConnection_StopsTheTick_AndNoFurtherCandidateStarts()
    {
        await SeedAsync();
        await using var authority = Authority();
        var (scheduler, funnel) = await ReadySchedulerAsync(authority);
        funnel.SyncBehavior = _ =>
        {
            AdminAsync("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename = 'orqentra_scheduler' AND application_name = 'orqentra-scheduler'")
                .GetAwaiter().GetResult();
            return null;
        };

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        tick.Reason.Should().Be("leadership");
        funnel.SyncCalls.Should().HaveCount(1, "the candidate after the lost connection never started");
        (await LeaderLocksAsync()).Should().Be(0, "the terminated session took the lock with it");
    }

    // ── D-SI-1 through the REAL H1b path ───────────────────────────────────────────────────

    [RequiresSchedulerDatabaseFact]
    public async Task DisableAfterEnumeration_IsSkippedByAdmission_WithNoVaultSourceDispatchRunRowOrHealthChange()
    {
        await SeedAsync();
        using var host = new SchedulerLiveFactory();
        await using var authority = Authority();
        string? healthAfterDisable = null;
        (int, int, int, int)? sideEffectsAfterA1 = null;

        // The race, deterministically: the fleet is read with A1 ENABLED; then — before A1's turn — a tenant-scoped
        // operator action disables it through the ordinary API identity.
        var race = new RaceAuthority(authority, async candidate =>
        {
            if (candidate == 0)
            {
                using var scope = host.Services.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IConnectorService>().DisableAsync(A1, OrgA.ToString());
                healthAfterDisable = await HealthAsync(A1);
            }
            else if (candidate == 1)
            {
                // A1 has been processed; B1 has not started. Every source-side counter so far is A1's.
                sideEffectsAfterA1 = (host.Secrets.HasSecretCalls, host.Secrets.GetSecretCalls, host.Clients.CreateCalls, host.Ingest.Requests);
            }
        });
        var scheduler = await LiveSchedulerAsync(host, race);
        var tick = await scheduler.TickAsync(CancellationToken.None);

        var a1 = tick.Candidates.Single(c => c.ConnectorId == A1);
        a1.Outcome.Should().Be(SchedulerCandidateOutcome.SkippedByAdmission);
        a1.Reason.Should().Be("connector_disabled");
        (await RunRowsAsync(A1)).Should().Be(0, "no run row");
        sideEffectsAfterA1.Should().Be((0, 0, 0, 0), "A1's refusal touched no Vault, no source client and no dispatch");
        healthAfterDisable.Should().Be("disabled|0|", "the operator's disable set the lifecycle status");
        (await HealthAsync(A1)).Should().Be(healthAfterDisable, "the refusal rewrote no health");

        tick.Candidates.Single(c => c.ConnectorId == B1).Outcome.Should().NotBe(SchedulerCandidateOutcome.SkippedByAdmission,
            "one tenant's disabled connector does not stop another tenant's candidate");
    }

    [RequiresSchedulerDatabaseFact]
    public async Task DeleteAfterEnumeration_IsDisappeared_AndTheTickContinues()
    {
        await SeedAsync();
        using var host = new SchedulerLiveFactory();
        await using var authority = Authority();
        var race = new RaceAuthority(authority, async candidate =>
        {
            if (candidate == 0) await AdminAsync($"DELETE FROM connector_event_type_declaration_generations WHERE connector_id = '{A1}'; DELETE FROM connectors WHERE id = '{A1}'");
        });

        var scheduler = await LiveSchedulerAsync(host, race);
        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        tick.Candidates.Single(c => c.ConnectorId == A1).Outcome.Should().Be(SchedulerCandidateOutcome.Disappeared);
        host.Secrets.HasSecretCalls.Should().BeLessThanOrEqualTo(tick.Candidates.Count(c => c.Outcome == SchedulerCandidateOutcome.Started));
    }

    [RequiresSchedulerDatabaseFact]
    public async Task ManualSync_OfADisabledConnector_Is409_ForeignIs404_AndReEnableAdmits()
    {
        await SeedAsync();
        using var host = new SchedulerLiveFactory();

        var a = host.CreateClientForOrg(OrgA);
        var refused = await a.PostAsync($"/v1/connectors/{A2}/sync", null);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using (var doc = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()))
        {
            var error = doc.RootElement.GetProperty("errors")[0];
            error.GetProperty("code").GetString().Should().Be("CONNECTOR_DISABLED");
            error.GetProperty("message").GetString().Should().Be(
                "This connector is disabled. Enable it before running a sync or backfill.");
        }
        (await RunRowsAsync(A2)).Should().Be(0);
        host.Secrets.HasSecretCalls.Should().Be(0);
        host.Clients.CreateCalls.Should().Be(0);
        host.Ingest.Requests.Should().Be(0);

        (await host.CreateClientForOrg(OrgB).PostAsync($"/v1/connectors/{A2}/sync", null)).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "another tenant's disabled connector is never reported as disabled");

        (await a.PostAsync($"/v1/connectors/{A2}/enable", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var admitted = await a.PostAsync($"/v1/connectors/{A2}/sync", null);
        admitted.StatusCode.Should().Be(HttpStatusCode.OK, "re-enabled: the next admission proceeds normally");
        (await RunRowsAsync(A2)).Should().Be(1);
    }

    // ── The production host: Polling off is free, Polling on is fail closed ───────────────────

    [RequiresSchedulerDatabaseFact]
    public async Task PollingOff_TheHostNeverOpensTheSchedulerIdentity_AndManualTrafficIsServed()
    {
        await SeedAsync();
        // The REAL scheduler connection string is present, yet polling is off: it must never be used.
        using var host = new SchedulerHostFactory(pollingEnabled: false, SchedulerConnectionString);
        var client = host.CreateClientForOrg(OrgA);

        (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.OK, "manual API traffic needs nothing from the scheduler");
        var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();
        await WaitForAsync(() => status.State == SchedulerRuntimeState.Disabled);

        (await SchedulerSessionsAsync()).Should().Be(0, "no scheduler connection was ever opened");
        (await LeaderLocksAsync()).Should().Be(0, "no leader lock was attempted");
        (await ReadinessChecksAsync(host)).Should().NotContainKey("scheduler_database_verified",
            "with polling off the scheduler identity is not part of readiness");
        (await CapabilitiesAsync(client, A1)).Should().NotContain("polling");
    }

    [RequiresSchedulerDatabaseFact]
    public async Task PollingOn_WithTheExactIdentity_IsVerified_Ready_AndAdvertisesPollingForOdooOnly()
    {
        await SeedAsync();
        using var host = new SchedulerHostFactory(pollingEnabled: true, SchedulerConnectionString);
        var client = host.CreateClientForOrg(OrgA);
        var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();
        await WaitForAsync(() => status.State is SchedulerRuntimeState.Verified or SchedulerRuntimeState.Refused);

        status.State.Should().Be(SchedulerRuntimeState.Verified, status.Reason);
        (await ReadinessChecksAsync(host))["scheduler_database_verified"].Should().Be("healthy");
        (await CapabilitiesAsync(client, A1)).Should().Contain("polling");
        (await CapabilitiesAsync(client, A3)).Should().NotContain("polling", "Business Central has no scheduler");
    }

    [RequiresSchedulerDatabaseFact]
    public async Task PollingOn_WithAWrongIdentity_IsRefused_NotReady_NoPolling_WithNoFallback_AndManualTrafficIsServed()
    {
        await SeedAsync();
        foreach (var (connection, reason) in new (string?, string)[]
                 {
                     (RlsHarnessEnvironment.ApiConnectionString, SchedulerReasons.WrongIdentity),
                     (null, SchedulerReasons.NotConfigured),
                     (new NpgsqlConnectionStringBuilder(SchedulerConnectionString) { Password = "wrong" }.ConnectionString, SchedulerReasons.AuthFailed),
                 })
        {
            using var host = new SchedulerHostFactory(pollingEnabled: true, connection);
            var client = host.CreateClientForOrg(OrgA);
            var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();
            await WaitForAsync(() => status.State == SchedulerRuntimeState.Refused);

            status.Reason.Should().Be(reason);
            (await ReadinessChecksAsync(host))["scheduler_database_verified"].Should().Be("unhealthy:" + reason,
                "a Polling=true API never claims the scheduler is ready when it cannot safely execute");
            (await CapabilitiesAsync(client, A1)).Should().NotContain("polling");
            (await client.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await LeaderLocksAsync()).Should().Be(0, "a refused scheduler never ticks");
        }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        // Host startup is asynchronous (BackgroundService): bounded and condition-driven, never a fixed sleep.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            deadline.Token.ThrowIfCancellationRequested();
            await Task.Delay(25, deadline.Token);
        }
    }

    private static async Task<Dictionary<string, string>> ReadinessChecksAsync(WebApplicationFactory<Program> host)
    {
        using var doc = JsonDocument.Parse(await (await host.CreateClient().GetAsync("/health/ready")).Content.ReadAsStringAsync());
        var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;
        return root.GetProperty("checks").EnumerateArray().ToDictionary(
            c => c.GetProperty("name").GetString()!,
            c => c.GetProperty("status").GetString() == "healthy"
                ? "healthy"
                : "unhealthy:" + (c.TryGetProperty("reason", out var r) ? r.GetString() : ""));
    }

    private static async Task<List<string?>> CapabilitiesAsync(HttpClient client, Guid id)
    {
        using var doc = JsonDocument.Parse(await (await client.GetAsync($"/v1/connectors/{id}/capabilities")).Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()).ToList();
    }

    private static async Task<long> SchedulerSessionsAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        return await ScalarAsync<long>(conn, "SELECT count(*) FROM pg_stat_activity WHERE usename = 'orqentra_scheduler'");
    }

    /// <summary>The production host INCLUDING its scheduler hosted service, with the given polling switch.</summary>
    private sealed class SchedulerHostFactory(bool pollingEnabled, string? schedulerConnection) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Jwt:PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
            builder.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
            builder.UseSetting("ConnectionStrings:Postgres", RlsHarnessEnvironment.ApiConnectionString!);
            if (schedulerConnection is not null) builder.UseSetting("ConnectionStrings:Scheduler", schedulerConnection);
            builder.UseSetting("Odoo:PollingEnabled", pollingEnabled ? "true" : "false");
            builder.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            ApiWebApplicationFactory.UseTestIamServiceToken(builder);
            builder.UseSetting("Vault:EnvironmentSegment", "development");
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(new LiveRlsFakeSecretStore());
                services.RemoveAll<IEventRepository>();
                services.AddSingleton<IEventRepository>(new OrqentraApi.Tests.Events.InMemoryEventRepository());
                foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService)
                             && d.ImplementationType?.Name == "KafkaTelemetryWarmup").ToList())
                    services.Remove(d);
            });
            return base.CreateHost(builder);
        }
    }

    // ── helpers ────────────────────────────────────────────────────────────────────────────

    private static PostgresSchedulerFleetAuthority Authority()
    {
        var created = PostgresSchedulerFleetAuthority.Create(SchedulerConnectionString);
        created.Authority.Should().NotBeNull(created.Reason);
        return (PostgresSchedulerFleetAuthority)created.Authority!;
    }

    /// <summary>A scheduler over the REAL authority and a recording funnel, verified through its own InitializeAsync.</summary>
    private static async Task<(OdooSchedulerService, InMemoryOdooConnectorService)> ReadySchedulerAsync(ISchedulerFleetAuthority authority)
    {
        var funnel = new InMemoryOdooConnectorService();
        var services = new ServiceCollection().AddSingleton<IOdooConnectorService>(funnel).BuildServiceProvider();
        var scheduler = new OdooSchedulerService(
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new OdooPollingOptions { PollingEnabled = true }), new SchedulerRuntimeStatus(),
            NullLogger<OdooSchedulerService>.Instance, () => new SchedulerAuthorityCreation(authority, null));
        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeTrue("the disposable identity is exact");
        return (scheduler, funnel);
    }

    /// <summary>A scheduler over the PRODUCTION funnel of the live API host (real H1b as orqentra_api).</summary>
    private static async Task<OdooSchedulerService> LiveSchedulerAsync(SchedulerLiveFactory host, ISchedulerFleetAuthority authority)
    {
        var scheduler = new OdooSchedulerService(
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new OdooPollingOptions { PollingEnabled = true }), new SchedulerRuntimeStatus(),
            NullLogger<OdooSchedulerService>.Instance, () => new SchedulerAuthorityCreation(authority, null));
        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeTrue();
        return scheduler;
    }

    private static async Task<IReadOnlyList<SchedulerCandidate>> AdminTruthAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT organization_id, id FROM connectors WHERE source_system = 'odoo' AND enabled ORDER BY organization_id, id", conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<SchedulerCandidate>();
        while (await r.ReadAsync()) rows.Add(new(r.GetGuid(0), r.GetGuid(1)));
        return rows;
    }

    private static async Task<long> LeaderLocksAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        return await ScalarAsync<long>(conn,
            "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 2 " +
            $"AND classid::bigint = {SchedulerDatabaseContract.LeaderLockNamespace} AND objid::bigint = {SchedulerDatabaseContract.OdooLeaderLockKey}");
    }

    private static async Task<long> RunRowsAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        return await ScalarAsync<long>(conn, "SELECT count(*) FROM odoo_sync_runs WHERE connector_id = @id", ("id", connectorId));
    }

    private static async Task<string> HealthAsync(Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        return await ScalarAsync<string>(conn,
            "SELECT health_status || '|' || consecutive_failures || '|' || coalesce(last_error, '') FROM connectors WHERE id = @id",
            ("id", connectorId));
    }

    private static async Task AdminAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>Two tenants: A (odoo enabled, odoo DISABLED, Business Central enabled) and B (odoo enabled).</summary>
    private static async Task SeedAsync()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using (var clean = new NpgsqlCommand(
            "DELETE FROM odoo_sync_runs WHERE connector_id = ANY(@ids); " +
            "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); " +
            "DELETE FROM connectors WHERE id = ANY(@ids)", conn))
        {
            clean.Parameters.AddWithValue("ids", Fixture);
            await clean.ExecuteNonQueryAsync();
        }

        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var o = new NpgsqlCommand(
                "INSERT INTO organizations (id, name, slug, region, plan_id) " +
                "SELECT @id, @name, @slug, 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1 ON CONFLICT (id) DO NOTHING", conn);
            o.Parameters.AddWithValue("id", Guid.Parse(org));
            o.Parameters.AddWithValue("name", $"SI-3 Org {org[^2..]}");
            o.Parameters.AddWithValue("slug", $"si3-{org[^2..]}");
            await o.ExecuteNonQueryAsync();
        }

        foreach (var (id, org, enabled) in new[] { (A1, OrgA, true), (A2, OrgA, false), (B1, OrgB, true) })
        {
            await using var odoo = new NpgsqlCommand(@"
                INSERT INTO connectors
                    (id, organization_id, connector_type, source_system, credential_ref, auth_method, transport_mode,
                     polling_interval_sec, event_type_definitions, ues_mapping, retry_policy, rate_limit_policy, version,
                     enabled, health_status, configuration, configuration_schema_version, configuration_revision,
                     verified_configuration_revision)
                VALUES (@id, @org, 'erp', 'odoo', @cref, 'api_key', 'polling', 300,
                     '[{""event_type"":""sale_order_cancelled"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_confirmed"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                     '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', @enabled, @health,
                     @configuration::jsonb, @schema, 5, 5)", conn);
            odoo.Parameters.AddWithValue("id", id);
            odoo.Parameters.AddWithValue("org", Guid.Parse(org));
            odoo.Parameters.AddWithValue("cref", $"vault:secret/orqentra/development/organizations/{org}/connectors/{id}");
            odoo.Parameters.AddWithValue("enabled", enabled);
            odoo.Parameters.AddWithValue("health", enabled ? "healthy" : "disabled");
            odoo.Parameters.AddWithValue("configuration",
                """{"url":"https://generic.example.com","database":"generic_db","username":"generic_user","api_mode":"auto"}""");
            odoo.Parameters.Add(new NpgsqlParameter("schema", NpgsqlDbType.Integer) { Value = OdooConfigurationProvider.CurrentSchemaVersion });
            await odoo.ExecuteNonQueryAsync();
        }

        await using var bc = new NpgsqlCommand(@"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref, auth_method, transport_mode,
                 polling_interval_sec, event_type_definitions, ues_mapping, retry_policy, rate_limit_policy, version, enabled)
            VALUES (@id, @org, 'erp', 'dynamics365_business_central', @cref, 'oauth2', 'polling', 300,
                 '[{""event_type"":""sales_order_upserted"",""default_category"":""commercial"",""default_subcategory"":""sales_order"",""default_severity"":""info""},{""event_type"":""inventory_ledger_entry_upserted"",""default_category"":""inventory"",""default_subcategory"":""item_ledger_entry"",""default_severity"":""info""}]'::jsonb,
                 '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, 'v2.0', true)", conn);
        bc.Parameters.AddWithValue("id", A3);
        bc.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        bc.Parameters.AddWithValue("cref", $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{A3}");
        await bc.ExecuteNonQueryAsync();
    }

    /// <summary>Wraps a REAL authority; runs <paramref name="beforeCandidate"/> before candidate N starts.</summary>
    private sealed class RaceAuthority(ISchedulerFleetAuthority inner, Func<int, Task> beforeCandidate) : ISchedulerFleetAuthority
    {
        public Task<SchedulerVerification> VerifyAsync(CancellationToken ct) => inner.VerifyAsync(ct);

        public async Task<ISchedulerLeadership?> TryAcquireLeadershipAsync(CancellationToken ct)
            => await inner.TryAcquireLeadershipAsync(ct) is { } lease ? new Lease(lease, beforeCandidate) : null;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class Lease(ISchedulerLeadership inner, Func<int, Task> beforeCandidate) : ISchedulerLeadership
        {
            private int _index;
            public Task<SchedulerVerification> VerifyAsync(CancellationToken ct) => inner.VerifyAsync(ct);
            public async Task<IReadOnlyList<SchedulerCandidate>> EnumerateOdooCandidatesAsync(CancellationToken ct)
            {
                // Put A1 first so the race hits it before anything else runs.
                var all = await inner.EnumerateOdooCandidatesAsync(ct);
                return all.OrderBy(c => c.ConnectorId == A1 ? 0 : 1).ToList();
            }
            public async Task EnsureLeadershipHeldAsync(CancellationToken ct)
            {
                await inner.EnsureLeadershipHeldAsync(ct);
                await beforeCandidate(_index++);
            }
            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>The production API over the disposable database as orqentra_api; only external seams are faked.</summary>
    private sealed class SchedulerLiveFactory : WebApplicationFactory<Program>
    {
        public LiveRlsFakeSecretStore Secrets { get; } = new();
        public SyncLiveClientFactory Clients { get; } = new();
        public SyncLiveIngestFactory Ingest { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Jwt:PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
            builder.UseSetting("Jwt:Issuer", ApiWebApplicationFactory.TestIssuer);
            builder.UseSetting("ConnectionStrings:Postgres", RlsHarnessEnvironment.ApiConnectionString!);
            builder.UseSetting("Connectors:IngestBaseUrl", ApiWebApplicationFactory.UnusedTestIngestBaseUrl);
            ApiWebApplicationFactory.UseTestIamServiceToken(builder);
            builder.UseSetting("Vault:EnvironmentSegment", "development");
            builder.UseSetting("Odoo:IngestUrl", "http://ingest.invalid");
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(Secrets);
                services.RemoveAll<IConnectorSecretCoordinationStore>();
                services.AddSingleton<IConnectorSecretCoordinationStore>(new UnreachableCoordinationStore());
                services.RemoveAll<IOdooApiClientFactory>();
                services.AddSingleton<IOdooApiClientFactory>(Clients);
                services.RemoveAll<IEventRepository>();
                services.AddSingleton<IEventRepository>(new OrqentraApi.Tests.Events.InMemoryEventRepository());
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(Ingest);
                foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService)
                             && (d.ImplementationType?.Name == "KafkaTelemetryWarmup"
                                 || d.ImplementationFactory is not null)).ToList())
                    services.Remove(d);
            });
            return base.CreateHost(builder);
        }
    }
}

[CollectionDefinition("SchedulerRuntimeRls", DisableParallelization = true)]
public sealed class SchedulerRuntimeRlsCollection;
