namespace OrqentraApi.Health;

/// <summary>Timeouts for the readiness probes. Bound from the "Health" configuration section.</summary>
public sealed class HealthOptions
{
    public int PostgresTimeoutSeconds { get; set; } = 2;
    public int VaultTimeoutSeconds { get; set; } = 2;
    public int ClickHouseTimeoutSeconds { get; set; } = 3;
    public int ReadinessBudgetSeconds { get; set; } = 5;
}

/// <summary>
/// One pipeline stage's static definition: which service to ask, and (for consumer
/// stages) which Kafka consumer group to inspect.
///
/// ConsumerGroup is NULL for orqentra-ingest, which is an HTTP producer with no consumer
/// group at all. The evaluator uses that null to decide whether Kafka metrics apply.
/// Group names are configured, never derived from the stage name: the store stage's group
/// is "orqentra-store-normalized", which no naming convention would have produced.
/// </summary>
public sealed class PipelineStageOptions
{
    public string Stage { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public string? ConsumerGroup { get; set; }
}

public sealed class PlatformHealthOptions
{
    /// <summary>Kafka bootstrap servers used ONLY for platform telemetry, never for readiness.</summary>
    public string KafkaBootstrapServers { get; set; } = "localhost:29092";

    public int KafkaTimeoutSeconds { get; set; } = 5;
    public int ServiceProbeTimeoutSeconds { get; set; } = 3;

    /// <summary>Lag above this is degraded; above LagCriticalThreshold the stage is down.</summary>
    public long LagWarningThreshold { get; set; } = 1000;
    public long LagCriticalThreshold { get; set; } = 10000;

    /// <summary>
    /// Stages in true data-flow order:
    /// ingest -> validate -> resolve -> classify -> enrich -> store
    /// </summary>
    public List<PipelineStageOptions> Stages { get; set; } = new();

    public static List<PipelineStageOptions> DefaultStages() =>
    [
        new() { Stage = "ingest",   BaseUrl = "http://localhost:3001", ConsumerGroup = null },
        new() { Stage = "validate", BaseUrl = "http://localhost:3002", ConsumerGroup = "orqentra-validate" },
        new() { Stage = "resolve",  BaseUrl = "http://localhost:3003", ConsumerGroup = "orqentra-resolve" },
        new() { Stage = "classify", BaseUrl = "http://localhost:3004", ConsumerGroup = "orqentra-classify" },
        new() { Stage = "enrich",   BaseUrl = "http://localhost:3005", ConsumerGroup = "orqentra-enrich" },
        new() { Stage = "store",    BaseUrl = "http://localhost:3006", ConsumerGroup = "orqentra-store-normalized" }
    ];
}
