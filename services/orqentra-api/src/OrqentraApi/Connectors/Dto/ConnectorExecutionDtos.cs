using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Dto;

/// <summary>
/// HTTP-facing shapes for the generic instance-addressed execution routes.
///
/// WHY THESE EXIST RATHER THAN BINDING THE FRAMEWORK CONTRACTS DIRECTLY
/// This is a SERIALIZATION concern, not a second source of truth. The framework contracts carry no
/// JSON attributes, and this API is snake_case throughout; binding them directly would either
/// produce PascalCase payloads or push HTTP concerns into the execution contracts. Each DTO below
/// maps to/from exactly one framework type and adds no field the framework does not already model.
///
/// NOTHING HERE CAN OVERRIDE TENANT, INSTANCE, OR ADAPTER IDENTITY. There is deliberately no
/// organization_id, connector_id, source_system or actor field on any REQUEST: the organization
/// comes from the validated JWT, the connector from the route, the adapter from the connector's
/// persisted source_system, and the actor from the authenticated principal. A client chooses the
/// connector INSTANCE (by route) and nothing else.
/// </summary>
public sealed class ConnectorBackfillRequestDto
{
    /// <summary>rebuild_missing | force_republish | reset_sync_state.</summary>
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "rebuild_missing";

    /// <summary>Entities to target. Null/empty lets the adapter decide from its own plan.</summary>
    [JsonPropertyName("entities")]
    public IReadOnlyList<string>? Entities { get; init; }

    [JsonPropertyName("from")]
    public DateTimeOffset? From { get; init; }

    [JsonPropertyName("to")]
    public DateTimeOffset? To { get; init; }

    [JsonPropertyName("dry_run")]
    public bool DryRun { get; init; }

    /// <summary>Required by force_republish. A destructive/expensive mode needs deliberate opt-in.</summary>
    [JsonPropertyName("confirm_force_republish")]
    public bool ConfirmForceRepublish { get; init; }

    /// <summary>
    /// Throws <see cref="ArgumentException"/> (→ 400) for an unrecognised mode rather than
    /// defaulting, so a typo can never silently become the safe-sounding default and run something
    /// the caller did not ask for.
    /// </summary>
    public ConnectorBackfillRequest ToContract() => new()
    {
        Mode = Mode switch
        {
            "rebuild_missing" => ConnectorBackfillMode.RebuildMissing,
            "force_republish" => ConnectorBackfillMode.ForceRepublish,
            "reset_sync_state" => ConnectorBackfillMode.ResetSyncState,
            _ => throw new ArgumentException(
                $"Unknown backfill mode '{Mode}'. Supported: rebuild_missing, force_republish, " +
                "reset_sync_state."),
        },
        Entities = Entities,
        From = From,
        To = To,
        DryRun = DryRun,
        ConfirmForceRepublish = ConfirmForceRepublish,
    };
}

/// <summary>Fields every generic execution response carries. Mirrors ConnectorOperationOutcome.</summary>
public abstract class ConnectorOperationResponse
{
    [JsonPropertyName("connector_id")]
    public Guid ConnectorId { get; init; }

    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = "";

    [JsonPropertyName("operation")]
    public string Operation { get; init; } = "";

    /// <summary>succeeded | partially_succeeded | failed | skipped.</summary>
    [JsonPropertyName("status")]
    public string Status { get; init; } = "";

    [JsonPropertyName("started_at")]
    public DateTimeOffset StartedAt { get; init; }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset CompletedAt { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }

    [JsonPropertyName("warnings")]
    public IReadOnlyList<string> Warnings { get; init; } = [];

    private protected static string Describe(ConnectorOperation operation) => operation switch
    {
        ConnectorOperation.TestConnection => "test_connection",
        ConnectorOperation.Discovery => "discovery",
        ConnectorOperation.Sync => "sync",
        ConnectorOperation.Backfill => "backfill",
        ConnectorOperation.Health => "health",
        _ => operation.ToString().ToLowerInvariant(),
    };

    private protected static string Describe(ConnectorOperationStatus status) => status switch
    {
        ConnectorOperationStatus.Succeeded => "succeeded",
        ConnectorOperationStatus.PartiallySucceeded => "partially_succeeded",
        ConnectorOperationStatus.Failed => "failed",
        ConnectorOperationStatus.Skipped => "skipped",
        _ => status.ToString().ToLowerInvariant(),
    };
}

public sealed class ConnectorTestConnectionResponse : ConnectorOperationResponse
{
    [JsonPropertyName("source_version")]
    public string? SourceVersion { get; init; }

    public static ConnectorTestConnectionResponse From(
        Guid connectorId, string sourceSystem, ConnectorTestOutcome outcome) => new()
    {
        ConnectorId = connectorId,
        SourceSystem = sourceSystem,
        Operation = Describe(outcome.Operation),
        Status = Describe(outcome.Status),
        StartedAt = outcome.StartedAt,
        CompletedAt = outcome.CompletedAt,
        Message = outcome.Message,
        Warnings = outcome.Warnings,
        SourceVersion = outcome.SourceVersion,
    };
}

public sealed class ConnectorDiscoveredEntityResponse
{
    [JsonPropertyName("name")]           public string Name { get; init; } = "";
    [JsonPropertyName("available")]      public bool Available { get; init; }
    [JsonPropertyName("accessible")]     public bool Accessible { get; init; }
    [JsonPropertyName("recommended_for_sync")] public bool RecommendedForSync { get; init; }
    [JsonPropertyName("group")]          public string? Group { get; init; }
    [JsonPropertyName("field_count")]    public int FieldCount { get; init; }
}

public sealed class ConnectorDiscoveryResponse : ConnectorOperationResponse
{
    [JsonPropertyName("entities")]
    public IReadOnlyList<ConnectorDiscoveredEntityResponse> Entities { get; init; } = [];

    [JsonPropertyName("entities_discovered")]
    public int EntitiesDiscovered { get; init; }

    [JsonPropertyName("entities_recommended_for_sync")]
    public int EntitiesRecommendedForSync { get; init; }

    [JsonPropertyName("source_version")]
    public string? SourceVersion { get; init; }

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c — OBSERVATIONAL: is the plan this discovery establishes for the next normal run covered
    /// by the connector's declaration? Null when no report applies (a failed discovery). Carries only a closed status and
    /// approved catalog identifiers — never a model, field, configuration, credential or fence generation.
    /// </summary>
    [JsonPropertyName("event_type_coverage")]
    public ConnectorEventTypeCoverageResponse? EventTypeCoverage { get; init; }

    public static ConnectorDiscoveryResponse From(
        Guid connectorId, string sourceSystem, ConnectorDiscoveryOutcome outcome) => new()
    {
        ConnectorId = connectorId,
        SourceSystem = sourceSystem,
        Operation = Describe(outcome.Operation),
        Status = Describe(outcome.Status),
        StartedAt = outcome.StartedAt,
        CompletedAt = outcome.CompletedAt,
        Message = outcome.Message,
        Warnings = outcome.Warnings,
        EntitiesDiscovered = outcome.EntitiesDiscovered,
        EntitiesRecommendedForSync = outcome.EntitiesRecommendedForSync,
        SourceVersion = outcome.SourceVersion,
        EventTypeCoverage = ConnectorEventTypeCoverageResponse.From(outcome.EventTypeCoverage),
        Entities = outcome.Entities.Select(e => new ConnectorDiscoveredEntityResponse
        {
            Name = e.Name,
            Available = e.Available,
            Accessible = e.Accessible,
            RecommendedForSync = e.RecommendedForSync,
            Group = e.Group,
            FieldCount = e.FieldCount,
        }).ToList(),
    };
}

public sealed class ConnectorSyncResponse : ConnectorOperationResponse
{
    [JsonPropertyName("run_id")]             public Guid RunId { get; init; }
    [JsonPropertyName("records_fetched")]    public int RecordsFetched { get; init; }
    [JsonPropertyName("events_published")]   public int EventsPublished { get; init; }
    [JsonPropertyName("duplicates_skipped")] public int DuplicatesSkipped { get; init; }
    [JsonPropertyName("failed_records")]     public int FailedRecords { get; init; }

    public static ConnectorSyncResponse From(
        Guid connectorId, string sourceSystem, ConnectorSyncOutcome outcome) => new()
    {
        ConnectorId = connectorId,
        SourceSystem = sourceSystem,
        Operation = Describe(outcome.Operation),
        Status = Describe(outcome.Status),
        StartedAt = outcome.StartedAt,
        CompletedAt = outcome.CompletedAt,
        Message = outcome.Message,
        Warnings = outcome.Warnings,
        RunId = outcome.RunId,
        RecordsFetched = outcome.RecordsFetched,
        EventsPublished = outcome.EventsPublished,
        DuplicatesSkipped = outcome.DuplicatesSkipped,
        FailedRecords = outcome.FailedRecords,
    };
}

/// <summary>
/// Wire form of <see cref="ConnectorOperationItemResult"/>. Source-agnostic: `key` is whatever the
/// adapter calls its execution unit, and nothing here is specific to any one connector.
/// </summary>
public sealed class ConnectorOperationItemResultDto
{
    [JsonPropertyName("key")]                    public string Key { get; init; } = "";
    [JsonPropertyName("status")]                 public string Status { get; init; } = "";
    [JsonPropertyName("records_scanned")]        public int RecordsScanned { get; init; }
    [JsonPropertyName("events_missing")]         public int EventsMissing { get; init; }
    [JsonPropertyName("events_published")]       public int EventsPublished { get; init; }
    [JsonPropertyName("events_already_present")] public int EventsAlreadyPresent { get; init; }
    [JsonPropertyName("failed_records")]         public int FailedRecords { get; init; }
    [JsonPropertyName("detected_from")]          public DateTimeOffset? DetectedFrom { get; init; }
    [JsonPropertyName("error")]                  public string? Error { get; init; }

    public static ConnectorOperationItemResultDto From(ConnectorOperationItemResult item) => new()
    {
        Key = item.Key,
        Status = Describe(item.Status),
        RecordsScanned = item.RecordsScanned,
        EventsMissing = item.EventsMissing,
        EventsPublished = item.EventsPublished,
        EventsAlreadyPresent = item.EventsAlreadyPresent,
        FailedRecords = item.FailedRecords,
        DetectedFrom = item.DetectedFrom,
        Error = item.Error,
    };

    // Same vocabulary as the operation-level status, so a row and its total never disagree.
    private static string Describe(ConnectorOperationStatus status) => status switch
    {
        ConnectorOperationStatus.Succeeded => "succeeded",
        ConnectorOperationStatus.PartiallySucceeded => "partially_succeeded",
        ConnectorOperationStatus.Failed => "failed",
        ConnectorOperationStatus.Skipped => "skipped",
        _ => status.ToString().ToLowerInvariant(),
    };
}

public sealed class ConnectorBackfillResponse : ConnectorOperationResponse
{
    [JsonPropertyName("mode")]                   public string Mode { get; init; } = "";
    [JsonPropertyName("dry_run")]                public bool DryRun { get; init; }
    [JsonPropertyName("records_scanned")]        public int RecordsScanned { get; init; }
    [JsonPropertyName("events_missing")]         public int EventsMissing { get; init; }
    [JsonPropertyName("events_published")]       public int EventsPublished { get; init; }
    [JsonPropertyName("events_already_present")] public int EventsAlreadyPresent { get; init; }
    [JsonPropertyName("failed_records")]         public int FailedRecords { get; init; }

    /// <summary>
    /// Per-unit breakdown, or empty when the adapter reported totals only. The aggregate above is
    /// always authoritative — this is detail, never a replacement for it.
    /// </summary>
    [JsonPropertyName("item_results")]
    public IReadOnlyList<ConnectorOperationItemResultDto> ItemResults { get; init; } = [];

    public static ConnectorBackfillResponse From(
        Guid connectorId, string sourceSystem, ConnectorBackfillOutcome outcome) => new()
    {
        ConnectorId = connectorId,
        SourceSystem = sourceSystem,
        Operation = Describe(outcome.Operation),
        Status = Describe(outcome.Status),
        StartedAt = outcome.StartedAt,
        CompletedAt = outcome.CompletedAt,
        Message = outcome.Message,
        Warnings = outcome.Warnings,
        Mode = outcome.Mode switch
        {
            ConnectorBackfillMode.RebuildMissing => "rebuild_missing",
            ConnectorBackfillMode.ForceRepublish => "force_republish",
            ConnectorBackfillMode.ResetSyncState => "reset_sync_state",
            _ => outcome.Mode.ToString().ToLowerInvariant(),
        },
        DryRun = outcome.DryRun,
        RecordsScanned = outcome.RecordsScanned,
        EventsMissing = outcome.EventsMissing,
        EventsPublished = outcome.EventsPublished,
        EventsAlreadyPresent = outcome.EventsAlreadyPresent,
        FailedRecords = outcome.FailedRecords,
        ItemResults = [.. outcome.ItemResults.Select(ConnectorOperationItemResultDto.From)],
    };
}

/// <summary>
/// RUNTIME EVENT-TYPE H1c — the discovery route's observational coverage report.
///
/// <c>status</c>: <c>covered</c> | <c>incomplete</c> (some producible type is not declared; the next sync will be
/// refused until the declaration is widened) | <c>declaration_unusable</c> | <c>undeterminable</c> (the plan could not be
/// derived from the discovered facts). <c>missing_event_types</c> is the ordinal-sorted list for <c>incomplete</c> and
/// empty otherwise. Discovery never widens the declaration on the operator's behalf.
/// </summary>
public sealed class ConnectorEventTypeCoverageResponse
{
    public const string Covered = "covered";
    public const string Incomplete = "incomplete";
    public const string DeclarationUnusable = "declaration_unusable";
    public const string Undeterminable = "undeterminable";

    [JsonPropertyName("status")]
    public string Status { get; init; } = "";

    [JsonPropertyName("missing_event_types")]
    public IReadOnlyList<string> MissingEventTypes { get; init; } = [];

    public static ConnectorEventTypeCoverageResponse? From(
        OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageResult? result) => result is null
        ? null
        : new ConnectorEventTypeCoverageResponse
        {
            Status = result.Outcome switch
            {
                OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageOutcome.Covered => Covered,
                OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageOutcome.MissingDeclarationTypes => Incomplete,
                OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageOutcome.UnusableDeclaration => DeclarationUnusable,
                OrqentraApi.Connectors.Framework.EventTypeCoverage.EventTypeCoverageOutcome.UnableToDetermineCoverage => Undeterminable,
                _ => throw new ArgumentOutOfRangeException(nameof(result)),
            },
            // Already ordinal-sorted by the H1a authority; re-sorted here so the wire order is a property of the DTO.
            MissingEventTypes = result.MissingEventTypes.Order(StringComparer.Ordinal).ToArray(),
        };
}
