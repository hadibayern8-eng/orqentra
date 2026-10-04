using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo.Adapters;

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
///   - The Odoo-specific execution routes under /v1/connectors/odoo/* still call those services
///     DIRECTLY and still return the rich Odoo DTOs (per-model breakdowns, api_mode detection,
///     mock_mode). They do not go through this adapter. The source-wide READS there were retired
///     in C+1 and call nothing.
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
    IOdooBackfillService backfillService,
    IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration> testConnection)
    : ConnectorAdapterBase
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

        // The 32-type catalog every Odoo mapper branch selects from: what an Odoo registration MAY declare.
        // RequiredEventTypes stays deliberately UNSET (null, unchecked): which models emit is decided per
        // connector by discovery, so a registration may declare any subset and no minimum is imposed.
        DeclarableEventTypes = OdooEventTypes.All,

        // AC-0 — catalog metadata only (validation never reads it; see ConnectorRegistrationProfile). The descriptor
        // above deliberately keeps auth / transport unconstrained so registration and update accept exactly what they
        // accepted before; the catalog OFFERS the truthful Odoo choices.
        RegistrationProfile = RegistrationProfileInstance,
    };

    /// <summary>
    /// The Odoo registration profile. Its initial declaration is COMPUTED, never listed: a new connector has no discovery
    /// snapshot, so its first normal sync freezes the no-snapshot fallback plan (<see cref="OdooSyncPlan.FromSnapshot"/>
    /// with <c>null</c>), and H1 admission requires exactly that plan's producible set
    /// (<see cref="OdooProducibleEventTypes.ForFrozenPlan(IReadOnlyList{string})"/>) to be declared. Declaring that set is
    /// the narrowest declaration the first execution cannot find under-declared. Discovery may later widen the plan; its
    /// next-run coverage report names what to add.
    /// </summary>
    private static readonly ConnectorRegistrationProfile RegistrationProfileInstance = new()
    {
        DisplayName = "Odoo",
        AuthMethods = ["api_key"],
        TransportModes = ["polling"],
        DefaultPollingIntervalSec = 300,
        Version = "17.0",
        InitialEventTypes = OdooProducibleEventTypes.ForFrozenPlan(OdooSyncPlan.FromSnapshot(null).TargetModels).Producible.EventTypes
            ?? throw new InvalidOperationException(
                "The producible event types of the Odoo no-snapshot fallback plan are undeterminable; the registration " +
                "catalog cannot offer a safe initial declaration."),
    };

    /// <summary>
    /// LIVE ON THE GENERIC ORCHESTRATOR. Ordinary test-connection now resolves eligibility, captures
    /// the exact tested epoch before the network call, runs the shared Odoo tester, and certifies
    /// that epoch through the one compare-and-set — with the mandatory audit pair owned by the
    /// orchestrator, not by this adapter.
    ///
    /// THIS ADAPTER OWNS THREE THINGS AND NOTHING ELSE: invoking the orchestrator, mapping the
    /// generic outcome onto the wire, and translating ONE Odoo compatibility case. It holds no audit
    /// writer, no repository, no candidate and no HttpContext, so it cannot certify anything or
    /// record anything on its own terms.
    /// </summary>
    protected override async Task<ConnectorTestOutcome> TestConnectionCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        RequireConnectorId(context);

        var outcome = await testConnection.TestAsync(context, ct);
        var completedAt = DateTimeOffset.UtcNow;

        // ── ODOO COMPATIBILITY: THE UNCONFIGURED LOCAL-DEV MOCK ───────────────
        // The generic layer is correct and stays correct: an unconfigured connector is BLOCKED, no
        // tester runs, no candidate is minted and no CAS is attempted. But this route has always
        // answered a locally unconfigured Odoo connector with a mock success, and retiring that
        // silently would be a wire behaviour change smuggled in under a verification slice.
        //
        // It lives HERE, in Odoo's own mapper, precisely so a future connector does not inherit it:
        // there is no mock concept anywhere in the generic contracts, and a second connector would
        // have to write this branch deliberately to acquire one.
        if (outcome.Status == ConnectorTestConnectionStatus.EligibilityBlocked
            && outcome.BlockedReason == ConnectorExecutionBlockedReason.Unconfigured)
        {
            return new ConnectorTestOutcome
            {
                Operation = ConnectorOperation.TestConnection,
                Status = ConnectorOperationStatus.Succeeded,
                StartedAt = startedAt,
                CompletedAt = completedAt,
                Message = OdooUnconfiguredMockMessage,
                Warnings = [MockModeWarning],
            };
        }

        return new ConnectorTestOutcome
        {
            Operation = ConnectorOperation.TestConnection,
            Status = MapStatus(outcome.Status),
            StartedAt = startedAt,
            CompletedAt = completedAt,
            Message = outcome.Message,
            SourceVersion = outcome.SourceVersion,
            Warnings = VerificationWarnings(outcome),
        };
    }

    /// <summary>The message the legacy sole-instance route has always returned for this state.</summary>
    internal const string OdooUnconfiguredMockMessage =
        "[LOCAL DEV MOCK] No API key configured. " +
        "Configure the connector with real credentials to test real connectivity.";

    internal const string MockModeWarning =
        "Connector is running in mock mode — no real credential is configured, so this result does " +
        "not prove connectivity to a live source instance.";

    /// <summary>
    /// SUCCEEDED MEANS THE SOURCE ANSWERED — IT NEVER MEANS "VERIFIED".
    ///
    /// Verified and SucceededWithoutVerification both map to <c>succeeded</c> on purpose: from the
    /// caller's point of view the connection test succeeded, and whether an epoch was certified is a
    /// separate fact the configuration endpoint owns. Exposing a second verification flag here would
    /// create a competing source of truth for it.
    ///
    /// The three verification-rejected states map to <c>partially_succeeded</c> — an EXISTING value
    /// on this shared enum, already produced by sync and discovery. <c>succeeded</c> would imply the
    /// current configuration is certified, which is the one thing this response must never claim;
    /// <c>failed</c> would be untrue, would contradict the health the source test just wrote, and
    /// would tell an operator to fix a connector that is working.
    /// </summary>
    private static ConnectorOperationStatus MapStatus(ConnectorTestConnectionStatus status) => status switch
    {
        ConnectorTestConnectionStatus.Verified => ConnectorOperationStatus.Succeeded,
        ConnectorTestConnectionStatus.SucceededWithoutVerification => ConnectorOperationStatus.Succeeded,

        ConnectorTestConnectionStatus.VerificationStale => ConnectorOperationStatus.PartiallySucceeded,
        ConnectorTestConnectionStatus.VerificationBlockedByMutation => ConnectorOperationStatus.PartiallySucceeded,
        ConnectorTestConnectionStatus.VerificationConnectorMissing => ConnectorOperationStatus.PartiallySucceeded,

        // SourceTestFailed, and every EligibilityBlocked reason except the Odoo mock case handled
        // above. Blocked-by-state has always surfaced here as a failed test carrying the resolver's
        // own safe reason, and that is preserved.
        _ => ConnectorOperationStatus.Failed,
    };

    /// <summary>
    /// The operator-facing explanation for a discarded verification. Safe by construction: it names
    /// no revision, no mutation id, no Vault path or version, no credential reference and no
    /// coordination token — only what happened and what to do next.
    /// </summary>
    private static IReadOnlyList<string> VerificationWarnings(ConnectorTestConnectionOutcome outcome)
        => outcome.Status switch
        {
            ConnectorTestConnectionStatus.VerificationStale =>
            [
                .. outcome.Warnings,
                "The connection test succeeded, but the configuration changed while the test was " +
                "running, so this result does not certify the current configuration. Test again.",
            ],

            ConnectorTestConnectionStatus.VerificationBlockedByMutation =>
            [
                .. outcome.Warnings,
                "The connection test succeeded, but a credential change is in progress, so this " +
                "result does not certify the configuration. Test again once it completes.",
            ],

            ConnectorTestConnectionStatus.VerificationConnectorMissing =>
            [
                .. outcome.Warnings,
                "The connection test succeeded, but the connector was not available when the result " +
                "was recorded, so nothing was certified.",
            ],

            _ => outcome.Warnings,
        };

    protected override async Task<ConnectorDiscoveryOutcome> DiscoverCoreAsync(
        ConnectorExecutionContext context, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;
        // THE EXACT CONTEXT, NOT A REBUILT ONE. It already carries the actor and the request
        // provenance the controller established; rebuilding it from (org, id) here would discard
        // both. RequireConnectorId still runs so an id-less context fails at this boundary with the
        // adapter's own message rather than deeper in the generic layer.
        RequireConnectorId(context);
        var discovered = await discoveryService.RunDiscoveryWithCoverageAsync(context, ct);
        var snapshot = discovered.Snapshot;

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
            EventTypeCoverage = discovered.EventTypeCoverage,
        };
    }

    protected override async Task<ConnectorSyncOutcome> SyncCoreAsync(
        ConnectorExecutionContext context, ConnectorSyncRequest request, CancellationToken ct)
    {
        var startedAt = DateTimeOffset.UtcNow;

        // THE EXACT CONTEXT AND THE EXACT REQUEST, PASSED THROUGH. This previously reduced the
        // controller's trusted context to (organizationId, connectorId) and stringified the trigger,
        // discarding the actor and the request's own provenance on the way into execution — and
        // turning a closed enum into text that sync history would persist verbatim. Both now travel
        // whole. RequireConnectorId still runs, so an id-less context is refused here rather than
        // being inferred downstream.
        RequireConnectorId(context);
        var result = await odooService.SyncNowAsync(context, request, ct);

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

        // THE EXACT CONTEXT, PASSED THROUGH. This previously reduced the controller's trusted context to
        // (organizationId, connectorId, actorUserId), discarding the request's own provenance on the way
        // into a ConnectorManage operation. It now travels whole, and the closed mode stays a closed mode
        // rather than being stringified.
        //
        // THE DATES ARE PROJECTED TO ODOO'S DATE COMPONENT, EXACTLY AS BEFORE. The Odoo backfill contract
        // documents From/To as ISO-8601 DATES used for write_date scoping. The pre-cutover adapter
        // formatted them as "yyyy-MM-dd" and the service parsed that text back, so Odoo only ever
        // consumed the date. Passing the full instant through would move the write_date bound and the
        // ClickHouse window, which is a behaviour change a cutover must not smuggle in — so the same
        // format and the same parse are applied here, in Odoo's own mapper.
        RequireConnectorId(context);
        var odooRequest = request with
        {
            From = OdooDateComponent(request.From),
            To = OdooDateComponent(request.To),
        };
        var result = await backfillService.RunBackfillAsync(context, odooRequest, ct);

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

    /// <summary>
    /// The pre-cutover date handling, preserved byte-for-byte in behaviour: format the date component,
    /// then parse that text back with the same lenient parse the service used to apply. An unparseable
    /// value becomes null, which means "no bound", exactly as before.
    /// </summary>
    private static DateTimeOffset? OdooDateComponent(DateTimeOffset? value)
        => value is { } v && DateTimeOffset.TryParse(v.ToString("yyyy-MM-dd"), out var parsed)
            ? parsed
            : null;

    // MapBackfillMode was REMOVED by the backfill cutover. The adapter no longer builds an Odoo DTO,
    // so it no longer stringifies the closed mode; OdooBackfillModes is the ONE place the wire text and
    // the enum meet, in both directions.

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
