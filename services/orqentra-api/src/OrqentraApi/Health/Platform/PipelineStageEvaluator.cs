namespace OrqentraApi.Health.Platform;

/// <summary>Kafka consumer-group state for one stage. Null Group means the stage has none.</summary>
public sealed record ConsumerGroupState(string Group, int ActiveMembers, long Lag);

/// <summary>What a pipeline service reports about itself over HTTP.</summary>
public sealed record ServiceStatus(
    bool Reachable,
    bool Ready,
    DateTimeOffset? LastProcessedAt,
    bool? KafkaConnected,
    bool? RedisConnected);

/// <summary>
/// Pure decision logic for one pipeline stage. Deliberately free of I/O so the whole
/// matrix - including the failure that actually happened in this environment - is
/// exhaustively unit-testable.
///
/// THE CENTRAL RULE: lag == 0 does NOT imply healthy. A consumer group with zero active
/// members reports lag 0 because nothing is committing offsets, which is exactly how
/// orqentra-validate and orqentra-resolve sat dead for hours while every container
/// healthcheck stayed green. Membership is checked BEFORE lag, always.
/// </summary>
public static class PipelineStageEvaluator
{
    public static PipelineStageHealth Evaluate(
        string stage,
        ServiceStatus service,
        ConsumerGroupState? consumer,
        long lagWarning,
        long lagCritical)
    {
        // 1. Service reachability gates everything. An unreachable stage is down
        //    regardless of what Kafka reports about its group.
        if (!service.Reachable)
        {
            return new PipelineStageHealth(
                stage, HealthState.Down.ToWire(), false,
                consumer?.Group, null, null, null, null, HealthReasons.Unreachable);
        }

        if (!service.Ready)
        {
            return new PipelineStageHealth(
                stage, HealthState.Down.ToWire(), true,
                consumer?.Group, consumer?.ActiveMembers, consumer?.Lag,
                service.LastProcessedAt, null, HealthReasons.ServiceUnhealthy);
        }

        // 2. Producer-only stage (ingest): no consumer group exists, so no membership or
        //    lag is reported. Nulls mean "not applicable" - never fabricate zeros here.
        if (consumer is null)
        {
            var producerFreshness = service.LastProcessedAt is null ? Freshness.Idle : Freshness.Current;
            return new PipelineStageHealth(
                stage, HealthState.Healthy.ToWire(), true,
                null, null, null, service.LastProcessedAt, producerFreshness, null);
        }

        // 3. Membership before lag. This is the case that must never read as healthy.
        if (consumer.ActiveMembers <= 0)
        {
            return new PipelineStageHealth(
                stage, HealthState.Down.ToWire(), true,
                consumer.Group, consumer.ActiveMembers, consumer.Lag,
                service.LastProcessedAt, Freshness.Stalled, HealthReasons.NoActiveConsumer);
        }

        // 4. Lag thresholds, only meaningful now that a live consumer is confirmed.
        if (consumer.Lag > lagCritical)
        {
            return new PipelineStageHealth(
                stage, HealthState.Down.ToWire(), true,
                consumer.Group, consumer.ActiveMembers, consumer.Lag,
                service.LastProcessedAt, Freshness.Stalled, HealthReasons.LagCritical);
        }

        if (consumer.Lag > lagWarning)
        {
            return new PipelineStageHealth(
                stage, HealthState.Degraded.ToWire(), true,
                consumer.Group, consumer.ActiveMembers, consumer.Lag,
                service.LastProcessedAt, Freshness.Stalled, HealthReasons.LagWarning);
        }

        // 5. Healthy. An idle stage - live consumer, no backlog, nothing arriving - is
        //    HEALTHY with freshness "idle". Absence of input is not a fault: a quiet
        //    tenant must never be reported as broken.
        var freshness = consumer.Lag == 0 && service.LastProcessedAt is null
            ? Freshness.Idle
            : consumer.Lag == 0 ? Freshness.Current : Freshness.Current;

        return new PipelineStageHealth(
            stage, HealthState.Healthy.ToWire(), true,
            consumer.Group, consumer.ActiveMembers, consumer.Lag,
            service.LastProcessedAt, freshness, null);
    }

    public static HealthState Parse(string wire) => wire switch
    {
        "healthy"  => HealthState.Healthy,
        "degraded" => HealthState.Degraded,
        _          => HealthState.Down
    };
}
