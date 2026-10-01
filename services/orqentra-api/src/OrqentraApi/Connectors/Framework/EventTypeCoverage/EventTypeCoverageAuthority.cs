namespace OrqentraApi.Connectors.Framework.EventTypeCoverage;

/// <summary>The closed coverage answer.</summary>
public enum EventTypeCoverageOutcome
{
    /// <summary>Every producible type is declared (extra declared types are allowed).</summary>
    Covered,

    /// <summary>At least one producible type is not declared.</summary>
    MissingDeclarationTypes,

    /// <summary>The stored declaration is not a usable contract.</summary>
    UnusableDeclaration,

    /// <summary>The adapter could not determine what the plan can emit (a deterministic plan / adapter defect).</summary>
    UnableToDetermineCoverage,
}

/// <summary>
/// The result of one coverage evaluation. API-SAFE by construction: it carries the closed outcome, the missing
/// identifiers (adapter catalog vocabulary — approved for return by D-H1-2), and closed defect / reason codes. It
/// never carries model or entity names, configuration, URLs, credentials, discovery field lists or the stored
/// declaration JSON.
/// </summary>
public sealed record EventTypeCoverageResult
{
    public required EventTypeCoverageOutcome Outcome { get; init; }

    /// <summary>The undeclared producible identifiers, ORDINAL-sorted. Empty unless MissingDeclarationTypes.</summary>
    public required IReadOnlyList<string> MissingEventTypes { get; init; }

    /// <summary>Set only for UnusableDeclaration.</summary>
    public EventTypeDeclarationDefect? DeclarationDefect { get; init; }

    /// <summary>Set only for UnableToDetermineCoverage.</summary>
    public ProducibleEventTypesUndeterminableReason? UndeterminableReason { get; init; }

    public bool IsCovered => Outcome == EventTypeCoverageOutcome.Covered;
}

/// <summary>
/// RUNTIME EVENT-TYPE H1a — THE coverage authority: does a connector's strict stored declaration cover every event
/// type a FROZEN execution plan can emit?
///
/// <para>
/// THE INVARIANT IS A SUBSET, NOT EQUALITY: <c>Producible ⊆ Declared</c>. Over-declaration is safe and allowed (the
/// repair, Business Central's single-stream connectors and widen-first expansion all rely on it); any producible type
/// missing from the declaration is a refusal. Comparison is ORDINAL — <c>Sale_Order_Created</c>,
/// <c>sale_order_created </c> and a Unicode look-alike are all different identifiers and therefore missing.
/// </para>
///
/// <para>
/// PRECEDENCE, FROZEN: UnusableDeclaration, then UnableToDetermineCoverage, then MissingDeclarationTypes, then Covered.
/// A broken declaration is reported as such whatever the plan is.
/// </para>
///
/// <para>
/// PURE AND NOT WIRED (H1a). No database, Kafka, Vault, HTTP, logging, health or audit. Nothing in the running API
/// calls this yet — a permanent guard fails if an execution or mutation path does before H1b / H1c are authorized.
/// </para>
/// </summary>
public static class EventTypeCoverageAuthority
{
    private static readonly IReadOnlyList<string> None = Array.AsReadOnly(Array.Empty<string>());

    public static EventTypeCoverageResult Evaluate(StrictEventTypeDeclaration declaration, ProducibleEventTypes producible)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(producible);

        if (!declaration.IsUsable)
        {
            return new EventTypeCoverageResult
            {
                Outcome = EventTypeCoverageOutcome.UnusableDeclaration,
                MissingEventTypes = None,
                DeclarationDefect = declaration.Defect,
            };
        }

        if (!producible.IsDetermined)
        {
            return new EventTypeCoverageResult
            {
                Outcome = EventTypeCoverageOutcome.UnableToDetermineCoverage,
                MissingEventTypes = None,
                UndeterminableReason = producible.UndeterminableReason,
            };
        }

        var declared = declaration.DeclaredEventTypes!;
        var missing = producible.EventTypes!
            .Where(eventType => !declared.Contains(eventType))
            .Order(StringComparer.Ordinal)
            .ToArray();

        return missing.Length == 0
            ? new EventTypeCoverageResult { Outcome = EventTypeCoverageOutcome.Covered, MissingEventTypes = None }
            : new EventTypeCoverageResult
            {
                Outcome = EventTypeCoverageOutcome.MissingDeclarationTypes,
                MissingEventTypes = Array.AsReadOnly(missing),
            };
    }
}

/// <summary>
/// The closed refusal vocabulary a LATER slice (H1b run admission, H1c declaration replacement) will surface. Defined
/// here so every caller shares one spelling; NOTHING in the running API returns it yet.
/// </summary>
public static class EventTypeCoverageRefusal
{
    /// <summary>D-H1-2: the run / configuration coverage refusal. Never the per-event pipeline code.</summary>
    public const string ErrorCode = "CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE";

    /// <summary>D-H1-2: HTTP 409 Conflict — the connector's state conflicts with the requested operation.</summary>
    public const int HttpStatus = 409;

    public const string ReasonMissingTypes = "missing_types";
    public const string ReasonDeclarationUnusable = "declaration_unusable";
    public const string ReasonCoverageUndeterminable = "coverage_undeterminable";

    /// <summary>The closed reason for a non-covered result; null when covered.</summary>
    public static string? ReasonFor(EventTypeCoverageResult result) => result.Outcome switch
    {
        EventTypeCoverageOutcome.Covered => null,
        EventTypeCoverageOutcome.MissingDeclarationTypes => ReasonMissingTypes,
        EventTypeCoverageOutcome.UnusableDeclaration => ReasonDeclarationUnusable,
        EventTypeCoverageOutcome.UnableToDetermineCoverage => ReasonCoverageUndeterminable,
        _ => throw new ArgumentOutOfRangeException(nameof(result)),
    };

    /// <summary>
    /// D-H1-5: every non-covered result is a deterministic CONFIGURATION fault — never a source / vendor outage. H1a
    /// only classifies; it writes no health.
    /// </summary>
    public static EventTypeCoverageFaultKind FaultKindFor(EventTypeCoverageResult result)
        => result.IsCovered ? EventTypeCoverageFaultKind.None : EventTypeCoverageFaultKind.ConfigurationFault;
}

/// <summary>The health classification a later slice applies to a coverage refusal (D-H1-5).</summary>
public enum EventTypeCoverageFaultKind
{
    None,
    ConfigurationFault,
}
