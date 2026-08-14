using System.Text.Json;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Health.Platform;

/// <summary>Asks one pipeline service for its own status over plain HTTP.</summary>
public interface IPipelineServiceProbe
{
    Task<ServiceStatus> ProbeAsync(PipelineStageOptions stage, CancellationToken ct);
}

/// <summary>
/// HTTP probe against each service's /health/ready. No Docker socket, no `docker`
/// invocation - platform health is built purely from application and infrastructure
/// telemetry, so the API never needs container-runtime privileges.
/// </summary>
public sealed class PipelineServiceProbe(IHttpClientFactory httpClientFactory, IOptions<PlatformHealthOptions> options) : IPipelineServiceProbe
{
    public async Task<ServiceStatus> ProbeAsync(PipelineStageOptions stage, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(options.Value.ServiceProbeTimeoutSeconds));

        try
        {
            var client = httpClientFactory.CreateClient("health-pipeline");
            var baseUrl = stage.BaseUrl.TrimEnd('/');

            var response = await client.GetAsync($"{baseUrl}/health/ready", cts.Token);

            // All six pipeline services now implement /health/ready, so this is the normal
            // path. The 404 fallback is retained only as migration compatibility for an
            // older image: it keeps a stage reachable-but-without-telemetry instead of
            // falsely reporting it down. It is not expected to trigger locally.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                response.Dispose();
                response = await client.GetAsync($"{baseUrl}/health", cts.Token);
            }

            using (response)
            {
            var body = await response.Content.ReadAsStringAsync(cts.Token);

            if (!response.IsSuccessStatusCode)
                return new ServiceStatus(Reachable: true, Ready: false, null, null, null);

            DateTimeOffset? lastProcessed = null;
            bool? kafkaConnected = null;
            bool? redisConnected = null;

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("last_processed_at", out var lp) &&
                    lp.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(lp.GetString(), out var parsed))
                {
                    lastProcessed = parsed;
                }
                if (root.TryGetProperty("kafka_connected", out var kc) &&
                    (kc.ValueKind == JsonValueKind.True || kc.ValueKind == JsonValueKind.False))
                {
                    kafkaConnected = kc.GetBoolean();
                }
                if (root.TryGetProperty("redis_connected", out var rc) &&
                    (rc.ValueKind == JsonValueKind.True || rc.ValueKind == JsonValueKind.False))
                {
                    redisConnected = rc.GetBoolean();
                }
            }
            catch (JsonException) { /* a non-JSON 200 still proves reachability */ }

            return new ServiceStatus(true, true, lastProcessed, kafkaConnected, redisConnected);
            }
        }
        catch
        {
            return new ServiceStatus(Reachable: false, Ready: false, null, null, null);
        }
    }
}

public interface IPlatformHealthService
{
    Task<PlatformHealthResponse> GetAsync(CancellationToken ct);
}

public sealed class PlatformHealthService(
    IEnumerable<IReadinessProbe> readinessProbes,
    IKafkaTelemetry kafka,
    IPipelineServiceProbe serviceProbe,
    IOptions<PlatformHealthOptions> options) : IPlatformHealthService
{
    public async Task<PlatformHealthResponse> GetAsync(CancellationToken ct)
    {
        var opts = options.Value;
        var stages = opts.Stages.Count > 0 ? opts.Stages : PlatformHealthOptions.DefaultStages();

        // Infrastructure reuses the readiness probes (postgres, vault, clickhouse) and
        // adds Kafka, which is platform-only.
        var probeTask   = Task.WhenAll(readinessProbes.Select(p => p.CheckAsync(ct)));
        // Confluent.Kafka's admin operations are SYNCHRONOUS and blocking. Running them
        // inline would occupy a thread-pool thread for the whole call, delaying the
        // continuations of the parallel HTTP probes - which is how a healthy ClickHouse
        // was falsely reported as timed out on the first (cold) request. Task.Run keeps
        // the blocking work off the request path; the warm-up hosted service removes the
        // expensive first-use cost entirely.
        var kafkaSw     = System.Diagnostics.Stopwatch.StartNew();
        var kafkaTask   = Task.Run(() => kafka.IsReachableAsync(ct), ct);
        var serviceTask = Task.WhenAll(stages.Select(async s => (s, await serviceProbe.ProbeAsync(s, ct))));

        await Task.WhenAll(probeTask, kafkaTask, serviceTask);

        var probeResults   = await probeTask;
        var kafkaReachable = await kafkaTask;
        kafkaSw.Stop();
        var serviceResults = (await serviceTask).ToDictionary(x => x.s.Stage, x => x.Item2, StringComparer.Ordinal);

        // Consumer-group state only for stages that actually have a group (ingest does not).
        var groups = stages.Where(s => !string.IsNullOrWhiteSpace(s.ConsumerGroup))
                           .Select(s => s.ConsumerGroup!)
                           .ToList();
        var consumerStates = kafkaReachable
            ? await kafka.GetConsumerGroupsAsync(groups, ct)
            : new Dictionary<string, ConsumerGroupState>(StringComparer.Ordinal);

        // ---- infrastructure ----
        var infrastructure = new List<ComponentHealth>();
        foreach (var r in probeResults)
        {
            // A sealed Vault is degraded, not down: the platform is running and every
            // non-credential operation still works; it needs a specific operator action.
            var state = r.Status == "healthy"
                ? HealthState.Healthy
                : r.Name == "vault" && r.Reason == HealthReasons.Sealed
                    ? HealthState.Degraded
                    : HealthState.Down;
            infrastructure.Add(new ComponentHealth(r.Name, state.ToWire(), r.DurationMs, r.Reason));
        }
        // Kafka reports its own latency so a slow first-use is observable rather than
        // showing up as an unexplained timeout on some other component.
        infrastructure.Add(new ComponentHealth(
            "kafka",
            kafkaReachable ? HealthState.Healthy.ToWire() : HealthState.Down.ToWire(),
            kafkaSw.ElapsedMilliseconds,
            kafkaReachable ? null : HealthReasons.Unreachable));

        // Redis is reported from the stages that actually depend on it (validate, resolve,
        // store). orqentra-api has no Redis client and no Redis credentials, so inferring
        // from those services avoids handing the API a dependency it does not otherwise need.
        // Redis is probed by the services that actually hold Redis credentials and use it
        // (validate and resolve), which report their real ioredis connection state. That
        // keeps a Redis password out of orqentra-api, which otherwise needs none.
        //
        // An UNPROBED Redis is never reported as healthy: if no service reports at all,
        // we have no evidence, so it fails closed as degraded.
        var redisReports = serviceResults.Values.Where(v => v.RedisConnected.HasValue).ToList();
        if (redisReports.Count == 0)
        {
            infrastructure.Add(new ComponentHealth(
                "redis", HealthState.Degraded.ToWire(), null, HealthReasons.NotConfigured));
        }
        else
        {
            var anyDown = redisReports.Any(v => v.RedisConnected == false);
            infrastructure.Add(new ComponentHealth(
                "redis",
                anyDown ? HealthState.Degraded.ToWire() : HealthState.Healthy.ToWire(),
                null,
                anyDown ? HealthReasons.Unreachable : null));
        }

        // ---- pipeline ----
        var pipeline = new List<PipelineStageHealth>();
        foreach (var stage in stages)
        {
            var svc = serviceResults.TryGetValue(stage.Stage, out var s)
                ? s
                : new ServiceStatus(false, false, null, null, null);

            ConsumerGroupState? consumer = null;
            if (!string.IsNullOrWhiteSpace(stage.ConsumerGroup))
            {
                consumer = consumerStates.TryGetValue(stage.ConsumerGroup!, out var c)
                    ? c
                    // Kafka unreachable or group missing: fail closed with zero members
                    // rather than presenting an absent consumer as healthy.
                    : new ConsumerGroupState(stage.ConsumerGroup!, 0, 0);
            }

            pipeline.Add(PipelineStageEvaluator.Evaluate(
                stage.Stage, svc, consumer, opts.LagWarningThreshold, opts.LagCriticalThreshold));
        }

        return new PlatformHealthResponse(
            Rollup(infrastructure, pipeline).ToWire(),
            infrastructure,
            pipeline,
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Deterministic rollup:
    ///   - critical infrastructure (postgres, clickhouse, kafka) down  -> overall DOWN
    ///   - vault down (unreachable/uninitialized)                      -> overall DOWN
    ///   - any other infrastructure degraded (incl. vault sealed)      -> at least DEGRADED
    ///   - every pipeline stage down                                   -> overall DOWN
    ///   - one or more stages down, but not all                        -> DEGRADED
    ///   - any stage degraded                                          -> DEGRADED
    /// </summary>
    public static HealthState Rollup(
        IReadOnlyList<ComponentHealth> infrastructure,
        IReadOnlyList<PipelineStageHealth> pipeline)
    {
        var critical = new[] { "postgres", "clickhouse", "kafka", "vault" };

        foreach (var c in infrastructure)
        {
            if (critical.Contains(c.Component, StringComparer.Ordinal) &&
                c.Status == HealthState.Down.ToWire())
            {
                return HealthState.Down;
            }
        }

        var stageStates = pipeline.Select(p => PipelineStageEvaluator.Parse(p.Status)).ToList();
        if (stageStates.Count > 0 && stageStates.All(s => s == HealthState.Down))
        {
            return HealthState.Down;
        }

        var infraState = infrastructure.Select(c => PipelineStageEvaluator.Parse(c.Status)).Worst();
        var stageWorst = stageStates.Count > 0 ? stageStates.Worst() : HealthState.Healthy;

        // A single dead stage degrades the platform; it does not take the whole thing down.
        if (stageWorst == HealthState.Down) return HealthState.Degraded;

        return new[] { infraState, stageWorst }.Worst();
    }
}
