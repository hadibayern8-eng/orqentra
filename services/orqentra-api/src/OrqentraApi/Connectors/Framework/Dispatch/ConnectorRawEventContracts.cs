using System.Text.Json.Nodes;

namespace OrqentraApi.Connectors.Framework.Dispatch;

/// <summary>
/// ONE raw connector event, in the shape the ingest boundary accepts TODAY — and nothing more.
///
/// THIS IS NOT A UNIVERSAL EVENT. The normalization pipeline assembles the Universal Event downstream
/// (validate → resolve → classify → enrich); a connector contributes the raw observation and the
/// fields it genuinely owns. Deliberately absent, because the platform generates them and would strip
/// or ignore anything a connector sent: <c>event_id</c>, <c>source_idempotency_key</c>,
/// <c>processing_time</c>, <c>arrival_lag_sec</c>, and every classification, entity or AI field.
///
/// <see cref="Payload"/> is a <see cref="JsonObject"/> rather than a dictionary because INSERTION ORDER
/// IS PART OF THE CONTRACT: the ingest boundary derives its own idempotency key from the serialized
/// payload, so a retry of the same source version must produce the same bytes. A dictionary's
/// enumeration order is an implementation detail and would make that stability accidental.
/// </summary>
public sealed record ConnectorRawEvent
{
    public required string OrganizationId { get; init; }
    public required Guid ConnectorId { get; init; }

    /// <summary>When the observation occurred at the source. Serialized as ISO-8601 UTC.</summary>
    public required DateTimeOffset EventTime { get; init; }

    /// <summary>One of the ingest boundary's accepted categories, e.g. <c>erp</c>.</summary>
    public required string SourceCategory { get; init; }

    /// <summary>The connector's canonical source identity, e.g. <c>dynamics365_business_central</c>.</summary>
    public required string SourceSystem { get; init; }

    /// <summary>
    /// A stable, non-personal reference to the observed record — never free text, never a display name.
    /// </summary>
    public required string SourceRaw { get; init; }

    public required JsonObject Payload { get; init; }
}

/// <summary>
/// The CLOSED vocabulary of what the ingest boundary did with an event. A caller decides what to do
/// with a claim, a checkpoint and a run from this alone: raw status codes and response bodies stop here.
/// </summary>
public enum ConnectorDispatchOutcome
{
    /// <summary>
    /// The event was accepted and durably queued. Under the current contract this means HTTP 202 and
    /// NOTHING ELSE — see <see cref="IConnectorRawEventDispatcher"/>.
    /// </summary>
    Accepted,

    /// <summary>
    /// The boundary refused this event's CONTENT, and will refuse it identically forever. Terminal for
    /// that exact source version.
    /// </summary>
    PermanentRejected,

    /// <summary>The boundary could not answer now. The same event may be sent again later.</summary>
    TransientFailed,

    /// <summary>
    /// The boundary answered something this contract does not model — an unexpected success code, or a
    /// refusal that describes the DEPLOYMENT rather than the event. Never blamed on the record.
    /// </summary>
    ProtocolFailed,
}

/// <summary>
/// The dispatcher's answer: a closed outcome plus fixed, connector-authored text. It carries no HTTP
/// status, no headers and NO RESPONSE BODY — a vendor- or service-controlled string must not travel
/// into a run's error message, a log line or an operator's screen through this type.
/// </summary>
public readonly record struct ConnectorDispatchResult(ConnectorDispatchOutcome Outcome, string Message)
{
    public bool IsAccepted => Outcome == ConnectorDispatchOutcome.Accepted;

    public static ConnectorDispatchResult Accepted() =>
        new(ConnectorDispatchOutcome.Accepted, ConnectorDispatchMessages.Accepted);

    public static ConnectorDispatchResult PermanentRejected() =>
        new(ConnectorDispatchOutcome.PermanentRejected, ConnectorDispatchMessages.PermanentRejected);

    public static ConnectorDispatchResult TransientFailed() =>
        new(ConnectorDispatchOutcome.TransientFailed, ConnectorDispatchMessages.TransientFailed);

    public static ConnectorDispatchResult ProtocolFailed() =>
        new(ConnectorDispatchOutcome.ProtocolFailed, ConnectorDispatchMessages.ProtocolFailed);
}

/// <summary>Fixed operator-facing text. No status code, no URL, no service response is interpolated.</summary>
public static class ConnectorDispatchMessages
{
    public const string Accepted = "The event was accepted by the ingest boundary.";

    public const string PermanentRejected =
        "The ingest boundary rejected this event's content and will not accept it unchanged.";

    public const string TransientFailed =
        "The ingest boundary is temporarily unavailable. The event will be retried by a later sync.";

    public const string ProtocolFailed =
        "The ingest boundary answered outside its expected contract. Check the ingest deployment.";
}
