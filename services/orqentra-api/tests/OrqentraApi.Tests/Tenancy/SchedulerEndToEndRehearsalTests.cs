using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Scheduling;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// CONNECTOR SCHEDULER IDENTITY SI-4 — THE DISPOSABLE END-TO-END REHEARSAL.
///
/// Runs ONLY as the "API child" of the committed launcher (<c>scripts/run-api-local.ps1</c>), started by
/// <c>scripts/test-scheduler-e2e-harness.ps1</c> through the launcher's <c>-DotnetCommand</c> seam against a disposable
/// cluster built in the approved order (V042 → SI-1 bootstrap → V043 → grants → SI-2 provision). Everything the host is
/// configured with — <c>ConnectionStrings__Postgres</c> (orqentra_api), <c>ConnectionStrings__Scheduler</c> (only with
/// polling on, decrypted from the SI-2 store by the launcher), <c>Odoo__PollingEnabled</c>, the ingest and IAM addresses —
/// comes from the launcher's own environment. Nothing here builds a scheduler connection string.
///
/// The host is the PRODUCTION composition (<see cref="WebApplicationFactory{TEntryPoint}"/> over <c>Program</c>), its
/// registered <see cref="OdooSchedulerService"/> included. Only external boundaries are faked: Vault, the Odoo source,
/// the IAM token edge and the ingest transport. The deterministic tick seam is the registered instance itself: its
/// background loop is stopped through its own <c>StopAsync</c> right after startup verification, and the SAME instance
/// is driven through its public <c>InitializeAsync</c> / <c>TickAsync</c> — no timer, no sleep, no debug endpoint.
///
/// The H1b ownership read is observed through a PASS-THROUGH recorder over the production repository (every call is
/// delegated unchanged); it is also the deterministic race hook (disable / delete after enumeration).
/// </summary>
internal static class SchedulerE2E
{
    public const string AdminVar = "ORQENTRA_SI4_ADMIN_CONNSTRING";
    public const string MarkerVar = "ORQENTRA_SI4_RUN_MARKER";
    public const string PostgresVar = "ConnectionStrings__Postgres";
    public const string SchedulerVar = "ConnectionStrings__Scheduler";
    public const string PollingVar = "Odoo__PollingEnabled";

    /// <summary>The real development cluster's ports. A rehearsal target on either is refused outright.</summary>
    private static readonly int[] RealDevelopmentPorts = [5432, 5433];

    public const string OrgA = "5c4e4000-0000-4000-8000-0000000000a1";
    public const string OrgB = "5c4e4000-0000-4000-8000-0000000000b2";
    public static readonly Guid A1 = Guid.Parse("5c4e4c00-0000-4000-8000-0000000000a1");   // odoo, enabled
    public static readonly Guid A2 = Guid.Parse("5c4e4c00-0000-4000-8000-0000000000a2");   // odoo, DISABLED
    public static readonly Guid A3 = Guid.Parse("5c4e4c00-0000-4000-8000-0000000000a3");   // business central, enabled
    public static readonly Guid B1 = Guid.Parse("5c4e4c00-0000-4000-8000-0000000000b1");   // odoo, enabled
    public static readonly Guid B2 = Guid.Parse("5c4e4c00-0000-4000-8000-0000000000b2");   // odoo, DISABLED
    public static readonly Guid[] Fleet = [A1, A2, A3, B1, B2, Guid.Empty];

    /// <summary>Each Odoo fixture's own source: a distinct host, database and record set per tenant.</summary>
    public static readonly IReadOnlyDictionary<Guid, (string Org, string Url, string Db, int[] Records)> Sources =
        new Dictionary<Guid, (string, string, string, int[])>
        {
            [A1] = (OrgA, "https://tenant-a-one.example.com", "tenant_a_db", [1101, 1102]),
            [A2] = (OrgA, "https://tenant-a-two.example.com", "tenant_a_db", [1201]),
            [B1] = (OrgB, "https://tenant-b-one.example.com", "tenant_b_db", [2201]),
            [B2] = (OrgB, "https://tenant-b-two.example.com", "tenant_b_db", [2301]),
        };

    public static string Name(Guid id) =>
        id == A1 ? "A1" : id == A2 ? "A2" : id == A3 ? "A3" : id == B1 ? "B1" : id == B2 ? "B2" : id.ToString("D");

    public static string OrgName(string org) => org == OrgA ? "A" : org == OrgB ? "B" : org;

    public static string Admin => Environment.GetEnvironmentVariable(AdminVar)!;
    public static string Api => Environment.GetEnvironmentVariable(PostgresVar)!;
    public static string? Scheduler => Environment.GetEnvironmentVariable(SchedulerVar);

    /// <summary>
    /// Null when this process is the launcher's child for the requested polling mode against a disposable target;
    /// otherwise why the rehearsal is skipped. Never echoes a value.
    /// </summary>
    public static string? SkipReason(bool pollingOn)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MarkerVar)))
            return $"{MarkerVar} is not set — the SI-4 rehearsal runs only under scripts/test-scheduler-e2e-harness.ps1.";
        var admin = Parse(Environment.GetEnvironmentVariable(AdminVar));
        var api = Parse(Environment.GetEnvironmentVariable(PostgresVar));
        if (admin is null || api is null) return "The SI-4 admin / API connection is not configured.";
        if (Refused(api) is { } apiRefusal) return apiRefusal;
        if (Refused(admin) is { } adminRefusal) return adminRefusal;
        if (api.Username != "orqentra_api") return "The launcher did not configure the orqentra_api runtime identity.";
        if (!SameTarget(admin, api)) return "The SI-4 admin connection is not the launcher's database.";

        var polling = Environment.GetEnvironmentVariable(PollingVar);
        var scheduler = Environment.GetEnvironmentVariable(SchedulerVar);
        if (!pollingOn)
        {
            if (polling != "false") return "Not the polling-off phase.";
            if (!string.IsNullOrEmpty(scheduler)) return "Polling is off, yet a scheduler connection reached the child.";
            return null;
        }

        if (polling != "true") return "Not the polling-on phase.";
        var sched = Parse(scheduler);
        if (sched is null) return "Polling is on but the launcher injected no scheduler connection.";
        if (Refused(sched) is { } schedRefusal) return schedRefusal;
        if (sched.Username != SchedulerDatabaseContract.Role) return "The injected scheduler connection is not orqentra_scheduler.";
        if (!SameTarget(sched, api)) return "The injected scheduler connection does not target the launcher's database.";
        return null;
    }

    private static NpgsqlConnectionStringBuilder? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return new NpgsqlConnectionStringBuilder(value); } catch { return null; }
    }

    private static string? Refused(NpgsqlConnectionStringBuilder b)
    {
        if (b.Host is not ("127.0.0.1" or "localhost")) return "SI-4 refuses a non-loopback database host.";
        if (RealDevelopmentPorts.Contains(b.Port)) return "SI-4 refuses the real development PostgreSQL port.";
        return null;
    }

    private static bool SameTarget(NpgsqlConnectionStringBuilder x, NpgsqlConnectionStringBuilder y) =>
        x.Host == y.Host && x.Port == y.Port && x.Database == y.Database;

    /// <summary>
    /// The HARD GUARD, at run time: the target database must carry this run's disposable marker (set by the harness
    /// with COMMENT ON DATABASE). A real development database never does, so a misrouted run fails here, before any
    /// fixture is written.
    /// </summary>
    public static async Task AssertDisposableAsync()
    {
        await using var conn = new NpgsqlConnection(Admin);
        await conn.OpenAsync();
        var marker = await ScalarAsync<string?>(conn,
            "SELECT shobj_description(oid, 'pg_database') FROM pg_database WHERE datname = current_database()");
        if (marker is null || marker != Environment.GetEnvironmentVariable(MarkerVar))
            throw new InvalidOperationException("SI-4 refuses this database: it does not carry this run's disposable marker.");
    }

    /// <summary>
    /// The JWT verification material of THIS test process. The launcher was handed placeholder public-key values (its
    /// own key tool is never consulted); the in-process key pair replaces them before any host is built.
    /// </summary>
    public static void UseTestIssuerKeys()
    {
        Environment.SetEnvironmentVariable("Jwt__PublicKey", ApiWebApplicationFactory.TestPublicKeyPem);
        Environment.SetEnvironmentVariable("Jwt__Issuer", ApiWebApplicationFactory.TestIssuer);
    }

    // ── Hosts ─────────────────────────────────────────────────────────────────────────────

    public static async Task<(E2EHost Host, OdooSchedulerService Scheduler)> StartAsync(E2EBoundaries boundaries)
    {
        UseTestIssuerKeys();
        var host = new E2EHost(boundaries);
        _ = host.Services; // starts the production host, its OdooSchedulerService included
        var scheduler = host.Services.GetServices<IHostedService>().OfType<OdooSchedulerService>().Single();
        var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();
        // The registered instance's own verdict: verified (its loop is now waiting out the startup delay), or its
        // ExecuteAsync has returned (polling off -> Disabled; an unusable identity -> Refused). Never the initial value.
        await WaitForAsync(() => status.State == SchedulerRuntimeState.Verified || scheduler.ExecuteTask is { IsCompleted: true });
        return (host, scheduler);
    }

    /// <summary>
    /// THE DETERMINISTIC TICK SEAM. The registered instance verified its identity at startup and is now waiting out its
    /// startup delay; its own StopAsync ends that loop (and disposes its authority) before any timer tick, and its own
    /// InitializeAsync rebuilds the authority from the same configuration. From here on only the test ticks it.
    /// </summary>
    public static async Task<OdooSchedulerService> TakeTickControlAsync(E2EHost host, OdooSchedulerService scheduler)
    {
        host.Services.GetRequiredService<SchedulerRuntimeStatus>().State.Should().Be(SchedulerRuntimeState.Verified);
        await scheduler.StopAsync(CancellationToken.None);
        (await RunRowsAsync()).Should().BeEmpty("the background loop was stopped before it could tick");
        (await scheduler.InitializeAsync(CancellationToken.None)).Should().BeTrue("the same instance re-verifies its identity");
        return scheduler;
    }

    public static async Task WaitForAsync(Func<bool> condition)
    {
        // Host startup is asynchronous (BackgroundService): bounded and condition-driven, never a fixed sleep.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            deadline.Token.ThrowIfCancellationRequested();
            await Task.Delay(25, deadline.Token);
        }
    }

    // ── HTTP helpers ──────────────────────────────────────────────────────────────────────

    public static async Task<(HttpStatusCode Status, Dictionary<string, string> Checks)> ReadinessAsync(WebApplicationFactory<Program> host)
    {
        var response = await host.CreateClient().GetAsync("/health/ready");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement.TryGetProperty("data", out var data) ? data : doc.RootElement;
        return (response.StatusCode, root.GetProperty("checks").EnumerateArray().ToDictionary(
            c => c.GetProperty("name").GetString()!,
            c => c.GetProperty("status").GetString() == "healthy"
                ? "healthy"
                : "unhealthy:" + (c.TryGetProperty("reason", out var r) ? r.GetString() : "")));
    }

    public static async Task<List<string?>> CapabilitiesAsync(HttpClient client, Guid id)
    {
        var response = await client.GetAsync($"/v1/connectors/{id}/capabilities");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()).ToList();
    }

    // ── Database observation (owner connection: fixtures and observation only) ─────────────

    public static async Task AdminAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = new NpgsqlConnection(Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync();
    }

    public static async Task<T> AdminScalarAsync<T>(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = new NpgsqlConnection(Admin);
        await conn.OpenAsync();
        return await ScalarAsync<T>(conn, sql, args);
    }

    public static async Task<T> ScalarAsync<T>(NpgsqlConnection conn, string sql, params (string Name, object Value)[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        var value = await cmd.ExecuteScalarAsync();
        return value is DBNull or null ? default! : (T)value;
    }

    /// <summary>Every fixture run row as "connector|trigger|status", oldest first.</summary>
    public static async Task<List<string>> RunRowsAsync()
    {
        await using var conn = new NpgsqlConnection(Admin);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT connector_id, trigger, status FROM odoo_sync_runs WHERE connector_id = ANY(@ids) ORDER BY started_at, sync_run_id", conn);
        cmd.Parameters.AddWithValue("ids", Fleet);
        var rows = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) rows.Add($"{Name(r.GetGuid(0))}|{r.GetString(1)}|{r.GetString(2)}");
        return rows;
    }

    public static async Task<string> HealthAsync(Guid id) => await AdminScalarAsync<string>(
        "SELECT health_status || '|' || consecutive_failures || '|' || coalesce(last_error, '') FROM connectors WHERE id = @id", ("id", id));

    public static Task<long> LeaderLocksAsync() => AdminScalarAsync<long>(
        "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 2 " +
        $"AND classid::bigint = {SchedulerDatabaseContract.LeaderLockNamespace} AND objid::bigint = {SchedulerDatabaseContract.OdooLeaderLockKey}");

    public static Task<long> SchedulerSessionsAsync() =>
        AdminScalarAsync<long>("SELECT count(*) FROM pg_stat_activity WHERE usename = 'orqentra_scheduler'");

    /// <summary>A session that named itself the scheduler but is NOT orqentra_scheduler — a fallback identity.</summary>
    public static Task<long> FallbackSchedulerSessionsAsync() => AdminScalarAsync<long>(
        "SELECT count(*) FROM pg_stat_activity WHERE application_name = 'orqentra-scheduler' AND usename <> 'orqentra_scheduler'");

    /// <summary>What the scheduler identity is doing RIGHT NOW, observed from outside (owner connection).</summary>
    public static SchedulerSnapshot Snapshot(string label)
    {
        using var conn = new NpgsqlConnection(Admin);
        conn.Open();
        using var cmd = new NpgsqlCommand(
            "SELECT (SELECT coalesce(string_agg(pid::text, ',' ORDER BY pid), '') FROM pg_stat_activity WHERE usename = 'orqentra_scheduler'), " +
            "       (SELECT coalesce(string_agg(state || '#' || left(query, 60), ';' ORDER BY pid), '') FROM pg_stat_activity WHERE usename = 'orqentra_scheduler'), " +
            "       (SELECT coalesce(string_agg(pid::text, ',' ORDER BY pid), '') FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 2 " +
            $"         AND classid::bigint = {SchedulerDatabaseContract.LeaderLockNamespace} AND objid::bigint = {SchedulerDatabaseContract.OdooLeaderLockKey})", conn);
        using var r = cmd.ExecuteReader();
        r.Read();
        return new SchedulerSnapshot(label, r.GetString(0), r.GetString(1), r.GetString(2));
    }

    // ── The fixture fleet ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Two tenants. A: odoo A1 enabled, odoo A2 DISABLED, Business Central A3 enabled. B: odoo B1 enabled, odoo B2
    /// DISABLED. THE FIXTURE IS THE WHOLE FLEET: every connector already in the disposable database — including the V018
    /// local-development seed connector the repository baseline creates — is removed first, with every row of every table
    /// that carries a connector_id, strictly. Only ever after the disposable marker check.
    /// </summary>
    public static async Task SeedAsync()
    {
        await AssertDisposableAsync();
        await using var conn = new NpgsqlConnection(Admin);
        await conn.OpenAsync();

        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.columns WHERE table_schema = 'public' AND column_name = 'connector_id' " +
            "AND table_name <> 'connectors' ORDER BY table_name", conn))
        await using (var r = await list.ExecuteReaderAsync())
            while (await r.ReadAsync()) tables.Add(r.GetString(0));

        // Children first, in whatever order their foreign keys require.
        for (var pass = 0; pass < tables.Count + 1; pass++)
        {
            foreach (var t in tables)
            {
                try
                {
                    await using var del = new NpgsqlCommand(
                        $"DELETE FROM public.\"{t}\" WHERE connector_id = ANY(@ids) OR connector_id IN (SELECT id FROM connectors)", conn);
                    del.Parameters.AddWithValue("ids", Fleet);
                    await del.ExecuteNonQueryAsync();
                }
                catch (PostgresException) { /* a dependent row remains; the next pass removes it */ }
            }
        }
        foreach (var t in tables)
        {
            await using var left = new NpgsqlCommand(
                $"SELECT count(*) FROM public.\"{t}\" WHERE connector_id = ANY(@ids) OR connector_id IN (SELECT id FROM connectors)", conn);
            left.Parameters.AddWithValue("ids", Fleet);
            ((long)(await left.ExecuteScalarAsync())!).Should().Be(0, $"fixture rows in {t} were removed");
        }
        await using (var del = new NpgsqlCommand("DELETE FROM connectors", conn))
            await del.ExecuteNonQueryAsync();

        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var o = new NpgsqlCommand(
                "INSERT INTO organizations (id, name, slug, region, plan_id) " +
                "SELECT @id, @name, @slug, 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1 ON CONFLICT (id) DO NOTHING", conn);
            o.Parameters.AddWithValue("id", Guid.Parse(org));
            o.Parameters.AddWithValue("name", $"SI-4 Org {OrgName(org)}");
            o.Parameters.AddWithValue("slug", $"si4-org-{OrgName(org).ToLowerInvariant()}");
            await o.ExecuteNonQueryAsync();
        }

        foreach (var (id, enabled) in new[] { (A1, true), (A2, false), (B1, true), (B2, false) })
            await InsertOdooAsync(conn, id, enabled);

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

    public static async Task InsertOdooAsync(NpgsqlConnection conn, Guid id, bool enabled, string? org = null)
    {
        var source = Sources.TryGetValue(id, out var s) ? s : (Org: org!, Url: "https://tenant-x.example.com", Db: "tenant_x_db", Records: Array.Empty<int>());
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
        odoo.Parameters.AddWithValue("org", Guid.Parse(source.Org));
        odoo.Parameters.AddWithValue("cref", $"vault:secret/orqentra/development/organizations/{source.Org}/connectors/{id}");
        odoo.Parameters.AddWithValue("enabled", enabled);
        odoo.Parameters.AddWithValue("health", enabled ? "healthy" : "disabled");
        odoo.Parameters.AddWithValue("configuration", JsonSerializer.Serialize(new
        {
            url = source.Url, database = source.Db, username = $"{source.Db}_user", api_mode = "auto",
        }));
        odoo.Parameters.Add(new NpgsqlParameter("schema", NpgsqlDbType.Integer) { Value = OdooConfigurationProvider.CurrentSchemaVersion });
        await odoo.ExecuteNonQueryAsync();
    }

    public static async Task DeleteConnectorAsync(Guid id)
    {
        // The established fixture path for a vanished connector (SI-3 DeleteAfterEnumeration).
        await AdminAsync(
            "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = @id; DELETE FROM connectors WHERE id = @id",
            ("id", id));
    }

    /// <summary>A scope's view of the scheduler-only types. Request code must resolve none of them.</summary>
    public static readonly Type[] SchedulerAuthorityTypes =
    [
        typeof(ISchedulerFleetAuthority), typeof(PostgresSchedulerFleetAuthority), typeof(ISchedulerLeadership),
        typeof(SchedulerAuthorityCreation), typeof(Func<SchedulerAuthorityCreation>),
    ];
}

public sealed record SchedulerSnapshot(string Label, string SchedulerPids, string SchedulerStates, string LockHolders)
{
    /// <summary>
    /// The leader's connection is idle, holds the lock, and its last statement was the leadership check — i.e. it is not
    /// what is serving the tenant work happening at this moment.
    /// </summary>
    public bool LeaderIdleHoldingLock =>
        SchedulerPids.Length > 0 && !SchedulerPids.Contains(',') && LockHolders == SchedulerPids
        && SchedulerStates.StartsWith("idle#SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_locks", StringComparison.Ordinal);
}

public sealed record IngestPost(string Org, Guid Connector, string RecordId, bool Authenticated, bool Fenced);

/// <summary>
/// The EXTERNAL boundaries of one rehearsal replica — counted, ordered and hookable. Vault, the Odoo source, the IAM
/// token edge, the ingest transport, and a pass-through view of the H1b ownership read.
/// </summary>
internal sealed class E2EBoundaries
{
    private readonly object _gate = new();
    private readonly List<string> _events = [];
    private readonly List<SchedulerSnapshot> _snapshots = [];
    private readonly List<IngestPost> _posts = [];

    public E2EBoundaries(string replica) => Replica = replica;

    public string Replica { get; }

    /// <summary>Runs before the REAL ownership read of (organization, connector). The race hook.</summary>
    public Func<string, Guid, Task>? BeforeOwnership { get; set; }

    /// <summary>Runs at the first source fetch of a connector's sync, after Vault and authentication.</summary>
    public Func<Guid, Task>? BeforeSourceFetch { get; set; }

    /// <summary>Connectors whose source refuses authentication (a source-boundary failure).</summary>
    public HashSet<Guid> FailSourceAuth { get; } = [];

    /// <summary>When set, every Vault / source / dispatch contact records a scheduler snapshot.</summary>
    public bool ObserveScheduler { get; set; }

    public TestIngestServiceTokens Tokens { get; } = new();

    public List<ServiceDescriptor> Descriptors { get; } = [];

    public IReadOnlyList<string> Events { get { lock (_gate) return _events.ToList(); } }
    public IReadOnlyList<SchedulerSnapshot> Snapshots { get { lock (_gate) return _snapshots.ToList(); } }
    public IReadOnlyList<IngestPost> Posts { get { lock (_gate) return _posts.ToList(); } }

    public IEnumerable<string> EventsFor(Guid connector) =>
        Events.Where(e => e.Split('|').Contains(SchedulerE2E.Name(connector)));

    public int Count(string prefix, Guid connector) =>
        Events.Count(e => e.StartsWith(prefix + "|", StringComparison.Ordinal) && e.Split('|').Contains(SchedulerE2E.Name(connector)));

    public void Record(string e) { lock (_gate) _events.Add(e); }

    public void SideEffect(string label)
    {
        Record(label);
        if (ObserveScheduler)
        {
            var snap = SchedulerE2E.Snapshot(label);
            lock (_gate) _snapshots.Add(snap);
        }
    }

    public void Post(IngestPost post)
    {
        lock (_gate) _posts.Add(post);
        SideEffect($"dispatch|{SchedulerE2E.OrgName(post.Org)}|{SchedulerE2E.Name(post.Connector)}|{post.RecordId}");
    }

    public void OnOwnershipRead(string org, Guid connector)
    {
        Record($"own|{SchedulerE2E.OrgName(org)}|{SchedulerE2E.Name(connector)}");
        if (BeforeOwnership is { } hook) hook(org, connector).GetAwaiter().GetResult();
    }

}

/// <summary>The production API host, configured ONLY by the launcher's environment; external seams faked.</summary>
internal sealed class E2EHost(E2EBoundaries boundaries) : WebApplicationFactory<Program>
{
    public E2EBoundaries Boundaries { get; } = boundaries;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Neither of these is a scheduler, database, polling or ingest setting; both are absent from the launcher's
        // contract and mirror the SI-3 live host.
        builder.UseSetting("Vault:EnvironmentSegment", "development");
        builder.UseSetting("Odoo:IngestUrl", "http://ingest.invalid");
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISecretStore>();
            services.AddSingleton<ISecretStore>(new E2ESecretStore(Boundaries));
            services.RemoveAll<IConnectorSecretCoordinationStore>();
            services.AddSingleton<IConnectorSecretCoordinationStore>(new UnreachableCoordinationStore());
            services.RemoveAll<IOdooApiClientFactory>();
            services.AddSingleton<IOdooApiClientFactory>(new E2EOdooSources(Boundaries));
            services.RemoveAll<IEventRepository>();
            services.AddSingleton<IEventRepository>(new OrqentraApi.Tests.Events.InMemoryEventRepository());
            services.RemoveAll<IHttpClientFactory>();
            services.AddSingleton<IHttpClientFactory>(new E2ETransport(Boundaries));
            services.RemoveAll<IIngestServiceTokenProvider>();
            services.AddSingleton<IIngestServiceTokenProvider>(Boundaries.Tokens);

            // The H1b ownership read, observed: the SAME scoped production repository, every call delegated.
            services.RemoveAll<IConnectorConfigurationRepository>();
            services.AddScoped<IConnectorConfigurationRepository>(sp =>
                OwnershipRecorder.Wrap(sp.GetRequiredService<PostgresConnectorRepository>(), Boundaries));

            // The Kafka admin warm-up would dial a broker; the rehearsal contacts no Kafka at all. The scheduler's own
            // hosted service (an implementation factory) is KEPT: it is the production composition under test.
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService)
                         && d.ImplementationType?.Name == "KafkaTelemetryWarmup").ToList())
                services.Remove(d);

            Boundaries.Descriptors.AddRange(services);
        });
        return base.CreateHost(builder);
    }
}

/// <summary>A pass-through proxy over the production configuration repository that records each ownership read.</summary>
public class OwnershipRecorder : DispatchProxy
{
    private IConnectorConfigurationRepository _inner = null!;
    private E2EBoundaries _boundaries = null!;

    internal static IConnectorConfigurationRepository Wrap(IConnectorConfigurationRepository inner, E2EBoundaries boundaries)
    {
        var proxy = Create<IConnectorConfigurationRepository, OwnershipRecorder>();
        var recorder = (OwnershipRecorder)(object)proxy;
        recorder._inner = inner;
        recorder._boundaries = boundaries;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IConnectorConfigurationRepository.GetOwnershipRowAsync))
            _boundaries.OnOwnershipRead((string)args![0]!, (Guid)args[1]!);
        try { return method.Invoke(_inner, args); }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }
}

/// <summary>The Vault seam: answers for any canonical reference, records which connector asked.</summary>
internal sealed class E2ESecretStore(E2EBoundaries b) : ISecretStore
{
    public Task<bool> HasSecretAsync(CredentialReference reference, string secretName, CancellationToken ct = default)
    {
        b.SideEffect($"vault.has|{SchedulerE2E.OrgName(reference.OrganizationId.ToString("D"))}|{SchedulerE2E.Name(reference.ConnectorId)}");
        return Task.FromResult(true);
    }

    public Task<string?> GetSecretAsync(CredentialReference reference, string secretName, CancellationToken ct = default)
    {
        b.Record($"vault.get|{SchedulerE2E.OrgName(reference.OrganizationId.ToString("D"))}|{SchedulerE2E.Name(reference.ConnectorId)}");
        return Task.FromResult<string?>("si4-fixture-key-" + SchedulerE2E.Name(reference.ConnectorId));
    }

    public Task StoreSecretAsync(CredentialReference reference, string secretName, string secretValue, CancellationToken ct = default)
        => throw new InvalidOperationException("The SI-4 rehearsal never writes a secret.");

    public Task ApplySecretChangesAsync(CredentialReference reference, IReadOnlyList<SecretFieldChange> changes, CancellationToken ct = default)
        => throw new InvalidOperationException("The SI-4 rehearsal never writes a secret.");

    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference reference, CancellationToken ct = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal) { "api_key" });
}

/// <summary>
/// The Odoo seam: one deterministic HTTP-shaped source per fixture connector, chosen by the connector's OWN configured
/// URL. Each source knows its tenant's database and key; a request carrying another tenant's is recorded as crossover.
/// </summary>
internal sealed class E2EOdooSources(E2EBoundaries b) : IOdooApiClientFactory
{
    private readonly ConcurrentDictionary<Guid, StatefulOdooSource> _sources = new();

    public IOdooApiClient Create(string baseUrl, string apiMode)
    {
        var match = SchedulerE2E.Sources.Where(kv => kv.Value.Url == baseUrl).Select(kv => (Guid?)kv.Key).SingleOrDefault();
        if (match is not { } connector)
        {
            b.Record("source.unknown");
            throw new InvalidOperationException("SI-4: no fixture source answers at this address.");
        }
        b.Record($"source.create|{SchedulerE2E.OrgName(SchedulerE2E.Sources[connector].Org)}|{SchedulerE2E.Name(connector)}");
        var source = _sources.GetOrAdd(connector, id =>
        {
            var s = new StatefulOdooSource();
            foreach (var record in SchedulerE2E.Sources[id].Records)
                s.Put("sale.order", record, StatefulOdooSource.Utc("2026-09-01 10:00:00").AddMinutes(record % 100));
            return s;
        });
        return new TenantOdooClient(connector, source, b);
    }

    private sealed class TenantOdooClient(Guid connector, StatefulOdooSource source, E2EBoundaries b) : IOdooApiClient
    {
        private int _fetches;
        private string Tag => $"{SchedulerE2E.OrgName(SchedulerE2E.Sources[connector].Org)}|{SchedulerE2E.Name(connector)}";

        public string ApiMode => source.ApiMode;

        private void Expect(string db, string apiKey)
        {
            if (db != SchedulerE2E.Sources[connector].Db || apiKey != "si4-fixture-key-" + SchedulerE2E.Name(connector))
                b.Record($"crossover|{Tag}");
        }

        public Task<OdooAuthResult> AuthenticateAsync(string db, string username, string apiKey, CancellationToken ct = default)
        {
            b.SideEffect($"source.auth|{Tag}");
            Expect(db, apiKey);
            return b.FailSourceAuth.Contains(connector)
                ? Task.FromResult(new OdooAuthResult(false, 0, null, "fixture: authentication refused"))
                : source.AuthenticateAsync(db, username, apiKey, ct);
        }

        public async Task<OdooFetchRecordsResult> FetchRecordsAsync(string db, int uid, string apiKey, string model,
            IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields, int limit, string order, CancellationToken ct = default)
        {
            Expect(db, apiKey);
            if (Interlocked.Increment(ref _fetches) == 1)
            {
                b.SideEffect($"source.fetch|{Tag}");
                if (b.BeforeSourceFetch is { } hook) await hook(connector);
            }
            return await source.FetchRecordsAsync(db, uid, apiKey, model, domain, fields, limit, order, ct);
        }

        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default)
            => source.GetAvailableFieldsAsync(db, uid, apiKey, model, ct);

        public Task<OdooFetchResult> FetchSaleOrdersAsync(string db, int uid, string apiKey, IReadOnlyList<string> fields, int limit = 20, CancellationToken ct = default)
            => source.FetchSaleOrdersAsync(db, uid, apiKey, fields, limit, ct);

        public Task<ModelDiscoveryInfo> DiscoverModelAsync(string db, int uid, string apiKey, string model, CancellationToken ct = default)
            => source.DiscoverModelAsync(db, uid, apiKey, model, ct);

        public Task<OdooContextInfo> GetContextInfoAsync(string db, int uid, string apiKey, CancellationToken ct = default)
            => source.GetContextInfoAsync(db, uid, apiKey, ct);
    }
}

/// <summary>
/// The outbound HTTP seam of the host: ingest POSTs are recorded (organization, connector, record, bearer, fence) and
/// accepted; readiness's Vault seal-status and ClickHouse probes are answered healthy; anything else is refused and
/// recorded. No socket is ever opened.
/// </summary>
internal sealed class E2ETransport(E2EBoundaries b) : IHttpClientFactory
{
    private readonly Handler _handler = new(b);

    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

    private sealed class Handler(E2EBoundaries b) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/v1/events", StringComparison.Ordinal))
            {
                using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                b.Post(new IngestPost(
                    root.GetProperty("organization_id").GetString()!,
                    Guid.Parse(root.GetProperty("connector_id").GetString()!),
                    root.GetProperty("payload").GetProperty("_source_record_id").GetString()!,
                    request.Headers.Authorization is { Scheme: "Bearer" } auth && auth.Parameter == TestIngestServiceTokens.Token,
                    request.Headers.Contains(OrqentraApi.Connectors.Framework.Dispatch.ConnectorRawEventDispatcher.EventTypeFenceHeader)));
                return new HttpResponseMessage(HttpStatusCode.Accepted);
            }
            if (path.EndsWith("/v1/sys/seal-status", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"initialized\":true,\"sealed\":false,\"t\":1,\"n\":1}", Encoding.UTF8, "application/json"),
                };
            if (request.Method == HttpMethod.Post && request.Headers.Contains("X-ClickHouse-User"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("1\n") };

            b.Record("http.unexpected");
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }
    }
}

public sealed class RequiresSchedulerE2EPollingOnFactAttribute : FactAttribute
{
    public RequiresSchedulerE2EPollingOnFactAttribute()
    {
        if (SchedulerE2E.SkipReason(pollingOn: true) is { } reason) Skip = reason;
    }
}

public sealed class RequiresSchedulerE2EPollingOffFactAttribute : FactAttribute
{
    public RequiresSchedulerE2EPollingOffFactAttribute()
    {
        if (SchedulerE2E.SkipReason(pollingOn: false) is { } reason) Skip = reason;
    }
}

[CollectionDefinition("SchedulerEndToEnd", DisableParallelization = true)]
public sealed class SchedulerEndToEndCollection;

// ════════════════════════════════════════════════════════════════════════════════════════════════
// POLLING OFF — the control. The launcher ran with the committed default (and a CORRUPT scheduler store).
// ════════════════════════════════════════════════════════════════════════════════════════════════

[Collection("SchedulerEndToEnd")]
public sealed class SchedulerEndToEndPollingOffTests
{
    [RequiresSchedulerE2EPollingOffFact]
    public async Task PollingOff_TouchesNoSchedulerAuthority_AndManualApiServes()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("off");
        var (host, scheduler) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;

        var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();
        status.State.Should().Be(SchedulerRuntimeState.Disabled, "polling is off: nothing about the scheduler identity is built");
        status.Reason.Should().BeNull();

        var (code, checks) = await SchedulerE2E.ReadinessAsync(host);
        code.Should().Be(HttpStatusCode.OK, "the API is ready without any scheduler identity");
        checks.Should().NotContainKey("scheduler_database_verified");
        checks["postgres"].Should().Be("healthy");

        // Even an explicit tick of the registered instance does nothing.
        var tick = await scheduler.TickAsync(CancellationToken.None);
        tick.Outcome.Should().Be(SchedulerTickOutcome.NotRunning);
        tick.Candidates.Should().BeEmpty("no enumeration");
        boundaries.Events.Should().BeEmpty("no candidate reached H1b, Vault, the source or dispatch");

        (await SchedulerE2E.SchedulerSessionsAsync()).Should().Be(0, "no orqentra_scheduler session ever opened");
        (await SchedulerE2E.LeaderLocksAsync()).Should().Be(0, "no leader lock was attempted");
        (await SchedulerE2E.RunRowsAsync()).Should().BeEmpty("no scheduled run");

        var a = host.CreateClientForOrg(SchedulerE2E.OrgA);
        (await SchedulerE2E.CapabilitiesAsync(a, SchedulerE2E.A1)).Should().NotContain("polling");
        (await SchedulerE2E.CapabilitiesAsync(a, SchedulerE2E.A3)).Should().NotContain("polling");

        // Manual behavior is fully available, end to end.
        (await a.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await a.PostAsync($"/v1/connectors/{SchedulerE2E.A1}/sync", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SchedulerE2E.RunRowsAsync()).Should().Equal("A1|manual|success");
        boundaries.Posts.Select(p => (p.Org, p.Connector, p.RecordId)).Should().BeEquivalentTo(
            [(SchedulerE2E.OrgA, SchedulerE2E.A1, "1101"), (SchedulerE2E.OrgA, SchedulerE2E.A1, "1102")]);

        (await SchedulerE2E.SchedulerSessionsAsync()).Should().Be(0, "still no scheduler session after manual traffic");
    }
}

// ════════════════════════════════════════════════════════════════════════════════════════════════
// POLLING ON — the launcher verified and injected the SI-2 credential; Polling came only from its override.
// ════════════════════════════════════════════════════════════════════════════════════════════════

[Collection("SchedulerEndToEnd")]
public sealed class SchedulerEndToEndPollingOnTests
{
    private static readonly Guid A1 = SchedulerE2E.A1, A2 = SchedulerE2E.A2, A3 = SchedulerE2E.A3, B1 = SchedulerE2E.B1, B2 = SchedulerE2E.B2;
    private const string OrgA = SchedulerE2E.OrgA, OrgB = SchedulerE2E.OrgB;

    // ── Startup, identity, readiness, capability ──────────────────────────────────────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task Startup_ThroughTheLauncher_IsSchedulerVerified_Ready_AndPollingIsTruthful()
    {
        // The checked-in defaults are untouched: Polling is true ONLY through the launcher's override.
        foreach (var file in new[] { "appsettings.json", "appsettings.Development.json" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi", file)));
            doc.RootElement.GetProperty("Odoo").GetProperty("PollingEnabled").GetBoolean().Should().BeFalse(file);
        }
        Environment.GetEnvironmentVariable(SchedulerE2E.PollingVar).Should().Be("true");

        await SchedulerE2E.SeedAsync();
        var (host, _) = await SchedulerE2E.StartAsync(new E2EBoundaries("one"));
        using var __ = host;

        var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();
        status.State.Should().Be(SchedulerRuntimeState.Verified, status.Reason);

        var (code, checks) = await SchedulerE2E.ReadinessAsync(host);
        checks["scheduler_database_verified"].Should().Be("healthy");
        checks.Values.Should().OnlyContain(v => v == "healthy");
        code.Should().Be(HttpStatusCode.OK, "a verified Polling=true API is ready");

        (await SchedulerE2E.CapabilitiesAsync(host.CreateClientForOrg(OrgA), A1)).Should().Contain("polling");
        (await SchedulerE2E.CapabilitiesAsync(host.CreateClientForOrg(OrgB), B1)).Should().Contain("polling");
        (await SchedulerE2E.CapabilitiesAsync(host.CreateClientForOrg(OrgA), A3)).Should().NotContain("polling", "Business Central has no scheduler");

        // The injected credential is a DIRECT SCRAM login of orqentra_scheduler; the API identity is unchanged.
        var observer = new NpgsqlConnectionStringBuilder(SchedulerE2E.Scheduler) { Pooling = false, ApplicationName = "si4-observer" };
        await using (var sched = new NpgsqlConnection(observer.ConnectionString))
        {
            await sched.OpenAsync();
            (await SchedulerE2E.ScalarAsync<string>(sched, "SELECT system_user")).Should().Be("scram-sha-256:orqentra_scheduler");
            (await SchedulerE2E.ScalarAsync<string>(sched, "SELECT session_user::text || '|' || current_user::text"))
                .Should().Be("orqentra_scheduler|orqentra_scheduler");
        }
        await using (var api = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(SchedulerE2E.Api) { Pooling = false }.ConnectionString))
        {
            await api.OpenAsync();
            (await SchedulerE2E.ScalarAsync<string>(api, "SELECT current_user::text")).Should().Be("orqentra_api");
            (await SchedulerE2E.ScalarAsync<long>(api, "SELECT count(*) FROM connectors")).Should().Be(0, "the API identity still has no fleet view");
        }
    }

    [RequiresSchedulerE2EPollingOnFact]
    public async Task TheRequestGraph_CannotReachTheSchedulerAuthority()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        var (host, _) = await SchedulerE2E.StartAsync(boundaries);
        using var __ = host;

        using (var scope = host.Services.CreateScope())
        {
            foreach (var t in SchedulerE2E.SchedulerAuthorityTypes)
                scope.ServiceProvider.GetService(t).Should().BeNull($"{t.Name} is never resolvable from a request scope");
            if (scope.ServiceProvider.GetService<NpgsqlDataSource>() is { } ds)
                new NpgsqlConnectionStringBuilder(ds.ConnectionString).Username.Should().NotBe(SchedulerDatabaseContract.Role);
        }

        // The only scheduler-namespace registration is the verdict (no connection, no credential).
        boundaries.Descriptors
            .Where(d => d.ServiceType.Namespace == typeof(SchedulerRuntimeStatus).Namespace
                        || d.ImplementationType?.Namespace == typeof(SchedulerRuntimeStatus).Namespace)
            .Select(d => d.ServiceType).Should().Equal(typeof(SchedulerRuntimeStatus));

        // No route can reach the fleet, and the request repository has no fleet method.
        var routes = host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => e.RoutePattern.RawText ?? "").ToList();
        routes.Should().NotBeEmpty();
        routes.Should().NotContain(r => r.Contains("schedul", StringComparison.OrdinalIgnoreCase) || r.Contains("fleet", StringComparison.OrdinalIgnoreCase));
        typeof(IConnectorRepository).GetMethods().Select(m => m.Name)
            .Should().NotContain(n => n.Contains("Fleet") || n.StartsWith("ListAllEnabled", StringComparison.Ordinal));

        // A tenant request sees its own tenant only.
        var listed = await host.CreateClientForOrg(OrgA).GetStringAsync("/v1/connectors");
        listed.Should().Contain(A1.ToString()).And.Contain(A3.ToString());
        listed.Should().NotContain(B1.ToString()).And.NotContain(B2.ToString());
    }

    // ── Two replicas: one leader, the scheduled fleet executes, then hand-off ─────────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task TwoReplicas_ExactlyOneLeads_ExecutesTheScheduledFleetThroughH1b_ThenTheOtherLeads()
    {
        await SchedulerE2E.SeedAsync();
        var one = new E2EBoundaries("one") { ObserveScheduler = true };
        var two = new E2EBoundaries("two") { ObserveScheduler = true };
        var (hostOne, regOne) = await SchedulerE2E.StartAsync(one);
        var (hostTwo, regTwo) = await SchedulerE2E.StartAsync(two);
        using var _1 = hostOne;
        using var _2 = hostTwo;
        var schedOne = await SchedulerE2E.TakeTickControlAsync(hostOne, regOne);
        var schedTwo = await SchedulerE2E.TakeTickControlAsync(hostTwo, regTwo);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Guid, Task> gate = async connector =>
        {
            if (connector != A1) return;
            entered.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(60));
        };
        one.BeforeSourceFetch = gate;
        two.BeforeSourceFetch = gate;

        // ONE scheduler cycle, triggered on both replicas at once.
        var tickOne = Task.Run(() => schedOne.TickAsync(CancellationToken.None));
        var tickTwo = Task.Run(() => schedTwo.TickAsync(CancellationToken.None));
        SchedulerTickReport first, leaderReport;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(60));
            var finished = await Task.WhenAny(tickOne, tickTwo).WaitAsync(TimeSpan.FromSeconds(60));
            first = await finished;
            first.Outcome.Should().Be(SchedulerTickOutcome.NotLeader, "the other replica holds the lock for the whole tick");
            first.Candidates.Should().BeEmpty("the non-leader does not enumerate");
        }
        finally { release.TrySetResult(); }

        var leaderIsOne = !tickOne.IsCompleted || (await tickOne).Outcome != SchedulerTickOutcome.NotLeader;
        leaderReport = await (leaderIsOne ? tickOne : tickTwo).WaitAsync(TimeSpan.FromSeconds(120));
        var (leader, follower) = leaderIsOne ? (one, two) : (two, one);
        var followerScheduler = leaderIsOne ? schedTwo : schedOne;

        // The leader enumerated exactly the enabled Odoo fleet — identity pairs, ordered — and started both.
        leaderReport.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        leaderReport.Candidates.Select(c => (c.OrganizationId, c.ConnectorId, c.Outcome)).Should().Equal(
            (Guid.Parse(OrgA), A1, SchedulerCandidateOutcome.Started),
            (Guid.Parse(OrgB), B1, SchedulerCandidateOutcome.Started));

        // The non-leader did NOTHING: no H1b read, no Vault, no source, no dispatch.
        follower.Events.Should().BeEmpty();
        follower.Posts.Should().BeEmpty();

        // Tenant re-entry through H1b, in order, each candidate under ITS organization only.
        var events = leader.Events;
        events.Where(e => e.StartsWith("own|", StringComparison.Ordinal)).Should().Equal("own|A|A1", "own|B|B1");
        events.Should().NotContain(e => e.StartsWith("crossover", StringComparison.Ordinal) || e == "source.unknown" || e == "http.unexpected");
        events.Should().NotContain(e => e.Contains("|A2") || e.Contains("|A3") || e.Contains("|B2"), "never enumerated");
        foreach (var (org, id) in new[] { ("A", "A1"), ("B", "B1") })
        {
            int At(string label) => events.ToList().FindIndex(e => e.StartsWith(label, StringComparison.Ordinal));
            var own = At($"own|{org}|{id}");
            var vault = At($"vault.has|{org}|{id}");
            var get = At($"vault.get|{org}|{id}");
            var auth = At($"source.auth|{org}|{id}");
            var fetch = At($"source.fetch|{org}|{id}");
            var dispatch = At($"dispatch|{org}|{id}|");
            new[] { own, vault, get, auth, fetch, dispatch }.Should().OnlyContain(i => i >= 0, $"{id} passed every boundary");
            new[] { own, vault, get, auth, fetch, dispatch }.Should().BeInAscendingOrder($"{id}: H1b -> Vault -> source -> dispatch");
            events.Where(e => e.Contains($"|{id}")).Should().OnlyContain(e => e.Contains($"|{org}|{id}"), $"{id} ran under organization {org} only");
        }
        events.ToList().FindLastIndex(e => e.EndsWith("|A1") || e.Contains("|A1|"))
            .Should().BeLessThan(events.ToList().FindIndex(e => e == "own|B|B1"), "sequential: A1 finished before B1 began");

        // The normal authenticated dispatch path: distinct tenant data, each event under its own tenant.
        leader.Posts.Select(p => (p.Org, p.Connector, p.RecordId)).Should().BeEquivalentTo(
            [(OrgA, A1, "1101"), (OrgA, A1, "1102"), (OrgB, B1, "2201")]);
        leader.Posts.Should().OnlyContain(p => p.Authenticated && p.Fenced);
        leader.Tokens.Organizations.Should().Equal(OrgA, OrgA, OrgB);

        // Scheduled provenance, persisted; exactly one run per candidate across BOTH replicas; no Manual.
        (await SchedulerE2E.RunRowsAsync()).Should().Equal("A1|scheduled|success", "B1|scheduled|success");

        // The real session-level lock: one physical scheduler connection, held (idle) through every candidate.
        var snaps = leader.Snapshots;
        snaps.Should().NotBeEmpty();
        var holder = snaps.First(s => s.Label.StartsWith("vault.has|A|A1", StringComparison.Ordinal)).LockHolders;
        holder.Should().NotBeNullOrEmpty();
        snaps.Should().OnlyContain(s => s.LockHolders == holder, "the same session held the lock from A1 through B1");
        snaps.Where(s => s.Label.Contains("|B1")).Should().NotBeEmpty()
            .And.OnlyContain(s => s.LeaderIdleHoldingLock, "one idle scheduler connection, holding the lock, last statement = the leadership check");
        (await SchedulerE2E.LeaderLocksAsync()).Should().Be(0, "released on tick completion");
        (await SchedulerE2E.SchedulerSessionsAsync()).Should().Be(0, "the unpooled leader connection was closed");
        (await SchedulerE2E.FallbackSchedulerSessionsAsync()).Should().Be(0);

        // HAND-OFF: a later cycle on the OTHER replica acquires leadership.
        var later = await followerScheduler.TickAsync(CancellationToken.None);
        later.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        later.Candidates.Select(c => c.Outcome).Should().Equal(SchedulerCandidateOutcome.Started, SchedulerCandidateOutcome.Started);
        follower.Events.Where(e => e.StartsWith("own|", StringComparison.Ordinal)).Should().Equal("own|A|A1", "own|B|B1");
        follower.Posts.Should().BeEmpty("every record was already delivered: no duplicate scheduled dispatch");
        (await SchedulerE2E.RunRowsAsync()).Should().OnlyContain(r => r.Contains("|scheduled|")).And.HaveCount(4);
        (await SchedulerE2E.LeaderLocksAsync()).Should().Be(0);
        (await SchedulerE2E.SchedulerSessionsAsync()).Should().Be(0);
    }

    // ── D-SI-1: disabled after enumeration, then re-enabled ─────────────────────────────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task DisabledAfterEnumeration_IsRefusedByH1b_BeforeVaultSourceDispatch_AndReEnableAdmitsAgain()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;
        var scheduler = await SchedulerE2E.TakeTickControlAsync(host, registered);
        var a = host.CreateClientForOrg(OrgA);
        string? healthAfterDisable = null;
        var fired = false;

        // The fleet was read with A1 ENABLED; before A1's admission an operator disables it through the ordinary
        // tenant-scoped API (orqentra_api, Manage). One-shot: the disable request is not itself re-intercepted.
        boundaries.BeforeOwnership = async (org, id) =>
        {
            if (id != A1 || fired) return;
            fired = true;
            (await a.PostAsync($"/v1/connectors/{A1}/disable", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            healthAfterDisable = await SchedulerE2E.HealthAsync(A1);
        };

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        tick.Candidates.Select(c => c.ConnectorId).Should().Equal([A1, B1], "A1 was enumerated while enabled");
        var a1 = tick.Candidates.Single(c => c.ConnectorId == A1);
        a1.Outcome.Should().Be(SchedulerCandidateOutcome.SkippedByAdmission);
        a1.Reason.Should().Be("connector_disabled");
        boundaries.Count("vault.has", A1).Should().Be(0);
        boundaries.Count("vault.get", A1).Should().Be(0);
        boundaries.Count("source.create", A1).Should().Be(0);
        boundaries.Count("source.auth", A1).Should().Be(0);
        boundaries.Posts.Should().NotContain(p => p.Connector == A1);
        (await SchedulerE2E.RunRowsAsync()).Should().Equal("B1|scheduled|success");
        healthAfterDisable.Should().Be("disabled|0|");
        (await SchedulerE2E.HealthAsync(A1)).Should().Be(healthAfterDisable, "the refusal mutated no health");
        tick.Candidates.Single(c => c.ConnectorId == B1).Outcome.Should().Be(SchedulerCandidateOutcome.Started);

        // RE-ENABLE through the same ordinary path: the next admission succeeds; enumeration was never sticky.
        boundaries.BeforeOwnership = null;
        (await a.PostAsync($"/v1/connectors/{A1}/enable", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var again = await scheduler.TickAsync(CancellationToken.None);
        again.Candidates.Single(c => c.ConnectorId == A1).Outcome.Should().Be(SchedulerCandidateOutcome.Started);
        (await SchedulerE2E.RunRowsAsync()).Should().Contain("A1|scheduled|success");
        boundaries.Posts.Where(p => p.Connector == A1).Select(p => p.RecordId).Should().BeEquivalentTo(["1101", "1102"]);
    }

    // ── H1b state eligibility (no scheduler-specific eligibility) ───────────────────────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task AStateIneligibleCandidate_IsSkippedByTheOrdinaryH1bGate_WithNoSideEffects()
    {
        await SchedulerE2E.SeedAsync();
        // Configuration revision 5, last verified 4: not operationally eligible.
        await SchedulerE2E.AdminAsync("UPDATE connectors SET verified_configuration_revision = 4 WHERE id = @id", ("id", A1));
        var boundaries = new E2EBoundaries("one");
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;
        var scheduler = await SchedulerE2E.TakeTickControlAsync(host, registered);

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        var a1 = tick.Candidates.Single(c => c.ConnectorId == A1);
        a1.Outcome.Should().Be(SchedulerCandidateOutcome.SkippedByAdmission);
        a1.Reason.Should().Be(OdooBlockedReason.NotVerified);
        boundaries.EventsFor(A1).Should().Equal(["own|A|A1"], "refused at the ownership read: no Vault, source or dispatch");
        tick.Candidates.Single(c => c.ConnectorId == B1).Outcome.Should().Be(SchedulerCandidateOutcome.Started);
        (await SchedulerE2E.RunRowsAsync()).Should().Equal("B1|scheduled|success");
    }

    // ── A foreign tenant hand-off is refused like any other ─────────────────────────────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task AMaliciousCrossTenantHandOff_IsTheOrdinaryPrivacyPreservingNotFound()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;
        await SchedulerE2E.TakeTickControlAsync(host, registered);

        foreach (var (org, foreign) in new[] { (OrgA, B1), (OrgB, A1) })
        {
            using var scope = host.Services.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<IOdooConnectorService>();
            // TEST-ONLY malicious hand-off: organization of one tenant, connector of the other.
            var context = ConnectorExecutionContext.ForOrganization(org, foreign, actorUserId: null, provenance: ConnectorRequestProvenance.System);
            var act = () => svc.SyncNowAsync(context, new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Scheduled }, CancellationToken.None);
            await act.Should().ThrowAsync<KeyNotFoundException>();
        }
        boundaries.Events.Should().Equal("own|A|B1", "own|B|A1");
        boundaries.Posts.Should().BeEmpty();
        (await SchedulerE2E.RunRowsAsync()).Should().BeEmpty();
        (await host.CreateClientForOrg(OrgA).PostAsync($"/v1/connectors/{B1}/sync", null)).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "the manual path answers the same way");
    }

    // ── Disappearance, source failure ───────────────────────────────────────────────────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task AConnectorDeletedAfterEnumeration_IsDisappeared_AndTheTickContinues()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;
        var scheduler = await SchedulerE2E.TakeTickControlAsync(host, registered);
        var deleted = false;
        boundaries.BeforeOwnership = async (_, id) =>
        {
            if (id != A1 || deleted) return;
            deleted = true;
            await SchedulerE2E.DeleteConnectorAsync(A1);
        };

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed);
        tick.Candidates.Select(c => (c.ConnectorId, c.Outcome)).Should().Equal(
            (A1, SchedulerCandidateOutcome.Disappeared), (B1, SchedulerCandidateOutcome.Started));
        boundaries.EventsFor(A1).Should().Equal(["own|A|A1"]);
        (await SchedulerE2E.RunRowsAsync()).Should().Equal("B1|scheduled|success");
    }

    [RequiresSchedulerE2EPollingOnFact]
    public async Task ASourceFailure_IsIsolatedToItsCandidate_AndIsNotATickFailure()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        boundaries.FailSourceAuth.Add(A1);
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;
        var scheduler = await SchedulerE2E.TakeTickControlAsync(host, registered);

        var tick = await scheduler.TickAsync(CancellationToken.None);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Completed, "a source failure is per candidate, never infrastructure");
        tick.Candidates.Select(c => (c.ConnectorId, c.Outcome)).Should().Equal(
            (A1, SchedulerCandidateOutcome.SourceFailed), (B1, SchedulerCandidateOutcome.Started));
        boundaries.Posts.Should().OnlyContain(p => p.Connector == B1).And.HaveCount(1);
        (await SchedulerE2E.RunRowsAsync()).Should().BeEquivalentTo(["A1|scheduled|failed", "B1|scheduled|success"]);
    }

    // ── Infrastructure failures are failed ticks, never an empty fleet ──────────────────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task EnumerationFailures_AreInfrastructureFailures_NeverAnEmptyFleet()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;
        var scheduler = await SchedulerE2E.TakeTickControlAsync(host, registered);
        var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();
        var healthBefore = (await SchedulerE2E.HealthAsync(A1), await SchedulerE2E.HealthAsync(B1));

        // (a) The fleet read itself fails on the leader connection: a corrupt (empty) identity row.
        await using (var conn = new NpgsqlConnection(SchedulerE2E.Admin))
        {
            await conn.OpenAsync();
            await SchedulerE2E.InsertOdooAsync(conn, Guid.Empty, enabled: true, org: OrgA);
        }
        var corrupt = await scheduler.TickAsync(CancellationToken.None);
        await SchedulerE2E.DeleteConnectorAsync(Guid.Empty);
        corrupt.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        corrupt.Reason.Should().Be("enumeration");
        corrupt.Candidates.Should().BeEmpty();

        // (b) The scheduler's database connection is refused before anything is enumerated.
        await SchedulerE2E.AdminAsync("ALTER ROLE orqentra_scheduler CONNECTION LIMIT 0");
        SchedulerTickReport refused;
        try
        {
            refused = await scheduler.TickAsync(CancellationToken.None);
            status.State.Should().Be(SchedulerRuntimeState.Refused);
            status.Reason.Should().Be(SchedulerReasons.Unreachable);
            (await SchedulerE2E.ReadinessAsync(host)).Checks["scheduler_database_verified"].Should().Be("unhealthy:unreachable");
            (await SchedulerE2E.CapabilitiesAsync(host.CreateClientForOrg(OrgA), A1)).Should().NotContain("polling");
        }
        finally { await SchedulerE2E.AdminAsync("ALTER ROLE orqentra_scheduler CONNECTION LIMIT -1"); }
        refused.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        refused.Reason.Should().Be("leader_lock");
        refused.Candidates.Should().BeEmpty();

        boundaries.Events.Should().BeEmpty("no candidate executed in either failed tick");
        (await SchedulerE2E.RunRowsAsync()).Should().BeEmpty();
        (await SchedulerE2E.HealthAsync(A1), await SchedulerE2E.HealthAsync(B1)).Should().Be(healthBefore, "no connector health mutation");

        // Restored: the next tick re-proves the identity and runs normally.
        (await scheduler.TickAsync(CancellationToken.None)).Outcome.Should().Be(SchedulerTickOutcome.Completed);
        status.State.Should().Be(SchedulerRuntimeState.Verified);
    }

    [RequiresSchedulerE2EPollingOnFact]
    public async Task ALostLeaderConnection_StopsTheTick_NoFurtherCandidateStarts_AndNothingReacquires()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        using var _ = host;
        var scheduler = await SchedulerE2E.TakeTickControlAsync(host, registered);
        long terminated = 0;
        boundaries.BeforeSourceFetch = async id =>
        {
            if (id == A1)
                terminated = await SchedulerE2E.AdminScalarAsync<long>(
                    "SELECT count(*) FROM (SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename = 'orqentra_scheduler') t");
        };

        var tick = await scheduler.TickAsync(CancellationToken.None);

        terminated.Should().Be(1, "only the leader's scheduler session existed");
        tick.Outcome.Should().Be(SchedulerTickOutcome.InfrastructureFailed);
        tick.Reason.Should().Be("leadership");
        tick.Candidates.Select(c => c.ConnectorId).Should().Equal([A1], "B1 never started");
        boundaries.EventsFor(B1).Should().BeEmpty("no further candidate, not even its H1b read");
        (await SchedulerE2E.LeaderLocksAsync()).Should().Be(0, "the lock disappeared with the connection");
        (await SchedulerE2E.SchedulerSessionsAsync()).Should().Be(0, "no mid-tick reacquisition");
    }

    [RequiresSchedulerE2EPollingOnFact]
    public async Task Cancellation_StartsNoNewWork_ReleasesTheLock_AndALaterTickLeads()
    {
        await SchedulerE2E.SeedAsync();
        var boundaries = new E2EBoundaries("one");
        var (host, registered) = await SchedulerE2E.StartAsync(boundaries);
        var scheduler = await SchedulerE2E.TakeTickControlAsync(host, registered);
        using var cts = new CancellationTokenSource();
        boundaries.BeforeSourceFetch = id => { if (id == A1) cts.Cancel(); return Task.CompletedTask; };

        var tick = await scheduler.TickAsync(cts.Token);

        tick.Outcome.Should().Be(SchedulerTickOutcome.Cancelled);
        boundaries.EventsFor(B1).Should().BeEmpty("no candidate starts after cancellation");
        // The in-flight candidate follows the current orchestration contract: its run is terminal, never left running.
        (await SchedulerE2E.RunRowsAsync()).Should().ContainSingle().Which.Should().StartWith("A1|scheduled|").And.NotEndWith("|running");
        (await SchedulerE2E.LeaderLocksAsync()).Should().Be(0);
        (await SchedulerE2E.SchedulerSessionsAsync()).Should().Be(0);

        boundaries.BeforeSourceFetch = null;
        (await scheduler.TickAsync(CancellationToken.None)).Outcome.Should().Be(SchedulerTickOutcome.Completed);

        // Clean shutdown of the production host: the scheduler's authority is disposed with it.
        host.Dispose();
        (await SchedulerE2E.SchedulerSessionsAsync()).Should().Be(0);
        (await SchedulerE2E.LeaderLocksAsync()).Should().Be(0);
    }

    // ── An unusable scheduler identity: refused, not ready, no Polling, no fallback ──────────

    [RequiresSchedulerE2EPollingOnFact]
    public async Task AnUnusableSchedulerIdentity_IsRefused_NotReady_AdvertisesNoPolling_AndNeverFallsBack()
    {
        await SchedulerE2E.SeedAsync();
        var injected = SchedulerE2E.Scheduler!;
        var cases = new (string Name, string? Connection, string? Drift, string? Restore, string Reason)[]
        {
            ("wrong identity", SchedulerE2E.Api, null, null, SchedulerReasons.WrongIdentity),
            ("wrong password", new NpgsqlConnectionStringBuilder(injected) { Password = "si4-not-the-password" }.ConnectionString, null, null, SchedulerReasons.AuthFailed),
            ("unavailable database", new NpgsqlConnectionStringBuilder(injected) { Port = 1, Timeout = 2 }.ConnectionString, null, null, SchedulerReasons.Unreachable),
            ("missing V043 policy", null,
                "ALTER POLICY orqentra_scheduler_fleet_select ON connectors RENAME TO si4_missing_v043",
                "ALTER POLICY si4_missing_v043 ON connectors RENAME TO orqentra_scheduler_fleet_select", SchedulerReasons.PostureMismatch),
            ("wrong grants", null,
                "GRANT SELECT (configuration) ON connectors TO orqentra_scheduler",
                "REVOKE SELECT (configuration) ON connectors FROM orqentra_scheduler", SchedulerReasons.PostureMismatch),
            ("wrong policy", null,
                "ALTER POLICY orqentra_scheduler_fleet_select ON connectors TO PUBLIC",
                "ALTER POLICY orqentra_scheduler_fleet_select ON connectors TO orqentra_scheduler", SchedulerReasons.PostureMismatch),
        };

        foreach (var c in cases)
        {
            if (c.Drift is not null) await SchedulerE2E.AdminAsync(c.Drift);
            if (c.Connection is not null) Environment.SetEnvironmentVariable(SchedulerE2E.SchedulerVar, c.Connection);
            try
            {
                var boundaries = new E2EBoundaries("refused");
                var (host, scheduler) = await SchedulerE2E.StartAsync(boundaries);
                using var _ = host;
                var status = host.Services.GetRequiredService<SchedulerRuntimeStatus>();

                status.State.Should().Be(SchedulerRuntimeState.Refused, c.Name);
                status.Reason.Should().Be(c.Reason, c.Name);
                var (code, checks) = await SchedulerE2E.ReadinessAsync(host);
                checks["scheduler_database_verified"].Should().Be("unhealthy:" + c.Reason, c.Name);
                checks.Where(kv => kv.Key != "scheduler_database_verified").Should().OnlyContain(kv => kv.Value == "healthy", c.Name);
                code.Should().Be(HttpStatusCode.ServiceUnavailable, $"{c.Name}: a Polling=true API is not ready while scheduling cannot run");

                var a = host.CreateClientForOrg(OrgA);
                (await SchedulerE2E.CapabilitiesAsync(a, A1)).Should().NotContain("polling", c.Name);
                (await SchedulerE2E.CapabilitiesAsync(a, A3)).Should().NotContain("polling", c.Name);
                (await a.GetAsync("/v1/connectors")).StatusCode.Should().Be(HttpStatusCode.OK, $"{c.Name}: manual traffic is served");

                (await scheduler.TickAsync(CancellationToken.None)).Outcome.Should().Be(SchedulerTickOutcome.NotRunning, c.Name);
                boundaries.Events.Should().BeEmpty(c.Name);
                (await SchedulerE2E.LeaderLocksAsync()).Should().Be(0, c.Name);
                (await SchedulerE2E.FallbackSchedulerSessionsAsync()).Should().Be(0, $"{c.Name}: no other identity in its place");
            }
            finally
            {
                if (c.Connection is not null) Environment.SetEnvironmentVariable(SchedulerE2E.SchedulerVar, injected);
                if (c.Restore is not null) await SchedulerE2E.AdminAsync(c.Restore);
            }
        }
        (await SchedulerE2E.RunRowsAsync()).Should().BeEmpty();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
