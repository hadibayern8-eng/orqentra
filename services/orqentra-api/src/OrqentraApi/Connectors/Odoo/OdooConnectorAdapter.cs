using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// Exposes the existing, working Odoo connector through the generic
/// <see cref="IConnectorAdapter"/> execution contract.
///
/// THIS IS A TRANSLATION LAYER, NOT A REWRITE. Every operation delegates to the Odoo service that
/// already owns it and then projects the Odoo-shaped result onto the generic contract. No Odoo
/// behaviour, persistence, route, credential path, or ingest path changes because this class
/// exists. Deliberately:
///
///   - OdooConnectorService, OdooDiscoveryService and OdooBackfillService keep their current
///     responsibilities. None of them was widened to satisfy one large interface; this adapter
///     composes the three instead, which is why it takes all three as dependencies.
///   - The Odoo-specific routes under /v1/connectors/odoo/* still call those services DIRECTLY and
///     still return the rich Odoo DTOs (per-model breakdowns, api_mode detection, mock_mode, sync
///     plans). They do not go through this adapter, so their responses are byte-for-byte unchanged.
///   - Odoo detail with no generic meaning is not invented into the generic contract. Where it
///     matters operationally (mock mode, discovery errors) it surfaces through the generic
///     Warnings/Message diagnostics that already exist for exactly that purpose.
///
/// Scoped, like the services it delegates to, and stateless: the tenant arrives per call in a
/// <see cref="ConnectorExecutionContext"/> and is never cached on the instance.
/// </summary>
public sealed class OdooConnectorAdapter(
    IOdooConnectorService odooService,
    IOdooDiscoveryService discoveryService,
    IOdooBackfillService backfillService) : ConnectorAdapterBase
{
    /// <summary>
    /// The canonical persisted identity. Must stay exactly "odoo": OdooConnectorService,
    /// OdooBackfillService and OdooSchedulerService all select the connector with
    /// <c>SourceSystem == "odoo"</c>, and the live connectors row holds that literal.
    /// </summary>
    public const string OdooSourceSystem = "odoo";

    /// <summary>
    /// Capabilities reflect what the Odoo implementation actually does today:
    ///   TestConnection  — TestConnectionAsync, produces no events.
    ///   Discovery       — RunDiscoveryAsync, enumerates models/fields/modules.
    ///   Sync            — SyncNowAsync.
    ///   IncrementalSync — that sync dedups on (record id, write_date), so repeat runs move only
    ///                     new/changed records.
    ///   Backfill        — RunBackfillAsync.
    ///   Polling         — transport_mode is "polling" and OdooSchedulerService drives it.
    ///
    /// Webhook and GrpcStreaming are NOT declared: Odoo has no inbound webhook receiver and no
    /// streaming transport here. Declaring them would be a claim the code cannot honour.
    /// </summary>
    public override ConnectorAdapterDescriptor Descriptor { get; } = new()
    {
        SourceSystem = OdooSourceSystem,
        ConnectorType = "erp",
        Capabilities =
            ConnectorCapabilities.TestConnection
            | ConnectorCapabilities.Discovery
            | ConnectorCapabilities.Sync
            | ConnectorCapabilities.IncrementalSync
            | ConnectorCapabilities.Backfill
            | ConnectorCapabilities.Polling,
    };

    protected override async Task<ConnectorTestOutcome> TestConnectionCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var result = await odooService.TestConnectionAsync(context.OrganizationId, RequireConnectorId(context), ct);

        // mock_mode has no generic equivalent, but silently dropping it would let a caller read a
        // successful test as proof of real connectivity. It surfaces as a warning instead.
        var warnings = result.MockMode
            ? new[] { "Connector is running in mock mode — no real credential is configured, so this result does not prove connectivity to a live source instance." }
            : [];

        return new ConnectorTestOutcome
        {
            Operation = ConnectorOperation.TestConnection,
            Status = result.Success ? ConnectorOperationStatus.Succeeded : ConnectorOperationStatus.Failed,
            StartedAt = startedAt,
            CompletedAt = result.CheckedAt,
            Message = result.Message,
            SourceVersion = result.OdooVersion,
            Warnings = warnings,
        };
    }

    protected override async Task<ConnectorDiscoveryOutcome> DiscoverCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var snapshot = await discoveryService.RunDiscoveryAsync(context.OrganizationId, RequireConnectorId(context), ct);

        // Odoo groups models by functional domain. Flattened to generic entities, keeping the
        // domain as the generic Group so the grouping is not lost. The mapping itself lives in
        // OdooDiscoveryProjection because the persisted-read path (OdooDiscoveryReadProvider)
        // projects the identical OdooSyncPlanResponse and must not maintain a second copy of it.
        // This route's own wire DTO is unchanged: ConnectorDiscoveredEntityResponse still exposes
        // exactly its six fields, so the projection's Warnings/AccessError never reach this
        // response.
        var entities = OdooDiscoveryProjection.ToGenericEntities(snapshot.SyncPlan);

        return new ConnectorDiscoveryOutcome
        {
            Operation = ConnectorOperation.Discovery,
            Status = MapStatus(snapshot.Status),
            StartedAt = startedAt,
            CompletedAt = snapshot.DiscoveredAt,
            Message = snapshot.Error,
            Entities = entities,
            EntitiesDiscovered = entities.Count,
            EntitiesRecommendedForSync = entities.Count(e => e.RecommendedForSync),
            SourceVersion = snapshot.OdooVersion,
        };
    }

    protected override async Task<ConnectorSyncOutcome> SyncCoreAsync(
        ConnectorExecutionContext context, ConnectorSyncRequest request, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var trigger = request.Trigger == ConnectorSyncTrigger.Scheduled ? "scheduled" : "manual";
        var result = await odooService.SyncNowAsync(context.OrganizationId, RequireConnectorId(context), trigger, ct);

        return new ConnectorSyncOutcome
        {
            Operation = ConnectorOperation.Sync,
            Status = MapStatus(result.Status),
            StartedAt = startedAt,
            CompletedAt = result.CompletedAt,
            Message = result.Error,
            RunId = result.SyncRunId,
            RecordsFetched = result.RecordsFetched,
            EventsPublished = result.EventsDispatched,
            DuplicatesSkipped = result.DuplicatesSkipped,
            FailedRecords = result.FailedRecords,
            Warnings = result.Warnings ?? [],
        };
    }

    protected override async Task<ConnectorBackfillOutcome> BackfillCoreAsync(
        ConnectorExecutionContext context, ConnectorBackfillRequest request, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;

        var odooRequest = new OdooBackfillRequest
        {
            Mode = MapBackfillMode(request.Mode),
            Models = request.Entities,
            // The Odoo contract documents these as ISO-8601 DATES ("2026-01-01") used for
            // write_date scoping, so the date component is what it consumes.
            From = request.From?.ToString("yyyy-MM-dd"),
            To = request.To?.ToString("yyyy-MM-dd"),
            DryRun = request.DryRun,
            ConfirmForceRepublish = request.ConfirmForceRepublish,
        };

        var result = await backfillService.RunBackfillAsync(
            context.OrganizationId, RequireConnectorId(context), odooRequest, context.ActorUserId, ct);

        return new ConnectorBackfillOutcome
        {
            Operation = ConnectorOperation.Backfill,
            Status = MapStatus(result.Status),
            StartedAt = result.StartedAt == default ? startedAt : result.StartedAt,
            CompletedAt = result.CompletedAt,
            Mode = request.Mode,
            DryRun = result.DryRun,
            RecordsScanned = result.TotalRecordsScanned,
            EventsMissing = result.TotalEventsMissing,
            EventsPublished = result.TotalEventsRepublished,
            EventsAlreadyPresent = result.TotalEventsAlreadyPresent,
            FailedRecords = result.TotalFailedRecords,
            Warnings = result.Warnings,

            // Per-MODEL becomes per-ITEM. The Odoo model name is this adapter's execution unit, so
            // it goes in Key and nowhere else — the generic contract stays free of Odoo vocabulary.
            // Only counters, a status and the already-sanitised error travel: no credential, no
            // configuration value, no Vault reference.
            ItemResults = result.Models is null
                ? []
                : [.. result.Models.Select(m => new ConnectorOperationItemResult
                {
                    Key = m.Model,
                    Status = MapModelStatus(m.Status),
                    RecordsScanned = m.RecordsScanned,
                    EventsMissing = m.EventsMissing,
                    EventsPublished = m.EventsRepublished,
                    EventsAlreadyPresent = m.EventsAlreadyPresent,
                    FailedRecords = m.FailedRecords,
                    DetectedFrom = m.DetectedFrom,
                    Error = m.Error,
                })],
        };
    }

    /// <summary>
    /// Odoo's per-model status vocabulary is wider than the generic one: dry_run and cleared are
    /// both "this unit did what was asked without publishing", which is Skipped generically, and
    /// partial_success is the framework's PartiallySucceeded. Mapping explicitly rather than
    /// defaulting means a new Odoo status cannot silently arrive as Succeeded.
    /// </summary>
    private static ConnectorOperationStatus MapModelStatus(string status) => status switch
    {
        "success" => ConnectorOperationStatus.Succeeded,
        "partial_success" => ConnectorOperationStatus.PartiallySucceeded,
        "failed" => ConnectorOperationStatus.Failed,
        "skipped" or "dry_run" or "cleared" => ConnectorOperationStatus.Skipped,
        _ => ConnectorOperationStatus.Skipped,
    };


    protected override async Task<ConnectorHealthSnapshot> GetHealthCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
    {
        var observedAt = DateTimeOffset.UtcNow;
        var connector = await odooService.GetConnectorAsync(context.OrganizationId, RequireConnectorId(context), ct);

        // Same signal the Odoo services raise for a tenant with no connector, so callers that
        // already translate KeyNotFoundException to 404 keep working unchanged.
        if (connector is null)
        {
            throw new KeyNotFoundException(
                $"No Odoo connector registered for organization {context.OrganizationId}");
        }

        var health = connector.Health;

        return new ConnectorHealthSnapshot
        {
            Operation = ConnectorOperation.Health,
            Status = ConnectorOperationStatus.Succeeded,
            StartedAt = observedAt,
            CompletedAt = DateTimeOffset.UtcNow,
            HealthStatus = health.HealthStatus,
            LastSuccessfulSyncAt = health.LastSuccessfulSyncAt,
            LastErrorMessage = health.LastError?.Message,
            LastErrorAt = health.LastError?.OccurredAt,
            ConsecutiveFailures = health.ConsecutiveFailures,
            EventsIngestedToday = health.EventsIngestedToday,
        };
    }

    /// <summary>
    /// Odoo execution is INSTANCE-ADDRESSED: every operation needs one explicit connector.
    /// ConnectorExecutionContext.ConnectorId is nullable because the generic contract also serves
    /// callers that legitimately have no instance in hand, so this adapter states the requirement
    /// rather than quietly falling back to "the organization's Odoo connector" — the exact
    /// behaviour Phase C1 removed. There is deliberately NO path from here to sole-instance
    /// resolution.
    /// </summary>
    private static Guid RequireConnectorId(ConnectorExecutionContext context)
        => context.ConnectorId
           ?? throw new ArgumentException(
               "Odoo execution requires an explicit ConnectorId on the execution context. An "
               + "organization may own several Odoo connector instances, so the instance cannot be "
               + "inferred from the organization alone.",
               nameof(context));

    private static string MapBackfillMode(ConnectorBackfillMode mode) => mode switch
    {
        ConnectorBackfillMode.RebuildMissing => "rebuild_missing_events",
        ConnectorBackfillMode.ForceRepublish => "force_republish",
        ConnectorBackfillMode.ResetSyncState => "reset_sync_state",
        _ => throw new ArgumentOutOfRangeException(
            nameof(mode), mode, "Unrecognised generic backfill mode."),
    };

    /// <summary>
    /// Projects the Odoo status vocabularies (sync, discovery and backfill each have their own)
    /// onto the generic status.
    ///
    /// An unrecognised value maps to Failed, never Succeeded. If Odoo grows a status this adapter
    /// has not been taught, the safe reading is "something happened that this layer does not
    /// understand", not "it worked".
    /// </summary>
    private static ConnectorOperationStatus MapStatus(string? status) => status switch
    {
        "success" or "cleared" or "dry_run" => ConnectorOperationStatus.Succeeded,
        "partial_success" or "partial" => ConnectorOperationStatus.PartiallySucceeded,
        "skipped" => ConnectorOperationStatus.Skipped,
        _ => ConnectorOperationStatus.Failed,
    };
}
