using FluentAssertions;
using OrqentraApi.Health;
using OrqentraApi.Health.Platform;
using Xunit;

namespace OrqentraApi.Tests.Health;

/// <summary>Deterministic rollup rules from infrastructure + pipeline to one overall state.</summary>
public sealed class PlatformRollupTests
{
    private static ComponentHealth Infra(string name, HealthState state, string? reason = null)
        => new(name, state.ToWire(), null, reason);

    private static PipelineStageHealth Stage(string name, HealthState state)
        => new(name, state.ToWire(), true, null, null, null, null, null, null);

    private static IReadOnlyList<ComponentHealth> AllInfraHealthy() =>
    [
        Infra("postgres", HealthState.Healthy),
        Infra("vault", HealthState.Healthy),
        Infra("clickhouse", HealthState.Healthy),
        Infra("kafka", HealthState.Healthy),
        Infra("redis", HealthState.Healthy)
    ];

    private static IReadOnlyList<PipelineStageHealth> AllStagesHealthy() =>
        new[] { "ingest", "validate", "resolve", "classify", "enrich", "store" }
            .Select(s => Stage(s, HealthState.Healthy)).ToList();

    [Fact]
    public void EverythingHealthy_IsHealthy()
        => PlatformHealthService.Rollup(AllInfraHealthy(), AllStagesHealthy())
            .Should().Be(HealthState.Healthy);

    [Theory]
    [InlineData("postgres")]
    [InlineData("clickhouse")]
    [InlineData("kafka")]
    public void CriticalInfrastructureDown_IsOverallDown(string component)
    {
        var infra = AllInfraHealthy().Select(c =>
            c.Component == component ? Infra(component, HealthState.Down, HealthReasons.Unreachable) : c).ToList();

        PlatformHealthService.Rollup(infra, AllStagesHealthy()).Should().Be(HealthState.Down);
    }

    [Fact]
    public void VaultUnreachable_IsOverallDown()
    {
        var infra = AllInfraHealthy()
            .Select(c => c.Component == "vault" ? Infra("vault", HealthState.Down, HealthReasons.Unreachable) : c)
            .ToList();

        PlatformHealthService.Rollup(infra, AllStagesHealthy()).Should().Be(HealthState.Down);
    }

    [Fact]
    public void VaultSealed_IsDegraded_NotDown()
    {
        // Sealed is a specific, recoverable operator action - the platform still serves
        // every non-credential operation, so it must not read as a full outage.
        var infra = AllInfraHealthy()
            .Select(c => c.Component == "vault" ? Infra("vault", HealthState.Degraded, HealthReasons.Sealed) : c)
            .ToList();

        PlatformHealthService.Rollup(infra, AllStagesHealthy()).Should().Be(HealthState.Degraded);
    }

    [Fact]
    public void RedisDegraded_IsDegraded()
    {
        var infra = AllInfraHealthy()
            .Select(c => c.Component == "redis" ? Infra("redis", HealthState.Degraded, HealthReasons.Unreachable) : c)
            .ToList();

        PlatformHealthService.Rollup(infra, AllStagesHealthy()).Should().Be(HealthState.Degraded);
    }

    [Fact]
    public void SinglePipelineStageDown_IsDegraded_NotDown()
    {
        var stages = AllStagesHealthy().Select(s =>
            s.Stage == "validate" ? Stage("validate", HealthState.Down) : s).ToList();

        PlatformHealthService.Rollup(AllInfraHealthy(), stages).Should().Be(HealthState.Degraded);
    }

    [Fact]
    public void TwoStagesDown_StillDegraded_ChainPartiallyUsable()
    {
        var down = new[] { "validate", "resolve" };
        var stages = AllStagesHealthy().Select(s =>
            down.Contains(s.Stage) ? Stage(s.Stage, HealthState.Down) : s).ToList();

        PlatformHealthService.Rollup(AllInfraHealthy(), stages).Should().Be(HealthState.Degraded);
    }

    [Fact]
    public void EveryStageDown_IsOverallDown()
    {
        var stages = AllStagesHealthy().Select(s => Stage(s.Stage, HealthState.Down)).ToList();
        PlatformHealthService.Rollup(AllInfraHealthy(), stages).Should().Be(HealthState.Down);
    }

    [Fact]
    public void StageDegraded_IsDegraded()
    {
        var stages = AllStagesHealthy().Select(s =>
            s.Stage == "enrich" ? Stage("enrich", HealthState.Degraded) : s).ToList();

        PlatformHealthService.Rollup(AllInfraHealthy(), stages).Should().Be(HealthState.Degraded);
    }
}
