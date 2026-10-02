using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// RUNTIME EVENT-TYPE H1c — implemented by an executor whose successful result DEFINES the plan of the connector's
/// NEXT normal run (discovery). The orchestrator judges that plan against the declaration its gate already read and
/// attaches the observational <see cref="EventTypeCoverageResult"/> to the run.
///
/// <para>
/// PURE: computed from the result already in hand and the approved configuration — no database, vendor, Vault, health
/// or fence access. Return null when there is nothing truthful to report (the operation failed), so a coverage answer is
/// never fabricated.
/// </para>
/// </summary>
public interface IConnectorNextRunPlanReporter<in TConfiguration, in TResult>
{
    ProducibleEventTypes? NextNormalRunPlan(TConfiguration configuration, TResult result);
}
