using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Connectors.Framework.Dispatch;

/// <summary>
/// THE connector → orqentra-ingest boundary, source-neutral.
///
/// WHAT IT OWNS: the internal ingest destination (from application configuration, never from a
/// connector's configuration), the <c>/v1/events</c> path, deterministic serialization, an explicit
/// timeout, the HTTP send, classification of the answer into a closed outcome, safe disposal, and
/// cancellation.
///
/// WHAT IT DOES NOT OWN, DELIBERATELY: dispatch claims, checkpoints, source mapping, vendor URLs,
/// vendor retry policy and connector health. Those belong to the source's executor, which is the only
/// place that can reason about the record a dispatch refers to.
///
/// ACCEPTANCE IS EXACTLY HTTP 202. The ingest service awaits its Kafka publish before answering 202, so
/// 202 — and only 202 — means the event is durably queued. No other 2xx carries that evidence, so an
/// unexpected success code is a PROTOCOL failure, not a quiet success. Guessing here would mark a
/// record dispatched that may never have been published.
///
/// THE RESPONSE BODY IS NEVER RETURNED OR LOGGED. A caller receives a closed outcome and fixed text.
///
/// THE OPERATION'S REQUEST ID TRAVELS AS <c>X-Request-Id</c>, NEVER IN THE EVENT. <paramref name="provenance"/>
/// is the provenance of the connector OPERATION this event belongs to — required, with no default, so every
/// caller states it: an HTTP-originated operation passes its own (one request id, shared by every event it
/// dispatches), and a genuinely non-HTTP caller passes <see cref="ConnectorRequestProvenance.System"/>. Only
/// <see cref="ConnectorRequestProvenance.RequestId"/> is read, and only when it is canonical; the address is
/// never sent. The id is tracing metadata — it is not part of the body, the event identity or idempotency.
///
/// RUNTIME EVENT-TYPE H1c-F3 — THE RUN'S FENCE TRAVELS AS <c>X-Orqentra-Event-Type-Fence</c>, ALSO NEVER IN THE EVENT.
/// <paramref name="fence"/> is REQUIRED: there is no overload without it, no default and no header dictionary that
/// could stand in for it, so an emitting executor that does not hold its run's frozen fence cannot compile a
/// dispatch. Exactly one header value, the invariant base-10 generation; the body, <c>Authorization</c> and
/// <c>X-Request-Id</c> are unchanged. HTTP 409 on this endpoint is reserved for the ingest fence refusal and
/// classifies as <see cref="ConnectorDispatchOutcome.FenceRejected"/> — scoped to this dispatcher only, never a
/// platform-wide meaning of 409.
/// </summary>
public interface IConnectorRawEventDispatcher
{
    Task<ConnectorDispatchResult> DispatchAsync(
        ConnectorRawEvent rawEvent,
        ConnectorEventTypeFence fence,
        ConnectorRequestProvenance provenance,
        CancellationToken ct = default);
}
