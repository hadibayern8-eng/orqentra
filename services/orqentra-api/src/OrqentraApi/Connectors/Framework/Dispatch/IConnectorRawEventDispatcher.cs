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
/// </summary>
public interface IConnectorRawEventDispatcher
{
    Task<ConnectorDispatchResult> DispatchAsync(ConnectorRawEvent rawEvent, CancellationToken ct = default);
}
