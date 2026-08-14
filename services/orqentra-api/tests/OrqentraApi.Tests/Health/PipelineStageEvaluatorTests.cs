using FluentAssertions;
using OrqentraApi.Health;
using OrqentraApi.Health.Platform;
using Xunit;

namespace OrqentraApi.Tests.Health;

/// <summary>
/// The pipeline decision matrix. Pure logic, no I/O, so every branch is exercised
/// deterministically - including the failure that actually occurred in this environment.
/// </summary>
public sealed class PipelineStageEvaluatorTests
{
    private const long Warn = 1000;
    private const long Critical = 10000;

    private static ServiceStatus Up(DateTimeOffset? lastProcessed = null, bool? redis = null)
        => new(Reachable: true, Ready: true, lastProcessed, KafkaConnected: true, RedisConnected: redis);

    private static PipelineStageHealth Eval(ServiceStatus svc, ConsumerGroupState? consumer, string stage = "validate")
        => PipelineStageEvaluator.Evaluate(stage, svc, consumer, Warn, Critical);

    // ─── THE CRITICAL CASE ────────────────────────────────────────────────────
    // A consumer group with no members reports lag 0 because nothing commits offsets.
    // This is exactly how validate and resolve sat dead while every container
    // healthcheck stayed green. It must never read as healthy.

    [Fact]
    public void ZeroActiveMembers_WithZeroLag_IsNotHealthy()
    {
        var result = Eval(Up(), new ConsumerGroupState("orqentra-validate", ActiveMembers: 0, Lag: 0));

        result.Status.Should().Be("down");
        result.Status.Should().NotBe("healthy");
        result.Reason.Should().Be(HealthReasons.NoActiveConsumer);
        result.ActiveMembers.Should().Be(0);
        result.Lag.Should().Be(0);
    }

    [Fact]
    public void ZeroActiveMembers_IsDown_EvenWhenServiceHttpIsPerfectlyHealthy()
    {
        // Service reachable AND ready - the container healthcheck would be green.
        var result = Eval(Up(DateTimeOffset.UtcNow), new ConsumerGroupState("orqentra-resolve", 0, 0), "resolve");

        result.ServiceReachable.Should().BeTrue();
        result.Status.Should().Be("down");
        result.Reason.Should().Be(HealthReasons.NoActiveConsumer);
    }

    // ─── healthy paths ────────────────────────────────────────────────────────

    [Fact]
    public void ActiveConsumer_WithZeroLag_IsHealthy()
    {
        var result = Eval(Up(DateTimeOffset.UtcNow), new ConsumerGroupState("orqentra-validate", 1, 0));

        result.Status.Should().Be("healthy");
        result.Reason.Should().BeNull();
        result.ActiveMembers.Should().Be(1);
    }

    [Fact]
    public void IdlePipeline_ActiveConsumer_NoLag_NoRecentEvents_IsHealthyAndIdle()
    {
        // A quiet tenant is not a broken tenant. Absence of input must never be a fault.
        var result = Eval(Up(lastProcessed: null), new ConsumerGroupState("orqentra-validate", 1, 0));

        result.Status.Should().Be("healthy");
        result.FreshnessState.Should().Be(Freshness.Idle);
        result.Reason.Should().BeNull();
    }

    [Fact]
    public void LagAtWarningThreshold_IsStillHealthy()
    {
        var result = Eval(Up(), new ConsumerGroupState("orqentra-validate", 1, Warn));
        result.Status.Should().Be("healthy");
    }

    // ─── lag thresholds ───────────────────────────────────────────────────────

    [Fact]
    public void LagAboveWarning_IsDegraded()
    {
        var result = Eval(Up(), new ConsumerGroupState("orqentra-validate", 1, Warn + 1));

        result.Status.Should().Be("degraded");
        result.Reason.Should().Be(HealthReasons.LagWarning);
    }

    [Fact]
    public void LagAboveCritical_IsDown()
    {
        var result = Eval(Up(), new ConsumerGroupState("orqentra-validate", 1, Critical + 1));

        result.Status.Should().Be("down");
        result.Reason.Should().Be(HealthReasons.LagCritical);
    }

    [Fact]
    public void MembershipIsCheckedBeforeLag()
    {
        // Zero members AND huge lag: the actionable cause is the missing consumer.
        var result = Eval(Up(), new ConsumerGroupState("orqentra-validate", 0, Critical * 10));
        result.Reason.Should().Be(HealthReasons.NoActiveConsumer);
    }

    // ─── service reachability ─────────────────────────────────────────────────

    [Fact]
    public void UnreachableService_IsDown_AndReportsNoFabricatedMetrics()
    {
        var svc = new ServiceStatus(Reachable: false, Ready: false, null, null, null);
        var result = Eval(svc, new ConsumerGroupState("orqentra-validate", 5, 0));

        result.Status.Should().Be("down");
        result.ServiceReachable.Should().BeFalse();
        result.Reason.Should().Be(HealthReasons.Unreachable);
        result.ActiveMembers.Should().BeNull("metrics must not be invented for an unreachable stage");
        result.Lag.Should().BeNull();
    }

    [Fact]
    public void ReachableButNotReadyService_IsDown()
    {
        var svc = new ServiceStatus(Reachable: true, Ready: false, null, null, null);
        var result = Eval(svc, new ConsumerGroupState("orqentra-validate", 1, 0));

        result.Status.Should().Be("down");
        result.Reason.Should().Be(HealthReasons.ServiceUnhealthy);
    }

    // ─── ingest: producer-only, no consumer group ─────────────────────────────

    [Fact]
    public void IngestHasNoConsumerGroup_AndNoFabricatedConsumerMetrics()
    {
        var result = PipelineStageEvaluator.Evaluate("ingest", Up(DateTimeOffset.UtcNow), consumer: null, Warn, Critical);

        result.Status.Should().Be("healthy");
        result.ConsumerGroup.Should().BeNull();
        result.ActiveMembers.Should().BeNull("ingest is an HTTP producer - zero would be a lie");
        result.Lag.Should().BeNull();
    }

    [Fact]
    public void IngestUnreachable_IsDown()
    {
        var svc = new ServiceStatus(false, false, null, null, null);
        var result = PipelineStageEvaluator.Evaluate("ingest", svc, consumer: null, Warn, Critical);

        result.Status.Should().Be("down");
        result.ActiveMembers.Should().BeNull();
    }

    // ─── real group names are configured, never derived ───────────────────────

    [Fact]
    public void StoreStageUsesItsRealConsumerGroupName()
    {
        var stages = PlatformHealthOptions.DefaultStages();
        var store = stages.Single(s => s.Stage == "store");

        // Deriving the group from the stage name would produce "orqentra-store" and
        // silently monitor a group that does not exist.
        store.ConsumerGroup.Should().Be("orqentra-store-normalized");
    }

    [Fact]
    public void DefaultStagesAreInTrueDataFlowOrder()
    {
        PlatformHealthOptions.DefaultStages().Select(s => s.Stage)
            .Should().ContainInOrder("ingest", "validate", "resolve", "classify", "enrich", "store");
    }

    [Fact]
    public void OnlyIngestLacksAConsumerGroup()
    {
        var stages = PlatformHealthOptions.DefaultStages();
        stages.Where(s => s.ConsumerGroup is null).Select(s => s.Stage).Should().Equal("ingest");
    }

    // ─── no secret leakage ────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 50000)]
    [InlineData(3, 0)]
    public void ReasonsAlwaysComeFromTheFixedVocabulary(int members, long lag)
    {
        var result = Eval(Up(), new ConsumerGroupState("orqentra-validate", members, lag));

        if (result.Reason is not null)
        {
            HealthReasons.Sanitize(result.Reason).Should().Be(result.Reason,
                "every emitted reason must already be a known safe code");
        }
    }
}
