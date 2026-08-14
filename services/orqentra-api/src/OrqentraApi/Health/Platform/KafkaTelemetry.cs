using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Health.Platform;

/// <summary>
/// Kafka telemetry used ONLY by platform health. It is deliberately NOT a readiness
/// dependency: orqentra-api has no Kafka client in its request path (it dispatches to
/// orqentra-ingest over HTTP), so a Kafka outage must not make the API "not ready".
///
/// Behind an interface so the entire platform evaluator is stub-driven in tests and no
/// unit test needs a broker.
/// </summary>
public interface IKafkaTelemetry
{
    /// <summary>Broker reachability. False means Kafka itself is down.</summary>
    Task<bool> IsReachableAsync(CancellationToken ct);

    /// <summary>
    /// Consumer-group state for the requested groups. A group that cannot be described
    /// is returned with ActiveMembers = 0 so it fails closed rather than looking healthy.
    /// </summary>
    Task<IReadOnlyDictionary<string, ConsumerGroupState>> GetConsumerGroupsAsync(
        IReadOnlyList<string> groups, CancellationToken ct);
}

public sealed class KafkaAdminTelemetry(IOptions<PlatformHealthOptions> options, ILogger<KafkaAdminTelemetry> logger) : IKafkaTelemetry, IDisposable
{
    private readonly PlatformHealthOptions _options = options.Value;
    private IAdminClient? _admin;
    private IConsumer<Ignore, Ignore>? _watermarkConsumer;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private async Task<IAdminClient> GetAdminAsync(CancellationToken ct)
    {
        if (_admin is not null) return _admin;
        await _gate.WaitAsync(ct);
        try
        {
            _admin ??= new AdminClientBuilder(new AdminClientConfig
            {
                BootstrapServers = _options.KafkaBootstrapServers,
                SocketTimeoutMs = _options.KafkaTimeoutSeconds * 1000
            }).Build();
            return _admin;
        }
        finally { _gate.Release(); }
    }

    private async Task<IConsumer<Ignore, Ignore>> GetWatermarkConsumerAsync(CancellationToken ct)
    {
        if (_watermarkConsumer is not null) return _watermarkConsumer;
        await _gate.WaitAsync(ct);
        try
        {
            // A non-subscribing consumer used only for QueryWatermarkOffsets. It never
            // joins a group, so it cannot perturb the pipeline's own consumer groups.
            _watermarkConsumer ??= new ConsumerBuilder<Ignore, Ignore>(new ConsumerConfig
            {
                BootstrapServers = _options.KafkaBootstrapServers,
                GroupId = "orqentra-api-platform-health-watermark",
                EnableAutoCommit = false
            }).Build();
            return _watermarkConsumer;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> IsReachableAsync(CancellationToken ct)
    {
        try
        {
            var admin = await GetAdminAsync(ct);
            admin.GetMetadata(TimeSpan.FromSeconds(_options.KafkaTimeoutSeconds));
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Kafka platform telemetry unreachable: {Reason}", ex.GetType().Name);
            return false;
        }
    }

    public async Task<IReadOnlyDictionary<string, ConsumerGroupState>> GetConsumerGroupsAsync(
        IReadOnlyList<string> groups, CancellationToken ct)
    {
        var result = new Dictionary<string, ConsumerGroupState>(StringComparer.Ordinal);
        if (groups.Count == 0) return result;

        IAdminClient admin;
        try { admin = await GetAdminAsync(ct); }
        catch
        {
            // Fail closed: no telemetry means no proof of a live consumer.
            foreach (var g in groups) result[g] = new ConsumerGroupState(g, 0, 0);
            return result;
        }

        var timeout = TimeSpan.FromSeconds(_options.KafkaTimeoutSeconds);

        DescribeConsumerGroupsResult? described = null;
        try
        {
            described = await admin.DescribeConsumerGroupsAsync(groups,
                new DescribeConsumerGroupsOptions { RequestTimeout = timeout });
        }
        catch (Exception ex)
        {
            logger.LogWarning("DescribeConsumerGroups failed: {Reason}", ex.GetType().Name);
        }

        foreach (var group in groups)
        {
            var members = 0;
            var description = described?.ConsumerGroupDescriptions?
                .FirstOrDefault(d => string.Equals(d.GroupId, group, StringComparison.Ordinal));
            if (description is not null) members = description.Members?.Count ?? 0;

            long lag = 0;
            try { lag = await ComputeLagAsync(admin, group, timeout, ct); }
            catch (Exception ex) { logger.LogWarning("Lag computation failed for {Group}: {Reason}", group, ex.GetType().Name); }

            result[group] = new ConsumerGroupState(group, members, lag);
        }

        return result;
    }

    /// <summary>
    /// Total lag = sum over assigned partitions of (high watermark - committed offset).
    /// Partitions with no committed offset contribute nothing rather than the whole topic.
    /// </summary>
    private async Task<long> ComputeLagAsync(IAdminClient admin, string group, TimeSpan timeout, CancellationToken ct)
    {
        var offsets = await admin.ListConsumerGroupOffsetsAsync(
            [new ConsumerGroupTopicPartitions(group, null)],
            new ListConsumerGroupOffsetsOptions { RequestTimeout = timeout });

        var partitions = offsets?.FirstOrDefault()?.Partitions;
        if (partitions is null || partitions.Count == 0) return 0;

        var consumer = await GetWatermarkConsumerAsync(ct);
        long total = 0;
        foreach (var p in partitions)
        {
            if (p.Offset.Value < 0) continue; // no committed offset for this partition
            var watermarks = consumer.QueryWatermarkOffsets(p.TopicPartition, timeout);
            var delta = watermarks.High.Value - p.Offset.Value;
            if (delta > 0) total += delta;
        }
        return total;
    }

    public void Dispose()
    {
        _admin?.Dispose();
        try { _watermarkConsumer?.Close(); } catch { }
        _watermarkConsumer?.Dispose();
        _gate.Dispose();
    }
}
