namespace OrqentraApi.Health.Platform;

/// <summary>
/// Builds the Kafka admin client and fetches metadata ONCE in the background at startup.
///
/// Why this exists: Confluent.Kafka's AdminClient construction plus its first
/// GetMetadata call are synchronous and can take seconds while the broker connection is
/// established. Paying that cost inside the first /v1/platform/health request occupied
/// thread-pool threads long enough to delay the parallel HTTP probes' continuations, and
/// a perfectly healthy ClickHouse was reported as `timeout` - a false DOWN on the very
/// first call after startup.
///
/// Warming up here moves that one-off cost off the request path entirely. It changes no
/// semantics: Kafka is still probed on every request, and a genuinely unreachable Kafka
/// still reports down. Failure here is swallowed deliberately - warm-up must never
/// prevent the API from starting, and readiness does not depend on Kafka.
/// </summary>
public sealed class KafkaTelemetryWarmup(
    IKafkaTelemetry telemetry,
    ILogger<KafkaTelemetryWarmup> logger) : IHostedService
{
    private Task? _warmup;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Not awaited: startup must not block on a broker that may be slow or absent.
        _warmup = Task.Run(async () =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var reachable = await telemetry.IsReachableAsync(CancellationToken.None);
                sw.Stop();
                logger.LogInformation(
                    "Kafka platform telemetry warm-up complete in {ElapsedMs}ms (reachable={Reachable})",
                    sw.ElapsedMilliseconds, reachable);
            }
            catch (Exception ex)
            {
                logger.LogWarning("Kafka platform telemetry warm-up failed: {Reason}", ex.GetType().Name);
            }
        }, CancellationToken.None);

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
