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

    /// <summary>
    /// ITEM 11, O3a — THE EXACT <c>event_time</c> TEXT TO PUT ON THE WIRE, WHEN A CONNECTOR ALREADY HAS ONE.
    ///
    /// WHY THIS EXISTS AT ALL. orqentra-ingest derives an event's downstream identity as
    /// <c>sha256(source_system:connector_id:event_time:payload)</c> using the <c>event_time</c> STRING
    /// VERBATIM. So the textual representation is not a formatting preference — it is part of event identity,
    /// and changing it silently re-identifies every event a connector has ever sent.
    ///
    /// WHY A CLOSED FORMAT SELECTOR COULD NOT DO THIS. Odoo emits TWO representations of the same instant
    /// today: the <c>iso8601_with_timezone</c> parse branch renders a <c>DateTime</c> and ends in <c>Z</c>,
    /// while every other branch and both fallbacks render a <see cref="DateTimeOffset"/> and end in
    /// <c>+00:00</c>. Which one appears depends on WHICH PARSER BRANCH RAN over the source string, not on any
    /// property of the instant — and parsing either form back into a <see cref="DateTimeOffset"/> collapses
    /// the distinction, because both carry a zero offset. No enum over <see cref="EventTime"/> can therefore
    /// reproduce the existing bytes; only the original text can.
    ///
    /// IT IS NOT A FREE-FORM ESCAPE HATCH. It is <c>internal</c>, so it is not API surface and no external
    /// assembly can reach it. It is validated before it is used — bounded length, an exact ISO-8601 round-trip
    /// shape, a zero UTC offset, and the SAME INSTANT as <see cref="EventTime"/> to the tick. A value that
    /// disagrees with <see cref="EventTime"/> FAILS CLOSED rather than being silently preferred, so there are
    /// never two unchecked sources of event-time truth: <see cref="EventTime"/> remains the meaning and this is
    /// only its agreed spelling.
    ///
    /// NULL IS THE DEFAULT, AND THE DEFAULT IS THE PLATFORM FORMAT. Business Central passes nothing here and
    /// its bytes are therefore untouched by O3a.
    /// </summary>
    internal string? EventTimeWire { get; init; }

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

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — ingest refused this run's event-type FENCE: the connector's declaration changed
    /// after the run was admitted, so the run's frozen generation is superseded. The agreed ingest contract (DF-3;
    /// enforced from H1c-F4) answers it with HTTP 409 BEFORE any raw publish, so it is DEFINITELY NOT SENT.
    ///
    /// TERMINAL FOR THE CURRENT RUN, NOT FOR THE RECORD: the run must stop and must not resend under the same
    /// frozen fence; a later, independently admitted run with the current generation may send the same record.
    /// Not a content rejection, not a deployment fault, not a transient boundary failure, not a source failure.
    /// </summary>
    FenceRejected,
}

/// <summary>
/// ITEM 11, O3a — WHAT IS KNOWN ABOUT WHETHER THE EVENT REACHED THE BOUNDARY, as opposed to what the
/// boundary DECIDED about it. <see cref="ConnectorDispatchOutcome"/> answers "what should happen to this
/// record"; this answers "may it already have been published?".
///
/// THE TWO ARE INDEPENDENT AND MUST STAY SO. A caller that owns a dispatch claim needs the second question
/// answered before it may release the claim: releasing a claim whose event MAY have been published
/// re-dispatches an event the platform already holds, and duplicate suppression downstream is a finite Redis
/// window, not an exactly-once guarantee.
///
/// THIS IS NOT RETRYABILITY, NOT SOURCE HEALTH AND NOT A VENDOR FAILURE TAXONOMY. It says nothing about
/// whether a retry is wise, why the source is unhappy, or how an operator should read the failure. It is
/// DELIVERY CERTAINTY ONLY, and it is source-neutral: no connector's error vocabulary appears here.
///
/// NOTHING HERE CLAIMS EXACTLY-ONCE. <see cref="DefinitelyNotSent"/> is a statement about ONE attempt — that
/// this attempt transmitted nothing — never a promise that the event is absent from the platform.
/// </summary>
public enum ConnectorDeliveryCertainty
{
    /// <summary>
    /// THE CONSERVATIVE DEFAULT, AND DELIBERATELY THE ZERO VALUE. Delivery cannot be ruled out: the request
    /// may have been transmitted, and the boundary may already have published it. Anything not positively
    /// proven otherwise lands here, so a forgotten assignment on THIS dimension reads as "assume it may have
    /// arrived" rather than as a licence to re-send.
    ///
    /// THAT SAFETY IS ABOUT THIS ENUM ONLY, AND IT DOES NOT RESCUE A DEFAULT-CONSTRUCTED RESULT.
    /// <see cref="ConnectorDispatchOutcome.Accepted"/> is that enum's zero value, so
    /// <c>default(ConnectorDispatchResult)</c> reads as ACCEPTED with a null message — the single most
    /// dangerous value a claim-owning caller could act on, because accepted means "mark dispatched", which is
    /// terminal. A default is therefore NOT a dispatch verdict and must never be treated as one: every
    /// production result comes from one of the factories below, which is what makes the pairing trustworthy.
    /// </summary>
    PossiblyDelivered = 0,

    /// <summary>Exact HTTP 202 was received: the boundary accepted the event and durably queued it.</summary>
    Acknowledged = 1,

    /// <summary>
    /// AFFIRMATIVE PROOF that this attempt transmitted nothing — the name could not be resolved, or the
    /// connect attempt itself failed before any application byte could be written. The proof is narrow on
    /// purpose; see <c>ConnectorDispatchTransport</c>.
    /// </summary>
    DefinitelyNotSent = 2,
}

/// <summary>
/// The dispatcher's answer: a closed outcome plus fixed, connector-authored text. It carries no HTTP
/// status, no headers and NO RESPONSE BODY — a vendor- or service-controlled string must not travel
/// into a run's error message, a log line or an operator's screen through this type.
///
/// ITEM 11, O3a ADDED <see cref="Certainty"/> ADDITIVELY. It is an init-only member rather than a third
/// positional parameter precisely so that every existing construction, deconstruction and <c>switch</c> over
/// <see cref="Outcome"/> keeps compiling and keeps meaning what it meant: Business Central reads
/// <see cref="Outcome"/> and <see cref="Message"/> exactly as before and is free to ignore the new member.
/// </summary>
public readonly record struct ConnectorDispatchResult(ConnectorDispatchOutcome Outcome, string Message)
{
    public bool IsAccepted => Outcome == ConnectorDispatchOutcome.Accepted;

    /// <summary>
    /// What is known about whether the event reached the boundary. Defaults to
    /// <see cref="ConnectorDeliveryCertainty.PossiblyDelivered"/>, which is the safe assumption.
    /// </summary>
    public ConnectorDeliveryCertainty Certainty { get; init; }

    public static ConnectorDispatchResult Accepted() =>
        new(ConnectorDispatchOutcome.Accepted, ConnectorDispatchMessages.Accepted)
        { Certainty = ConnectorDeliveryCertainty.Acknowledged };

    /// <summary>
    /// The boundary ANSWERED, so something received the request. A refusal is never proof of non-delivery:
    /// ingest has no try/catch around its producer, and the address may traverse a gateway that synthesises a
    /// status, so a non-202 says only that some endpoint replied.
    /// </summary>
    public static ConnectorDispatchResult PermanentRejected() =>
        new(ConnectorDispatchOutcome.PermanentRejected, ConnectorDispatchMessages.PermanentRejected)
        { Certainty = ConnectorDeliveryCertainty.PossiblyDelivered };

    public static ConnectorDispatchResult TransientFailed(
        ConnectorDeliveryCertainty certainty = ConnectorDeliveryCertainty.PossiblyDelivered) =>
        new(ConnectorDispatchOutcome.TransientFailed, ConnectorDispatchMessages.TransientFailed)
        { Certainty = certainty };

    public static ConnectorDispatchResult ProtocolFailed() =>
        new(ConnectorDispatchOutcome.ProtocolFailed, ConnectorDispatchMessages.ProtocolFailed)
        { Certainty = ConnectorDeliveryCertainty.PossiblyDelivered };

    /// <summary>
    /// ITEM 12, S5a (frozen D5) — A PROTOCOL/CONFIGURATION FAILURE PROVEN BEFORE ANY INGEST SEND.
    ///
    /// Reached only when the dispatcher could not obtain an ingest service token for a non-transient reason
    /// (credentials refused, IAM misconfigured, a malformed IAM answer, a non-canonical organization, the
    /// credential back-off) — before the ingest request was even built. Its pairing is FIXED, not a
    /// parameter: <see cref="ConnectorDispatchOutcome.ProtocolFailed"/> WITH
    /// <see cref="ConnectorDeliveryCertainty.DefinitelyNotSent"/>. There is deliberately no general
    /// <c>ProtocolFailed(message, certainty)</c>: every factory pins one valid pair, and
    /// <see cref="ProtocolFailed()"/> — the verdict on an ingest HTTP ANSWER — stays
    /// <see cref="ConnectorDeliveryCertainty.PossiblyDelivered"/>.
    ///
    /// A claim-owning caller still does not release on this: Odoo Sync releases only on
    /// <c>TransientFailed + DefinitelyNotSent</c>, so the claim waits for its lease while the deployment is fixed.
    /// </summary>
    public static ConnectorDispatchResult ProtocolFailedBeforeSend() =>
        new(ConnectorDispatchOutcome.ProtocolFailed, ConnectorDispatchMessages.ProtocolFailed)
        { Certainty = ConnectorDeliveryCertainty.DefinitelyNotSent };

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — ingest answered 409 on the event endpoint: the run's fence is superseded. Its
    /// pairing is FIXED: <see cref="ConnectorDispatchOutcome.FenceRejected"/> WITH
    /// <see cref="ConnectorDeliveryCertainty.DefinitelyNotSent"/>, because the ingest contract refuses a fence
    /// before it publishes anything (H1c-F4 enforces it; until then ingest never answers 409 at all).
    /// </summary>
    public static ConnectorDispatchResult FenceRejected() =>
        new(ConnectorDispatchOutcome.FenceRejected, ConnectorDispatchMessages.FenceRejected)
        { Certainty = ConnectorDeliveryCertainty.DefinitelyNotSent };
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

    /// <summary>H1c-F3. Names no generation: the fence is protocol state, not operator data.</summary>
    public const string FenceRejected =
        "The ingest boundary refused this run's event-type fence: the connector's event-type declaration changed " +
        "after the run was admitted. Nothing was published; the next run continues under the current declaration.";

    /// <summary>
    /// ITEM 11, O3a. The caller stopped the dispatch. It says nothing about the boundary, because nothing
    /// about the boundary was learned — the delivery certainty carried alongside is the whole of what is
    /// known, and it names no internal service.
    /// </summary>
    public const string Canceled = "The dispatch was cancelled before it completed.";
}
