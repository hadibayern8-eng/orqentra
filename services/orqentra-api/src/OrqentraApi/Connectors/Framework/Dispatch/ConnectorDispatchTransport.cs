using System.Globalization;
using System.Net.Http;
using System.Net.Sockets;

namespace OrqentraApi.Connectors.Framework.Dispatch;

/// <summary>
/// ITEM 11, O3a — THE ONE PLACE THE PLATFORM DECIDES WHETHER A FAILED DISPATCH TRANSMITTED ANYTHING.
///
/// WHY IT IS HERE AND NOT IN A CONNECTOR. This is knowledge about HTTP and sockets, not about Odoo, Business
/// Central or any vendor. Before O3a it lived privately inside the Odoo sync orchestrator, which meant the
/// second connector that needed it would either duplicate it or — far worse — approximate it. Transport truth
/// belongs to the transport boundary, once.
///
/// THE PROOF IS STRUCTURAL, NEVER TEXTUAL. Classification reads <see cref="HttpRequestException.HttpRequestError"/>
/// and, for one case, the DIRECT inner exception. It never reads a message, and it never walks an exception
/// chain: a nested <see cref="SocketException"/> means some other layer wrapped it, and the wrapping layer may
/// itself have been mid-exchange. "Ambiguous" is the answer whenever the shape is not exactly one of the
/// proven forms, including for every enum value that does not exist yet.
/// </summary>
internal static class ConnectorDispatchTransport
{
    /// <summary>
    /// What a transport failure proves about delivery.
    ///
    /// ONLY THREE SHAPES ARE PROOF OF NON-DELIVERY, and each is argued from the protocol rather than from
    /// what a runtime happened to return:
    ///
    ///   * <see cref="HttpRequestError.NameResolutionError"/> — no address was ever obtained, so no connection
    ///     was attempted and no byte was written.
    ///
    ///   * <see cref="HttpRequestError.ConnectionError"/> carrying a DIRECT
    ///     <see cref="SocketError.ConnectionRefused"/> — the peer's stack answered our SYN with a RST. The
    ///     connection never reached ESTABLISHED, so nothing was ever handed to it. A reset of an ESTABLISHED
    ///     connection is <see cref="SocketError.ConnectionReset"/>, a different code, and is NOT on this list.
    ///
    ///   * <see cref="HttpRequestError.ConnectionError"/> carrying a DIRECT
    ///     <see cref="SocketError.AddressNotAvailable"/> — the LOCAL endpoint could not be assigned. That
    ///     fails at bind/connect, before any destination is contacted at all.
    ///
    /// DELIBERATELY ABSENT: <see cref="SocketError.HostUnreachable"/> and
    /// <see cref="SocketError.NetworkUnreachable"/>. They are ICMP-derived and the socket API permits them on
    /// a SEND over an already-connected socket, so a route that disappears mid-exchange reports exactly these.
    /// They are not proof on their own, and admitting them would mean trusting a wrapper's shape to rule out
    /// the post-send case — the very runtime-dependent reasoning this classifier exists to avoid. The cost is
    /// a delay for those records, which is the right direction to be wrong in.
    /// </summary>
    internal static ConnectorDeliveryCertainty CertaintyOf(HttpRequestException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return exception.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => ConnectorDeliveryCertainty.DefinitelyNotSent,

            HttpRequestError.ConnectionError when IsConnectAttemptFailure(exception.InnerException)
                => ConnectorDeliveryCertainty.DefinitelyNotSent,

            // SecureConnectionError, ProxyTunnelError, HttpProtocolError, ResponseEnded, InvalidResponse,
            // Unknown, and every value added to this enum after O3a.
            _ => ConnectorDeliveryCertainty.PossiblyDelivered,
        };
    }

    /// <summary>
    /// A socket error that CANNOT OCCUR ONCE A CONNECTION EXISTS, carried DIRECTLY rather than wrapped.
    /// The direct-only rule is the point: no chain walking, because depth is evidence that something else
    /// handled the failure first.
    /// </summary>
    private static bool IsConnectAttemptFailure(Exception? directInner) =>
        directInner is SocketException socket
        && socket.SocketErrorCode is SocketError.ConnectionRefused
                                  or SocketError.AddressNotAvailable;
}

/// <summary>
/// ITEM 11, O3a — CANCELLATION THAT STILL SAYS WHETHER ANYTHING WAS SENT.
///
/// WHY A TYPE AND NOT A RESULT. A cancelled caller must keep receiving a cancellation: converting it into an
/// ordinary failure result would let a caller mistake "you stopped me" for "the platform refused", and would
/// break every <c>catch (OperationCanceledException)</c> already written against this boundary. So this
/// DERIVES from <see cref="OperationCanceledException"/> — existing callers are unaffected — and adds the one
/// fact a claim-owning caller cannot reconstruct afterwards: whether the send had begun.
///
/// WHY THAT FACT CANNOT BE RECOVERED LATER. Once <c>SendAsync</c> has been entered, nothing observable from
/// outside distinguishes "cancelled before the first byte" from "cancelled after the request was written and
/// accepted". Only the dispatcher knows, and only at the moment it happens.
///
/// INTERNAL ON PURPOSE. Nothing outside this assembly consumes it, and a public exception type is a promise
/// to every future caller. External callers keep catching <see cref="OperationCanceledException"/>, which is
/// all the public contract ever offered.
/// </summary>
internal sealed class ConnectorDispatchCanceledException : OperationCanceledException
{
    internal ConnectorDispatchCanceledException(
        ConnectorDeliveryCertainty certainty, CancellationToken token)
        : base(ConnectorDispatchMessages.Canceled, token)
        => Certainty = certainty;

    /// <summary>
    /// <see cref="ConnectorDeliveryCertainty.DefinitelyNotSent"/> when cancellation was observed BEFORE the
    /// send was entered; <see cref="ConnectorDeliveryCertainty.PossiblyDelivered"/> once it had been.
    /// </summary>
    internal ConnectorDeliveryCertainty Certainty { get; }
}

/// <summary>
/// ITEM 11, O3a — VALIDATION FOR <see cref="ConnectorRawEvent.EventTimeWire"/>.
///
/// A PRESERVED SPELLING IS ONLY SAFE IF IT IS CHECKED. The wire text exists so a connector's existing
/// downstream event identity survives convergence; it must never become a second, unchecked source of truth
/// about WHEN something happened. Every accepted value therefore has to agree with the typed
/// <see cref="ConnectorRawEvent.EventTime"/> to the tick, and a disagreement FAILS CLOSED.
/// </summary>
internal static class ConnectorEventTimeWire
{
    /// <summary>
    /// A bound, so a malformed or hostile value cannot become an unbounded string on the wire. The longest
    /// shape this accepts is <c>yyyy-MM-ddTHH:mm:ss.fffffff+00:00</c> — 33 characters; the ceiling leaves
    /// room without admitting anything resembling a payload.
    /// </summary>
    internal const int MaxLength = 64;

    /// <summary>
    /// The CLOSED set of accepted shapes. Exact parsing, not <c>TryParse</c>: a permissive parser would admit
    /// space-separated and locale-shaped strings that are not ISO-8601 at all. <c>FFFFFFF</c> admits zero to
    /// seven fractional digits, which covers both representations Odoo emits today and the platform's own
    /// millisecond form.
    /// </summary>
    private static readonly string[] AcceptedFormats =
    [
        "yyyy-MM-ddTHH:mm:ss.FFFFFFFK",
        "yyyy-MM-ddTHH:mm:ssK",
    ];

    /// <summary>
    /// Returns <paramref name="wire"/> unchanged when it is a bounded, exact ISO-8601 UTC spelling of
    /// <paramref name="eventTime"/>; throws otherwise. The value is NEVER normalized after validation —
    /// normalizing it would defeat the entire purpose, which is byte preservation.
    ///
    /// THE OFFENDING VALUE IS NOT ECHOED. A refusal names the rule, not the input: this text can reach a log,
    /// and an event time is source data.
    /// </summary>
    internal static string Validate(string wire, DateTimeOffset eventTime)
    {
        if (string.IsNullOrEmpty(wire))
            throw Refuse("must not be empty");

        if (wire.Length > MaxLength)
            throw Refuse($"must be at most {MaxLength} characters");

        // AN EXPLICIT DESIGNATOR IS REQUIRED, AND THE OFFSET CHECK BELOW CANNOT SUBSTITUTE FOR IT.
        //
        // The `K` specifier MATCHES AN EMPTY OFFSET: "2026-01-15T10:30:00.0000000" parses happily and is
        // given the HOST's local offset. On a developer machine at UTC+03 that is caught by the zero-offset
        // rule below purely by accident — but this service runs in containers, whose local zone is normally
        // UTC, and there the offset would BE zero, the rule would pass, and a timestamp carrying no timezone
        // at all would be emitted verbatim. Downstream, an ISO-8601 string with no designator is read as
        // LOCAL time, so both the instant and the derived idempotency key would be wrong.
        //
        // The designator is therefore checked STRUCTURALLY, against the text, so the answer cannot depend on
        // where the process happens to be running.
        if (!HasExplicitUtcDesignator(wire))
            throw Refuse("must carry an explicit UTC designator, either 'Z' or a ±HH:MM offset");

        if (!DateTimeOffset.TryParseExact(
                wire, AcceptedFormats, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var parsed))
        {
            throw Refuse("must be an exact ISO-8601 timestamp, for example 2026-01-15T10:30:00.0000000Z");
        }

        if (parsed.Offset != TimeSpan.Zero)
            throw Refuse("must be expressed in UTC, with a zero offset");

        if (parsed.UtcTicks != eventTime.UtcTicks)
            throw Refuse("must denote exactly the same instant as EventTime");

        return wire;
    }

    /// <summary>
    /// Whether the text itself states its timezone: a trailing <c>Z</c>, or a trailing <c>±HH:MM</c>. Purely
    /// textual on purpose — it is the one check that must not be able to inherit an answer from the host.
    /// </summary>
    private static bool HasExplicitUtcDesignator(string wire)
        => wire.EndsWith('Z')
           || (wire.Length >= 6
               && (wire[^6] == '+' || wire[^6] == '-')
               && wire[^3] == ':');

    private static InvalidOperationException Refuse(string requirement)
        => new($"ConnectorRawEvent.EventTimeWire {requirement}.");
}
