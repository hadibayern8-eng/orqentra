using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// THE FROZEN TARGET-MODEL PLAN, resolved ONCE before the audit and consumed unchanged by execution.
///
/// WHY IT IS FROZEN, AND WHY THAT IS A CORRECTION. The <c>backfill_started</c> audit records the exact
/// models the operator's request will touch, and it is written BEFORE eligibility. Before this cutover
/// the service resolved models for the audit and then <c>RebuildEventsAsync</c> read the discovery
/// snapshot AGAIN for its field lists — two reads of a table another request can change in between, so
/// the audit could name one plan while execution used a different snapshot's fields. Resolving once and
/// carrying the result removes that window, and it also means the snapshot read happens exactly once
/// instead of once or twice depending on whether the caller named models explicitly.
///
/// IT CARRIES FIELD SETS, NOT THE SNAPSHOT. <see cref="OdooDiscoverySnapshot"/> was only ever consulted
/// for one thing — the available-field set per model — so that is what travels. Passing the snapshot
/// itself would put a repository-sourced document across the generic execution boundary for no reason,
/// and would let a future edit read something else off it.
/// </summary>
public sealed record OdooBackfillPlan
{
    /// <summary>The models this backfill will touch. Exactly what the audit row named.</summary>
    public required IReadOnlyList<string> Models { get; init; }

    /// <summary>Operator-facing warnings accumulated while resolving the plan.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>
    /// Available source fields per model, from the discovery snapshot that was current when the plan
    /// was frozen. A model absent here gets an empty set — the same answer the previous
    /// <c>GetAvailableFieldsForModel</c> gave for a missing snapshot or an unlisted model.
    /// </summary>
    public required IReadOnlyDictionary<string, IReadOnlySet<string>> AvailableFieldsByModel { get; init; }

    /// <summary>The field set for one model, or empty. Never throws for an unknown model.</summary>
    public IReadOnlySet<string> FieldsFor(string model)
        => AvailableFieldsByModel.TryGetValue(model, out var fields)
            ? fields
            : new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>
/// The Odoo-typed backfill execution request — the <c>TRequest</c> of
/// <see cref="Framework.Execution.IConnectorOperationExecutor{TConfiguration, TRequest, TResult}"/>.
///
/// WHY NOT <see cref="ConnectorBackfillRequest"/> DIRECTLY. The executor needs the caller's request AND
/// the plan frozen before the audit, and a generic operation contract carries exactly one request type.
/// Putting Odoo model names and Odoo field sets on the source-NEUTRAL
/// <see cref="ConnectorBackfillRequest"/> would teach every future connector a vocabulary that is not
/// theirs; this type is assembled by <c>OdooBackfillService</c> after validation and is Odoo's own.
///
/// EVERY FIELD IS TYPED. The mode is the CLOSED <see cref="ConnectorBackfillMode"/>, not the legacy
/// wire string: the string survives only as the frozen legacy request DTO and is converted exactly once,
/// at the service boundary. Dates arrive already parsed, so nothing downstream re-parses text. There is
/// no <c>object</c>, no <c>dynamic</c>, no <c>JsonElement</c> and no metadata dictionary.
///
/// <c>ConfirmForceRepublish</c> is deliberately ABSENT: it is an admission check the service performs
/// before the audit, not an execution input. Carrying it would imply the executor could still refuse,
/// and nothing past admission may re-open an admission decision.
/// </summary>
public sealed record OdooBackfillExecution
{
    public required ConnectorBackfillMode Mode { get; init; }

    public required bool DryRun { get; init; }

    /// <summary>Already parsed. Null means "let the mode decide" — see the executor's window logic.</summary>
    public DateTimeOffset? From { get; init; }

    public DateTimeOffset? To { get; init; }

    public required OdooBackfillPlan Plan { get; init; }
}

/// <summary>
/// The ONE place the legacy backfill mode string and the closed generic mode meet.
///
/// The legacy route's <see cref="OdooBackfillRequest"/> is a frozen public DTO whose <c>Mode</c> is
/// text, and <see cref="OdooBackfillResult"/> echoes that text back on both routes. Everything between
/// those two points speaks the enum. Both directions are exhaustive and fail loudly, so an unmapped
/// value is a compile-or-throw decision rather than a silent default to "rebuild".
/// </summary>
public static class OdooBackfillModes
{
    public const string RebuildMissingEvents = "rebuild_missing_events";
    public const string ForceRepublish       = "force_republish";
    public const string ResetSyncState       = "reset_sync_state";

    /// <summary>
    /// Legacy wire text to the closed mode. The message is byte-identical to the previous
    /// <c>ValidateMode</c>, because it reaches callers as a 400 and is part of observed behaviour.
    /// </summary>
    public static ConnectorBackfillMode FromWire(string mode) => mode switch
    {
        RebuildMissingEvents => ConnectorBackfillMode.RebuildMissing,
        ForceRepublish       => ConnectorBackfillMode.ForceRepublish,
        ResetSyncState       => ConnectorBackfillMode.ResetSyncState,
        _ => throw new ArgumentException(
            $"Unknown backfill mode '{mode}'. " +
            "Allowed: rebuild_missing_events, force_republish, reset_sync_state."),
    };

    /// <summary>Closed mode back to the wire text every backfill result echoes.</summary>
    public static string ToWire(ConnectorBackfillMode mode) => mode switch
    {
        ConnectorBackfillMode.RebuildMissing => RebuildMissingEvents,
        ConnectorBackfillMode.ForceRepublish => ForceRepublish,
        ConnectorBackfillMode.ResetSyncState => ResetSyncState,
        _ => throw new ArgumentOutOfRangeException(
            nameof(mode), mode, "Unrecognised generic backfill mode."),
    };
}
