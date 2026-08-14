using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Options;
using OrqentraApi.Health;
using OrqentraApi.Health.Platform;
using Xunit;

namespace OrqentraApi.Tests.Health;

/// <summary>
/// Regression for the cold-start false DOWN.
///
/// On the first /v1/platform/health call after startup, Confluent.Kafka's blocking
/// AdminClient construction and first GetMetadata occupied thread-pool threads long
/// enough to delay the parallel HTTP probes, and a HEALTHY ClickHouse was reported as
/// `timeout` -> overall DOWN. These tests model slow Kafka telemetry alongside a fast,
/// healthy ClickHouse and require that ClickHouse is not collateral damage.
/// </summary>
public sealed class ColdStartContentionTests
{
    /// <summary>Kafka telemetry that blocks the calling thread, like the real Confluent client.</summary>
    private sealed class SlowBlockingKafkaTelemetry(TimeSpan delay, bool reachable = true) : IKafkaTelemetry
    {
        public Task<bool> IsReachableAsync(CancellationToken ct)
        {
            Thread.Sleep(delay);   // deliberately synchronous, mirroring GetMetadata
            return Task.FromResult(reachable);
        }

        public Task<IReadOnlyDictionary<string, ConsumerGroupState>> GetConsumerGroupsAsync(
            IReadOnlyList<string> groups, CancellationToken ct)
        {
            Thread.Sleep(delay);
            IReadOnlyDictionary<string, ConsumerGroupState> result =
                groups.ToDictionary(g => g, g => new ConsumerGroupState(g, 1, 0), StringComparer.Ordinal);
            return Task.FromResult(result);
        }
    }

    private sealed class FastHealthyProbe(string name) : IReadinessProbe
    {
        public string Name { get; } = name;
        public async Task<ReadinessCheck> CheckAsync(CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            await Task.Delay(20, ct);          // a genuinely fast dependency
            return new ReadinessCheck(Name, "healthy", sw.ElapsedMilliseconds);
        }
    }

    private sealed class ReadyServiceProbe : IPipelineServiceProbe
    {
        public async Task<ServiceStatus> ProbeAsync(PipelineStageOptions stage, CancellationToken ct)
        {
            await Task.Delay(20, ct);
            return new ServiceStatus(true, true, null, true, stage.Stage is "validate" or "resolve" ? true : null);
        }
    }

    private static PlatformHealthService Build(IKafkaTelemetry kafka)
    {
        var options = Options.Create(new PlatformHealthOptions
        {
            Stages = PlatformHealthOptions.DefaultStages(),
            LagWarningThreshold = 1000,
            LagCriticalThreshold = 10000
        });

        return new PlatformHealthService(
            [new FastHealthyProbe("postgres"), new FastHealthyProbe("vault"), new FastHealthyProbe("clickhouse")],
            kafka,
            new ReadyServiceProbe(),
            options);
    }

    [Fact]
    public async Task SlowKafkaTelemetry_DoesNotFalselyMarkClickHouseDown()
    {
        // Kafka takes ~2s (cold start); ClickHouse is fast and healthy.
        var result = await Build(new SlowBlockingKafkaTelemetry(TimeSpan.FromSeconds(2))).GetAsync(CancellationToken.None);

        var clickhouse = result.Infrastructure.Single(c => c.Component == "clickhouse");
        clickhouse.Status.Should().Be("healthy", "a slow Kafka must never make a healthy ClickHouse look timed out");
        clickhouse.Reason.Should().BeNull();
    }

    [Fact]
    public async Task SlowKafkaTelemetry_StillYieldsOverallHealthy()
    {
        var result = await Build(new SlowBlockingKafkaTelemetry(TimeSpan.FromSeconds(2))).GetAsync(CancellationToken.None);

        result.Overall.Should().Be("healthy");
        result.Infrastructure.Where(c => c.Component != "kafka")
              .Should().OnlyContain(c => c.Status == "healthy");
    }

    [Fact]
    public async Task SlowKafka_DoesNotDelayTheOtherProbesProportionally()
    {
        // The blocking Kafka work must run off the request path, so the fast probes still
        // complete promptly rather than queueing behind it.
        var result = await Build(new SlowBlockingKafkaTelemetry(TimeSpan.FromSeconds(2))).GetAsync(CancellationToken.None);

        foreach (var c in result.Infrastructure.Where(c => c.Component is "postgres" or "vault" or "clickhouse"))
        {
            c.LatencyMs.Should().BeLessThan(1500,
                "fast dependencies must not absorb the cost of slow Kafka telemetry");
        }
    }

    [Fact]
    public async Task GenuinelyUnreachableKafka_IsStillReportedDown()
    {
        // Fail-closed semantics are preserved: this fix must not hide a real Kafka outage.
        var result = await Build(new SlowBlockingKafkaTelemetry(TimeSpan.FromMilliseconds(50), reachable: false))
            .GetAsync(CancellationToken.None);

        var kafka = result.Infrastructure.Single(c => c.Component == "kafka");
        kafka.Status.Should().Be("down");
        kafka.Reason.Should().Be(HealthReasons.Unreachable);
        result.Overall.Should().Be("down", "kafka is critical infrastructure");
    }

    [Fact]
    public async Task KafkaLatencyIsReported_SoSlowFirstUseIsObservable()
    {
        var result = await Build(new SlowBlockingKafkaTelemetry(TimeSpan.FromMilliseconds(300))).GetAsync(CancellationToken.None);

        var kafka = result.Infrastructure.Single(c => c.Component == "kafka");
        kafka.LatencyMs.Should().NotBeNull();
        kafka.LatencyMs.Should().BeGreaterThanOrEqualTo(250);
    }
}
