using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraApi.Connectors.Framework.Execution;

/// <summary>
/// RUNTIME EVENT-TYPE H1b — what ONE admitted run will execute, FROZEN before any source work, and which event
/// types it can emit.
///
/// <para>
/// THE FROZEN REQUEST IS THE ONE THAT RUNS. The orchestrator hands <see cref="Request"/> — not the caller's
/// original request — to <c>ExecuteAsync</c>, so the plan coverage was decided on is, by construction, the plan
/// that executes. A source that freezes a model set into its request (Odoo sync, Odoo backfill) can therefore never
/// re-derive a different one after admission.
/// </para>
///
/// <para>
/// EMITTING OR NOT IS AN EXPLICIT DECISION OF EVERY EXECUTOR. <see cref="NonEmitting"/> is only for operations
/// that never dispatch a connector event (discovery, <c>reset_sync_state</c>); everything that dispatches declares
/// its <see cref="ProducibleEventTypes"/>, and the orchestrator refuses the run before source work unless the
/// connector's stored declaration covers them.
/// </para>
/// </summary>
public sealed record ConnectorRunPlan<TRequest>
{
    private ConnectorRunPlan() { }

    /// <summary>The frozen request the executor will receive.</summary>
    public required TRequest Request { get; init; }

    /// <summary>What the frozen plan can emit. Null only for a non-emitting operation.</summary>
    public ProducibleEventTypes? Producible { get; private init; }

    /// <summary>True when the run can dispatch connector events and therefore needs coverage.</summary>
    public bool Emits => Producible is not null;

    /// <summary>An operation that dispatches no connector event at all.</summary>
    public static ConnectorRunPlan<TRequest> NonEmitting(TRequest request) => new() { Request = request };

    /// <summary>An emitting run: the frozen request and everything it can emit.</summary>
    public static ConnectorRunPlan<TRequest> Emitting(TRequest frozenRequest, ProducibleEventTypes producible)
    {
        ArgumentNullException.ThrowIfNull(producible);
        return new() { Request = frozenRequest, Producible = producible };
    }
}
