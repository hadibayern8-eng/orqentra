using System.Text.Json.Serialization;

namespace OrqentraApi.Health;

/// <summary>
/// Three-state health used by both readiness and platform health.
/// Ordered by severity so a rollup can take the worst value.
/// </summary>
public enum HealthState
{
    Healthy = 0,
    Degraded = 1,
    Down = 2
}

/// <summary>
/// Fixed reason vocabulary. Health responses NEVER carry exception text, hosts, ports,
/// connection strings, credentials, tokens or Vault paths - only these codes, so a
/// response can be shown to an operator without leaking infrastructure detail.
/// </summary>
public static class HealthReasons
{
    public const string Unreachable      = "unreachable";
    public const string Timeout          = "timeout";
    public const string AuthFailed       = "auth_failed";
    public const string Sealed           = "sealed";
    public const string Uninitialized    = "uninitialized";
    public const string QueryFailed      = "query_failed";
    public const string NotConfigured    = "not_configured";
    public const string NoActiveConsumer = "no_active_consumer";
    public const string LagWarning       = "lag_above_warning";
    public const string LagCritical      = "lag_above_critical";
    public const string ServiceUnhealthy = "service_unhealthy";

    // Connector Scheduler Identity (SI-3): the scheduler identity's closed reasons, beside the shared ones above.
    public const string Pending          = "pending";
    public const string WrongIdentity    = "wrong_identity";
    public const string PostureMismatch  = "posture_mismatch";

    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        Unreachable, Timeout, AuthFailed, Sealed, Uninitialized, QueryFailed,
        NotConfigured, NoActiveConsumer, LagWarning, LagCritical, ServiceUnhealthy,
        Pending, WrongIdentity, PostureMismatch,
    };

    /// <summary>Defence in depth: anything not in the vocabulary collapses to a generic code.</summary>
    public static string Sanitize(string? reason)
        => reason is not null && Allowed.Contains(reason) ? reason : QueryFailed;
}

/// <summary>Freshness of a pipeline stage. `idle` is explicitly NOT a failure.</summary>
public static class Freshness
{
    public const string Current = "current";
    public const string Idle    = "idle";
    public const string Stalled = "stalled";
}

public sealed record ComponentHealth(
    [property: JsonPropertyName("component")] string Component,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("latency_ms")] long? LatencyMs = null,
    [property: JsonPropertyName("reason")] string? Reason = null);

public sealed record ReadinessCheck(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("duration_ms")] long DurationMs,
    [property: JsonPropertyName("reason")] string? Reason = null);

public sealed record ReadinessResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("checks")] IReadOnlyList<ReadinessCheck> Checks,
    [property: JsonPropertyName("timestamp")] DateTimeOffset Timestamp);

/// <summary>
/// One pipeline stage. Consumer fields are NULLABLE on purpose: orqentra-ingest is an
/// HTTP producer with no Kafka consumer group, so fabricating active_members/lag for it
/// would be a lie. Null means "not applicable", not "zero".
/// </summary>
public sealed record PipelineStageHealth(
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("service_reachable")] bool ServiceReachable,
    [property: JsonPropertyName("consumer_group")] string? ConsumerGroup,
    [property: JsonPropertyName("active_members")] int? ActiveMembers,
    [property: JsonPropertyName("lag")] long? Lag,
    [property: JsonPropertyName("last_processed_at")] DateTimeOffset? LastProcessedAt,
    [property: JsonPropertyName("freshness")] string? FreshnessState,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record PlatformHealthResponse(
    [property: JsonPropertyName("overall")] string Overall,
    [property: JsonPropertyName("infrastructure")] IReadOnlyList<ComponentHealth> Infrastructure,
    [property: JsonPropertyName("pipeline")] IReadOnlyList<PipelineStageHealth> Pipeline,
    [property: JsonPropertyName("checked_at")] DateTimeOffset CheckedAt);

public sealed record PlatformHealthSummaryResponse(
    [property: JsonPropertyName("overall")] string Overall,
    [property: JsonPropertyName("infrastructure")] IReadOnlyList<ComponentHealth> Infrastructure,
    [property: JsonPropertyName("pipeline")] IReadOnlyList<ComponentHealth> Pipeline,
    [property: JsonPropertyName("checked_at")] DateTimeOffset CheckedAt);

public static class HealthStateExtensions
{
    public static string ToWire(this HealthState s) => s switch
    {
        HealthState.Healthy  => "healthy",
        HealthState.Degraded => "degraded",
        _                    => "down"
    };

    public static HealthState Worst(this IEnumerable<HealthState> states)
    {
        var worst = HealthState.Healthy;
        foreach (var s in states) { if (s > worst) worst = s; }
        return worst;
    }
}
