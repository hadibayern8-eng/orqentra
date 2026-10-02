using System.Text.Json.Serialization;

namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// Generic, source-independent request and result contracts for connector execution.
///
/// NO CREDENTIAL EVER APPEARS HERE. Adapters receive tenant identity and resolve credentials
/// themselves through connectors.credential_ref -> ISecretStore (Vault). A plaintext secret must
/// never become part of a generic contract, because generic contracts are the types most likely to
/// be logged, serialized, or surfaced to a caller. ConnectorContractSafetyTests enforces this by
/// reflecting over every type in this namespace.
///
/// NO Dictionary&lt;string, object&gt; PRIMARY PAYLOAD. Every field below is strongly typed and
/// stable across source systems. Source-specific richness (Odoo's per-model breakdowns, api_mode
/// detection, mock_mode, sync plans) is deliberately NOT projected here — it keeps flowing through
/// the existing Odoo-specific routes and DTOs, which Phase A leaves untouched.
///
/// DELIBERATE OMISSIONS (not oversights): there is no cursor/checkpoint field and no time range on
/// sync. The roadmap allows both concepts "only where supported by the current architecture", and
/// the only existing adapter uses idempotency dedup rather than cursors, and takes no time range on
/// its sync path. Adding either now would be speculation. Backfill DOES take a time range, because
/// the existing implementation genuinely supports one.
/// </summary>
public enum ConnectorOperationStatus
{
    Succeeded,
    PartiallySucceeded,
    Failed,

    /// <summary>Nothing was done because an equivalent run was already in progress.</summary>
    Skipped,
}

public enum ConnectorSyncTrigger
{
    /// <summary>A user asked for it.</summary>
    Manual,

    /// <summary>A timer/scheduler asked for it.</summary>
    Scheduled,
}

public enum ConnectorBackfillMode
{
    /// <summary>Publish only what is verifiably missing downstream. The safe default.</summary>
    RebuildMissing,

    /// <summary>Publish regardless of downstream state. Requires explicit confirmation.</summary>
    ForceRepublish,

    /// <summary>Clear dedup state so the next sync re-ingests. Publishes nothing itself.</summary>
    ResetSyncState,
}

/// <summary>Fields common to every generic operation outcome.</summary>
public abstract record ConnectorOperationOutcome
{
    public required ConnectorOperation Operation { get; init; }
    public required ConnectorOperationStatus Status { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public required DateTimeOffset CompletedAt { get; init; }

    /// <summary>Human-readable summary or failure reason. Never contains credential material.</summary>
    public string? Message { get; init; }

    /// <summary>Non-fatal diagnostics. Empty when there is nothing to report.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record ConnectorTestOutcome : ConnectorOperationOutcome
{
    /// <summary>Version reported by the source system, when it reports one.</summary>
    public string? SourceVersion { get; init; }
}

/// <summary>
/// One thing discovered on the tenant's source instance. "Entity" is deliberately source-neutral:
/// an Odoo model, a database table, an API object, or a stream all map onto it.
/// </summary>
public sealed record ConnectorDiscoveredEntity
{
    /// <summary>
    /// Wire names added in C+1-C2, the first feature to actually put this type on the wire
    /// (<c>GET /v1/connectors/{connectorId}/discovery</c>). Required because ASP.NET Core's
    /// default <c>System.Text.Json</c> policy for <c>AddControllers()</c> is camelCase — this API
    /// registers no <c>AddJsonOptions</c> override — so without an explicit name every property
    /// here would serialize as e.g. <c>recommendedForSync</c> rather than the documented
    /// <c>recommended_for_sync</c>. Matches the sibling C+1-B/C+1-C1 type <c>ConnectorSyncRun</c>,
    /// which already does this for the same reason.
    /// </summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("available")]
    public bool Available { get; init; }

    [JsonPropertyName("accessible")]
    public bool Accessible { get; init; }

    [JsonPropertyName("recommended_for_sync")]
    public bool RecommendedForSync { get; init; }

    /// <summary>Optional grouping the source reports (e.g. a functional domain). Null when ungrouped.</summary>
    [JsonPropertyName("group")]
    public string? Group { get; init; }

    [JsonPropertyName("field_count")]
    public int FieldCount { get; init; }

    /// <summary>
    /// Non-fatal diagnostics specific to this entity (e.g. "required fields missing"). Additive —
    /// C+1. Defaults to an empty collection, never null, matching the same invariant
    /// <see cref="ConnectorOperationOutcome.Warnings"/> already uses.
    /// </summary>
    [JsonPropertyName("warnings")]
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>
    /// Why this entity could not be accessed, when <see cref="Accessible"/> is false. Additive —
    /// C+1. Null when there was no access failure to report.
    /// </summary>
    [JsonPropertyName("access_error")]
    public string? AccessError { get; init; }
}

public sealed record ConnectorDiscoveryOutcome : ConnectorOperationOutcome
{
    public IReadOnlyList<ConnectorDiscoveredEntity> Entities { get; init; } = [];
    public int EntitiesDiscovered { get; init; }
    public int EntitiesRecommendedForSync { get; init; }
    public string? SourceVersion { get; init; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c — OBSERVATIONAL: does the connector's declaration cover the plan this discovery
    /// establishes for the next normal execution? Null when no report applies (a failed or refused discovery — no
    /// coverage result is ever fabricated). Never mutates the declaration, the fence, the connector or its health.
    /// </summary>
    public global::OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageResult? EventTypeCoverage { get; init; }
}

public sealed record ConnectorSyncRequest
{
    public ConnectorSyncTrigger Trigger { get; init; } = ConnectorSyncTrigger.Manual;
}

public sealed record ConnectorSyncOutcome : ConnectorOperationOutcome
{
    /// <summary>Identifier of the recorded run, for correlating with sync history.</summary>
    public Guid RunId { get; init; }

    public int RecordsFetched { get; init; }

    /// <summary>Events handed to the ingest boundary. Never a direct Kafka/ClickHouse write.</summary>
    public int EventsPublished { get; init; }

    public int DuplicatesSkipped { get; init; }
    public int FailedRecords { get; init; }
}

public sealed record ConnectorBackfillRequest
{
    public ConnectorBackfillMode Mode { get; init; } = ConnectorBackfillMode.RebuildMissing;

    /// <summary>Entities to target. Null/empty means "let the adapter decide from its own plan".</summary>
    public IReadOnlyList<string>? Entities { get; init; }

    public DateTimeOffset? From { get; init; }
    public DateTimeOffset? To { get; init; }

    /// <summary>Report what would happen without publishing anything.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// Explicit opt-in required by <see cref="ConnectorBackfillMode.ForceRepublish"/>. Kept in the
    /// generic contract because "a destructive/expensive mode needs deliberate confirmation" is a
    /// framework-level safety property, not an Odoo quirk.
    /// </summary>
    public bool ConfirmForceRepublish { get; init; }
}

/// <summary>
/// Per-unit detail for an operation that processes several logical units and can partially
/// succeed. ADAPTER-AGNOSTIC BY CONSTRUCTION: every field is either an identity, a status, or an
/// event counter this framework already defines at the aggregate level, so a second connector
/// populates the same record for whatever ITS execution unit is.
///
/// <see cref="Key"/> is that unit, named by the adapter — an Odoo model, and for another source
/// system whatever it processes independently. The framework never interprets it, so no source
/// system's vocabulary leaks into the generic contract.
///
/// The counters deliberately reuse the aggregate names on
/// <see cref="ConnectorBackfillOutcome"/>: same meaning, narrower scope. A caller that understands
/// the total already understands the row.
/// </summary>
public sealed record ConnectorOperationItemResult
{
    /// <summary>The adapter's logical execution unit. Never a credential, path or configuration value.</summary>
    public required string Key { get; init; }

    public ConnectorOperationStatus Status { get; init; }

    public int RecordsScanned { get; init; }
    public int EventsMissing { get; init; }
    public int EventsPublished { get; init; }
    public int EventsAlreadyPresent { get; init; }
    public int FailedRecords { get; init; }

    /// <summary>
    /// Start of the window this unit was actually processed from, when the adapter derived one
    /// rather than being given it. Null means "no prior position — everything in range".
    /// </summary>
    public DateTimeOffset? DetectedFrom { get; init; }

    /// <summary>
    /// Safe, already-sanitised failure text for this unit, or null. Adapters must not place
    /// credentials, secrets, connection strings or configuration values here.
    /// </summary>
    public string? Error { get; init; }
}

public sealed record ConnectorBackfillOutcome : ConnectorOperationOutcome
{
    public ConnectorBackfillMode Mode { get; init; }
    public bool DryRun { get; init; }
    public int RecordsScanned { get; init; }
    public int EventsMissing { get; init; }
    public int EventsPublished { get; init; }
    public int EventsAlreadyPresent { get; init; }
    public int FailedRecords { get; init; }

    /// <summary>
    /// Per-unit breakdown. EMPTY IS VALID and means the adapter reported totals only — callers
    /// must render the aggregate without it rather than treating absence as zero work.
    /// </summary>
    public IReadOnlyList<ConnectorOperationItemResult> ItemResults { get; init; } = [];
}

public sealed record ConnectorHealthSnapshot : ConnectorOperationOutcome
{
    /// <summary>healthy | degraded | failed | disabled — the values connectors.health_status allows.</summary>
    public required string HealthStatus { get; init; }

    public DateTimeOffset? LastSuccessfulSyncAt { get; init; }
    public string? LastErrorMessage { get; init; }
    public DateTimeOffset? LastErrorAt { get; init; }
    public int ConsecutiveFailures { get; init; }
    public int EventsIngestedToday { get; init; }
}
