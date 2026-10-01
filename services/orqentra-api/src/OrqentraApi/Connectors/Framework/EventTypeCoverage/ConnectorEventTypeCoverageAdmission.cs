using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Execution;

namespace OrqentraApi.Connectors.Framework.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1b — THE run-admission coverage decision: does the declaration read at admission cover what
/// the frozen run can emit? Called by <c>ConnectorOperationOrchestrator</c> ONCE per emitting run, after eligibility
/// and plan freeze and BEFORE the executor runs — so before any Vault read, vendor call, run row, claim, cursor
/// mutation or dispatch.
/// </summary>
public interface IConnectorEventTypeCoverageAdmission
{
    /// <summary>
    /// Returns when covered. Otherwise records a CONFIGURATION fault and throws
    /// <see cref="ConnectorEventTypeCoverageIncompleteException"/> (HTTP 409
    /// <c>CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE</c>). Never a source-unreachable observation, never a DLQ record.
    /// </summary>
    Task AdmitAsync(
        ConnectorExecutionContext context,
        StrictEventTypeDeclaration declaration,
        ProducibleEventTypes producible,
        CancellationToken ct = default);
}

/// <summary>
/// The production admission. It holds exactly two collaborators — the generic health WRITER (D-H1-5: a coverage
/// refusal is a configuration fault) and a logger — and reads nothing: the declaration and the producible set
/// arrive already frozen.
///
/// <para>
/// THE REFUSAL OUTRANKS THE HEALTH WRITE. Recording the fault is reporting, not admission: if the health write
/// itself fails (database unavailable), the run is still refused with the deterministic 409 and the failure is
/// logged by exception TYPE only. A transient health-store outage must never turn a refusal into an admission, and
/// it must not disguise a deterministic configuration defect as a 5xx either.
/// </para>
///
/// <para>
/// CLOSED OUTPUTS. The health message is a fixed sentence plus the closed reason; the log carries the connector,
/// organization, closed reason and missing COUNT. Neither carries a model name, configuration, URL, credential,
/// field list or the stored declaration.
/// </para>
/// </summary>
public sealed class ConnectorEventTypeCoverageAdmission(
    IConnectorHealthWriter health,
    ILogger<ConnectorEventTypeCoverageAdmission> logger) : IConnectorEventTypeCoverageAdmission
{
    /// <summary>The fixed operator-facing health sentence; the closed reason is appended.</summary>
    public const string HealthMessage =
        "Run refused before any source work: the connector's event_type_definitions do not cover every event "
        + "type its current run plan can emit. Widen the declaration (see docs/06, Runtime Event-Type H1).";

    public async Task AdmitAsync(
        ConnectorExecutionContext context,
        StrictEventTypeDeclaration declaration,
        ProducibleEventTypes producible,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(producible);

        var result = EventTypeCoverageAuthority.Evaluate(declaration, producible);
        if (result.IsCovered) return;

        var reason = EventTypeCoverageRefusal.ReasonFor(result)!;
        var connectorId = context.ConnectorId
            ?? throw new ArgumentException("Coverage admission requires an explicit connector id.", nameof(context));

        try
        {
            await health.RecordConfigurationFaultAsync(
                context.OrganizationId, connectorId, $"{HealthMessage} reason={reason}", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                "Event-type coverage refusal could not be recorded in connector health "
                + "connector_id={ConnectorId} org={OrgId} failure={FailureType}",
                connectorId, context.OrganizationId, ex.GetType().Name);
        }

        logger.LogWarning(
            "Run refused: event-type coverage incomplete connector_id={ConnectorId} org={OrgId} "
            + "reason={Reason} missing_count={MissingCount}",
            connectorId, context.OrganizationId, reason, result.MissingEventTypes.Count);

        throw new ConnectorEventTypeCoverageIncompleteException(result);
    }
}

/// <summary>
/// A run was refused because the connector's stored declaration does not cover what the frozen run can emit
/// (D-H1-2: HTTP 409 <c>CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE</c>). Deliberately NOT an
/// <see cref="InvalidOperationException"/>, so no route's generic conflict handling can relabel it.
///
/// The message is built only from the closed reason and the missing catalog identifiers (ordinal-sorted) — the
/// approved, non-sensitive vocabulary. Never a model name, configuration, credential or the stored declaration.
/// </summary>
public sealed class ConnectorEventTypeCoverageIncompleteException : Exception
{
    public ConnectorEventTypeCoverageIncompleteException(EventTypeCoverageResult result)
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

        var reason = EventTypeCoverageRefusal.ReasonFor(result);
        var message = "The run was refused before any source work: the connector's event_type_definitions do not "
            + $"cover every event type this run can emit (reason: {reason}).";
        return result.MissingEventTypes.Count == 0
            ? message
            : $"{message} Missing event types: {string.Join(", ", result.MissingEventTypes)}.";
    }
}
