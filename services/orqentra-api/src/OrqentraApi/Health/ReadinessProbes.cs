using System.Diagnostics;
using Microsoft.Extensions.Options;
using Npgsql;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Connectors.Scheduling;

namespace OrqentraApi.Health;

/// <summary>
/// One readiness dependency. Implementations must NEVER throw: a probe failure is a
/// result, not an exception, and must never surface provider text to the caller.
/// </summary>
public interface IReadinessProbe
{
    string Name { get; }
    Task<ReadinessCheck> CheckAsync(CancellationToken ct);
}

internal static class ProbeRunner
{
    /// <summary>
    /// Runs a probe under its own timeout and converts every outcome into a safe
    /// ReadinessCheck. Exception details are deliberately discarded - only a fixed
    /// reason code escapes.
    /// </summary>
    public static async Task<ReadinessCheck> RunAsync(
        string name,
        TimeSpan timeout,
        Func<CancellationToken, Task<string?>> probe,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            var reason = await probe(timeoutCts.Token);
            sw.Stop();
            return reason is null
                ? new ReadinessCheck(name, "healthy", sw.ElapsedMilliseconds)
                : new ReadinessCheck(name, "unhealthy", sw.ElapsedMilliseconds, HealthReasons.Sanitize(reason));
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            sw.Stop();
            return new ReadinessCheck(name, "unhealthy", sw.ElapsedMilliseconds, HealthReasons.Timeout);
        }
        catch
        {
            sw.Stop();
            return new ReadinessCheck(name, "unhealthy", sw.ElapsedMilliseconds, HealthReasons.Unreachable);
        }
    }
}

public sealed class PostgresReadinessProbe(IConfiguration configuration, IOptions<HealthOptions> options) : IReadinessProbe
{
    public string Name => "postgres";

    public Task<ReadinessCheck> CheckAsync(CancellationToken ct)
        => ProbeRunner.RunAsync(Name, TimeSpan.FromSeconds(options.Value.PostgresTimeoutSeconds), async token =>
        {
            var cs = configuration.GetConnectionString("Postgres");
            if (string.IsNullOrWhiteSpace(cs)) return HealthReasons.NotConfigured;

            await using var conn = new NpgsqlConnection(cs);
            await conn.OpenAsync(token);
            await using var cmd = new NpgsqlCommand("SELECT 1", conn);
            await cmd.ExecuteScalarAsync(token);
            return null;
        }, ct);
}

/// <summary>
/// Connector Scheduler Identity (SI-3) — registered ONLY when <c>Odoo:PollingEnabled</c> is true. Reports the scheduler's
/// own verdict on its dedicated <c>orqentra_scheduler</c> identity (login, exact SI-1 posture, four-column fleet read),
/// proven by the scheduler at startup and re-proven on every leader tick.
///
/// IT OPENS NOTHING. It reads <see cref="SchedulerRuntimeStatus"/> — a state and a closed reason — so a readiness request
/// can never reach the scheduler's connection string, data source or cross-tenant read. Pending and refused are both
/// NOT ready: a Polling=true API does not claim ready while scheduling cannot safely execute.
/// </summary>
public sealed class SchedulerReadinessProbe(SchedulerRuntimeStatus status) : IReadinessProbe
{
    public string Name => "scheduler_database_verified";

    public Task<ReadinessCheck> CheckAsync(CancellationToken ct)
        => ProbeRunner.RunAsync(Name, TimeSpan.FromSeconds(1), _ => Task.FromResult(status.State switch
        {
            SchedulerRuntimeState.Verified => (string?)null,
            SchedulerRuntimeState.Pending  => HealthReasons.Pending,
            SchedulerRuntimeState.Disabled => HealthReasons.NotConfigured,
            _                              => status.Reason ?? HealthReasons.QueryFailed,
        }), ct);
}

/// <summary>
/// Unauthenticated sys/seal-status. A SEALED Vault is a distinct, actionable state and
/// is reported as such rather than as a generic outage.
/// </summary>
public sealed class VaultReadinessProbe(IHttpClientFactory httpClientFactory, IOptions<VaultClientOptions> vaultOptions, IOptions<HealthOptions> options) : IReadinessProbe
{
    public string Name => "vault";

    public Task<ReadinessCheck> CheckAsync(CancellationToken ct)
        => ProbeRunner.RunAsync(Name, TimeSpan.FromSeconds(options.Value.VaultTimeoutSeconds), async token =>
        {
            var address = vaultOptions.Value.Address;
            if (string.IsNullOrWhiteSpace(address)) return HealthReasons.NotConfigured;

            var client = httpClientFactory.CreateClient("health-vault");
            using var response = await client.GetAsync($"{address.TrimEnd('/')}/v1/sys/seal-status", token);
            if (!response.IsSuccessStatusCode) return HealthReasons.Unreachable;

            using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            var root = doc.RootElement;
            if (root.TryGetProperty("initialized", out var init) && !init.GetBoolean()) return HealthReasons.Uninitialized;
            if (root.TryGetProperty("sealed", out var sealedProp) && sealedProp.GetBoolean()) return HealthReasons.Sealed;
            return null;
        }, ct);
}

public sealed class ClickHouseReadinessProbe(IHttpClientFactory httpClientFactory, IOptions<ClickHouseOptions> chOptions, IOptions<HealthOptions> options) : IReadinessProbe
{
    public string Name => "clickhouse";

    public Task<ReadinessCheck> CheckAsync(CancellationToken ct)
        => ProbeRunner.RunAsync(Name, TimeSpan.FromSeconds(options.Value.ClickHouseTimeoutSeconds), async token =>
        {
            var o = chOptions.Value;
            if (string.IsNullOrWhiteSpace(o.Url)) return HealthReasons.NotConfigured;

            var client = httpClientFactory.CreateClient("health-clickhouse");
            using var request = new HttpRequestMessage(HttpMethod.Post, o.Url)
            {
                Content = new StringContent("SELECT 1")
            };
            // Credentials travel as headers, never in the URL or a log line.
            request.Headers.TryAddWithoutValidation("X-ClickHouse-User", o.Username);
            request.Headers.TryAddWithoutValidation("X-ClickHouse-Key", o.Password);

            using var response = await client.SendAsync(request, token);
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
                return HealthReasons.AuthFailed;
            if (!response.IsSuccessStatusCode) return HealthReasons.QueryFailed;
            return null;
        }, ct);
}

/// <summary>
/// Readiness = "can this API serve real Orqentra requests?". Kafka and Redis are
/// deliberately excluded: orqentra-api has no client for either (it dispatches events to
/// orqentra-ingest over HTTP), so their outage does not stop it serving connectors,
/// users or organizations.
/// </summary>
public sealed class ReadinessService(IEnumerable<IReadinessProbe> probes, IOptions<HealthOptions> options)
{
    public async Task<(bool Ready, ReadinessResponse Response)> EvaluateAsync(CancellationToken ct)
    {
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(TimeSpan.FromSeconds(options.Value.ReadinessBudgetSeconds));

        var results = await Task.WhenAll(probes.Select(p => p.CheckAsync(overall.Token)));
        var ready = results.All(r => r.Status == "healthy");
        return (ready, new ReadinessResponse(ready ? "ready" : "not_ready", results, DateTimeOffset.UtcNow));
    }
}
