using System.Text.Json;
using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Framework.EventTypeCoverage;

/// <summary>Who replaced the declaration, and which request it was — both from the request envelope, never a body.</summary>
public readonly record struct ConnectorDeclarationActor(string? UserId, string RequestId);

/// <summary>
/// The OTHER fields a declaration-replacing PUT supplied, applied in the SAME statement as the declaration. Null means
/// "not supplied, leave unchanged" — exactly the PUT's supplied-fields rule. There is deliberately no health, enabled,
/// credential, configuration, verification, pending-mutation or sync-timestamp member: the declaration path can never
/// write those columns, so it can never carry a stale value back over a concurrent writer.
/// </summary>
public sealed record ConnectorSuppliedFieldUpdate
{
    public string? AuthMethod { get; init; }
    public string? TransportMode { get; init; }
    public int? PollingIntervalSec { get; init; }

    /// <summary>The caller's replacement map. Server-owned reserved entries are carried forward by the store, from the LOCKED row.</summary>
    public Dictionary<string, Dictionary<string, string>>? UesMapping { get; init; }

    public RetryPolicy? RetryPolicy { get; init; }
    public RateLimitPolicy? RateLimitPolicy { get; init; }
    public string? Version { get; init; }
    public bool? BackfillSupported { get; init; }
    public bool? IncrementalSyncSupported { get; init; }
    public string? DataRetentionPolicy { get; init; }
    public int? SyncLogRetentionDays { get; init; }
}

/// <summary>The safe facts the success audit records beside what the store reads (generations and hashes).</summary>
public sealed record ConnectorDeclarationAuditFacts
{
    /// <summary>Null when the replaced declaration was unusable (no countable set).</summary>
    public required int? OldEventTypeCount { get; init; }
    public required int NewEventTypeCount { get; init; }

    /// <summary>Ordinal-sorted. Approved catalog vocabulary only.</summary>
    public required IReadOnlyList<string> AddedEventTypes { get; init; }

    /// <summary>Ordinal-sorted. Approved catalog vocabulary only.</summary>
    public required IReadOnlyList<string> RemovedEventTypes { get; init; }

    public required ConnectorDeclarationActor Actor { get; init; }
}

/// <summary>One declaration replacement, as the store executes it.</summary>
public sealed record ConnectorDeclarationReplacementCommand
{
    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }

    /// <summary>The declaration text (<c>event_type_definitions::text</c>) the operation observed. The CAS token, with the generation.</summary>
    public required string? ObservedDeclarationJson { get; init; }

    /// <summary>The fence generation the operation observed.</summary>
    public required long ObservedGeneration { get; init; }

    /// <summary>The replacement, serialized once.</summary>
    public required string CandidateDeclarationJson { get; init; }

    /// <summary>
    /// What V042 MUST do if the stored text changes: false = keep the generation (widening, or the same effective set),
    /// true = advance it by exactly one (any removal, mixed change, or a previously unusable declaration). The store
    /// verifies the trigger's actual result against this and rolls back on disagreement.
    /// </summary>
    public required bool ExpectGenerationAdvance { get; init; }

    public required ConnectorSuppliedFieldUpdate OtherFields { get; init; }
    public required ConnectorDeclarationAuditFacts Audit { get; init; }
}

public enum ConnectorDeclarationReplacementStatus
{
    /// <summary>The stored declaration changed; V042 kept or advanced the generation; the audit row was written. One commit.</summary>
    Replaced,

    /// <summary>The stored declaration text was already identical: no history change, no generation change, no audit.</summary>
    DeclarationUnchanged,

    /// <summary>The declaration / generation is no longer what the operation observed. Nothing was written.</summary>
    Conflict,

    /// <summary>Missing, or another tenant's — one answer.</summary>
    NotFound,
}

public sealed record ConnectorDeclarationReplacementOutcome(
    ConnectorDeclarationReplacementStatus Status, long? OldGeneration, long? NewGeneration)
{
    public static ConnectorDeclarationReplacementOutcome NotFound() => new(ConnectorDeclarationReplacementStatus.NotFound, null, null);
    public static ConnectorDeclarationReplacementOutcome Conflicted() => new(ConnectorDeclarationReplacementStatus.Conflict, null, null);
}

/// <summary>
/// RUNTIME EVENT-TYPE H1c — the ONE transactional declaration write. In one PostgreSQL transaction: tenant-scoped
/// connector row lock, CAS against the observed declaration + generation, the supplied-field UPDATE (V042's triggers
/// keep or advance the generation and maintain history — never this code), the resulting generation verified, the
/// success audit inserted on the same connection, COMMIT. Any failure — including the audit insert — rolls back all of
/// it. An infrastructure failure THROWS.
/// </summary>
public interface IConnectorDeclarationStore
{
    Task<ConnectorDeclarationReplacementOutcome> TryReplaceDeclarationAsync(
        ConnectorDeclarationReplacementCommand command, CancellationToken ct = default);
}

/// <summary>The control-plane entry point for a PUT that SUPPLIES event_type_definitions.</summary>
public interface IConnectorDeclarationReplacement
{
    /// <summary>
    /// Coverage-checks the candidate against the connector's CURRENT NORMAL executable plan, then replaces it
    /// atomically. Throws <see cref="ConnectorDeclarationCoverageIncompleteException"/> (409) when it under-covers,
    /// <see cref="ConnectorDeclarationConflictException"/> (409) on a lost-update race, and
    /// <see cref="KeyNotFoundException"/> (404) for a missing or foreign connector. Never waits for, queries or blocks on
    /// a running execution: V042 + F3/F4/F5 fencing is the concurrency answer for in-flight runs.
    /// </summary>
    Task<ConnectorDeclarationReplacementOutcome> ReplaceAsync(
        string organizationId,
        Guid connectorId,
        IReadOnlyList<EventTypeDefinition> candidate,
        ConnectorSuppliedFieldUpdate otherFields,
        ConnectorDeclarationActor actor,
        CancellationToken ct = default);
}

/// <summary>
/// RUNTIME EVENT-TYPE H1c — the declaration replacement guard. The caller (ConnectorService) has already applied the
/// existing request, catalog, required-type and shape validation (422); this adds what that cannot know: whether the
/// candidate still covers what the connector's CURRENT NORMAL plan can emit (<c>Producible ⊆ Candidate</c>, through
/// the H1a authority), and a lost-update-safe, audited write.
///
/// <para>
/// SOURCE-NEUTRAL. The plan comes from the source's own <see cref="IConnectorCurrentPlanCoverageSource"/>, resolved by
/// the persisted identity. This class names no source system.
/// </para>
///
/// <para>
/// NO RUN COORDINATION. It reads no sync run, no execution lease, no scheduler state and takes no advisory lock. A
/// safe narrowing commits immediately: V042 advances the fence, an in-flight run that froze the previous generation is
/// refused by ingest on its next dispatch (F4), and events ingest already accepted are judged under their own
/// generation's history (F5).
/// </para>
///
/// <para>
/// A REFUSAL HAS NO SIDE EFFECT: no write, no generation change, no history change, no audit, and no health write — a
/// rejected edit is not a run, so the run-admission configuration fault (H1b) does not apply.
/// </para>
/// </summary>
public sealed class ConnectorDeclarationReplacementService(
    IConnectorConfigurationRepository ownership,
    IConnectorCurrentPlanCoverageSourceResolver planSources,
    IConnectorDeclarationStore store,
    ILogger<ConnectorDeclarationReplacementService> logger) : IConnectorDeclarationReplacement
{
    private static readonly JsonSerializerOptions JsonOpts = new();

    public async Task<ConnectorDeclarationReplacementOutcome> ReplaceAsync(
        string organizationId,
        Guid connectorId,
        IReadOnlyList<EventTypeDefinition> candidate,
        ConnectorSuppliedFieldUpdate otherFields,
        ConnectorDeclarationActor actor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(otherFields);

        // ── THE OBSERVATION: one tenant-scoped ownership-row read (declaration text, generation, source, configuration).
        var row = await ownership.GetOwnershipRowAsync(organizationId, connectorId, ct)
            ?? throw new KeyNotFoundException($"Connector {connectorId} not found");

        // V042 makes the generation NOT NULL and >= 1; anything else is corruption and fails closed (never "assume 1").
        // Only the CAS token is taken from it: a run fence is made by the eligibility service alone.
        if (row.EventTypeFenceGeneration is not { } observedGeneration || observedGeneration < 1)
            throw new ConnectorDeclarationFenceInvariantException();

        var candidateJson = JsonSerializer.Serialize(candidate, JsonOpts);
        var candidateDeclaration = StrictEventTypeDeclaration.Parse(candidateJson);

        // ── COVERAGE against the CURRENT NORMAL plan, observed once ─────────────────────────────────────────────
        if (planSources.TryResolve(row.SourceSystem, out var planSource) && planSource is not null)
        {
            var plan = await planSource.ObserveCurrentNormalPlanAsync(new ConnectorCurrentPlanFacts
            {
                OrganizationId = organizationId,
                ConnectorId = connectorId,
                SourceSystem = row.SourceSystem,
                Configuration = row.Configuration,
            }, ct);

            var coverage = EventTypeCoverageAuthority.Evaluate(candidateDeclaration, plan.Producible);
            if (!coverage.IsCovered)
            {
                logger.LogWarning(
                    "Declaration replacement refused: event-type coverage incomplete connector_id={ConnectorId} "
                    + "org={OrgId} reason={Reason} missing_count={MissingCount} plan_basis={Basis}",
                    connectorId, organizationId, EventTypeCoverageRefusal.ReasonFor(coverage),
                    coverage.MissingEventTypes.Count, plan.ObservationBasis);
                throw new ConnectorDeclarationCoverageIncompleteException(coverage);
            }
        }
        // A source with no registered plan source has no executable plan (no adapter executes it, so H1b admits no
        // run); there is nothing to cover. Every registered adapter has a plan source (pinned by a guard test).

        // ── THE DIFF, from the observed declaration (pure) ──────────────────────────────────────────────────────
        var old = StrictEventTypeDeclaration.Parse(row.EventTypeDefinitionsJson);
        var newSet = candidateDeclaration.DeclaredEventTypes!;
        var oldSet = old.DeclaredEventTypes;

        var added = (oldSet is null ? newSet.AsEnumerable() : newSet.Where(t => !oldSet.Contains(t)))
            .Order(StringComparer.Ordinal).ToArray();
        var removed = (oldSet is null ? [] : oldSet.Where(t => !newSet.Contains(t)))
            .Order(StringComparer.Ordinal).ToArray();

        // V042's classification, mirrored only to VERIFY the trigger: both usable and new ⊇ old keeps the generation;
        // anything else (a removal, a mixed change, an unusable old declaration) advances it by exactly one.
        var expectAdvance = oldSet is null || removed.Length > 0;

        var outcome = await store.TryReplaceDeclarationAsync(new ConnectorDeclarationReplacementCommand
        {
            OrganizationId = organizationId,
            ConnectorId = connectorId,
            ObservedDeclarationJson = row.EventTypeDefinitionsJson,
            ObservedGeneration = observedGeneration,
            CandidateDeclarationJson = candidateJson,
            ExpectGenerationAdvance = expectAdvance,
            OtherFields = otherFields,
            Audit = new ConnectorDeclarationAuditFacts
            {
                OldEventTypeCount = oldSet?.Count,
                NewEventTypeCount = newSet.Count,
                AddedEventTypes = Array.AsReadOnly(added),
                RemovedEventTypes = Array.AsReadOnly(removed),
                Actor = actor,
            },
        }, ct);

        switch (outcome.Status)
        {
            case ConnectorDeclarationReplacementStatus.NotFound:
                throw new KeyNotFoundException($"Connector {connectorId} not found");
            case ConnectorDeclarationReplacementStatus.Conflict:
                logger.LogInformation(
                    "Declaration replacement conflict connector_id={ConnectorId} org={OrgId} request_id={RequestId}",
                    connectorId, organizationId, actor.RequestId);
                throw new ConnectorDeclarationConflictException();
            default:
                logger.LogInformation(
                    "Declaration replacement {Status} connector_id={ConnectorId} org={OrgId} added_count={Added} "
                    + "removed_count={Removed} request_id={RequestId}",
                    outcome.Status, connectorId, organizationId, added.Length, removed.Length, actor.RequestId);
                return outcome;
        }
    }
}

/// <summary>
/// A declaration replacement refused because the candidate does not cover what the connector's CURRENT NORMAL plan can
/// emit — HTTP 409 <c>CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE</c>, the H1b vocabulary (D-H1-2). Nothing was written.
/// The message carries only the closed reason and the missing catalog identifiers, ordinal-sorted: never a model name,
/// field, configuration, credential, the declaration or a fence generation.
/// </summary>
public sealed class ConnectorDeclarationCoverageIncompleteException : Exception
{
    public ConnectorDeclarationCoverageIncompleteException(EventTypeCoverageResult result)
        : base(BuildMessage(result))
    {
        Result = result;
    }

    public EventTypeCoverageResult Result { get; }

    public string ErrorCode => EventTypeCoverageRefusal.ErrorCode;

    public string Reason => EventTypeCoverageRefusal.ReasonFor(Result)!;

    private static string BuildMessage(EventTypeCoverageResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsCovered)
            throw new ArgumentException("A covered result is not a refusal.", nameof(result));

        var message = "The event_type_definitions replacement was refused and nothing was changed: it does not cover "
            + "every event type the connector's current execution plan can emit "
            + $"(reason: {EventTypeCoverageRefusal.ReasonFor(result)}).";
        return result.MissingEventTypes.Count == 0
            ? message
            : $"{message} Missing event types: {string.Join(", ", result.MissingEventTypes)}.";
    }
}

/// <summary>
/// A concurrent declaration writer committed first: the declaration / fence state this operation observed is gone.
/// Mapped to the existing generic <c>CONFLICT</c> (409). Nothing was written; a NEW request re-reads and is judged
/// against the new state.
/// </summary>
public sealed class ConnectorDeclarationConflictException()
    : InvalidOperationException(
        "The connector's event_type_definitions were changed by another request while this one was being applied. "
        + "Nothing was changed; read the connector again and retry.");

/// <summary>
/// The V042 trigger's resulting generation disagreed with the classification of the change. The transaction is rolled
/// back (fail closed); this is an internal invariant violation, never a client error.
/// </summary>
public sealed class ConnectorDeclarationFenceInvariantException()
    : Exception("The event-type fence generation did not move as the declaration change requires; nothing was committed.");
