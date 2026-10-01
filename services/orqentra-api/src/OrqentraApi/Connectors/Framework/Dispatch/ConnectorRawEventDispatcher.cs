using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using OrqentraApi.Common;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;
using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Connectors.Framework.Dispatch;

/// <summary>
/// The production ingest dispatcher: one event, one POST, one closed verdict.
///
/// THE DESTINATION IS INTERNAL AND COMES FROM APPLICATION CONFIGURATION. It is a different trust
/// boundary from a vendor API: no outbound host policy applies, and — crucially — NO CONNECTOR
/// CONFIGURATION AND NO SOURCE RECORD MAY INFLUENCE IT. The URL is composed once, from configuration
/// only, and validated as an absolute http/https address at composition time.
///
/// EVERY DISPATCH IS AUTHENTICATED (Item 12, S5a). Before the ingest request is even built, the dispatcher
/// obtains a short-lived, organization-scoped IAM service token for the event's TRUSTED organization from
/// <see cref="IIngestServiceTokenProvider"/>, inside the same single dispatch deadline, and sends it as
/// <c>Authorization: Bearer</c>. This is the ONE generic place authentication happens — no connector holds
/// a token, a client or an IAM address. One acquisition per dispatch, one POST per dispatch: an ingest 401
/// or 403 is an ANSWER, classified like any other, never a trigger to fetch another token and replay.
///
/// SERIALIZATION IS DETERMINISTIC. The payload is a <see cref="JsonObject"/> whose insertion order the
/// serializer preserves, and no property is written by reflection over a dictionary, so the same source
/// version always produces the same bytes. That stability is what lets the ingest boundary's own
/// idempotency key absorb a retry of an ambiguous dispatch.
///
/// THE BODY IS NEVER READ. The verdict comes from the status code alone; the response is disposed
/// without materializing content, so no service-controlled string can reach a log or an operator.
/// </summary>
public sealed class ConnectorRawEventDispatcher(
    IHttpClientFactory httpClientFactory,
    IOptions<ConnectorIngestOptions> options,
    IIngestServiceTokenProvider serviceTokens,
    ILogger<ConnectorRawEventDispatcher> logger,
    TimeSpan? dispatchDeadline = null)
    : IConnectorRawEventDispatcher
{
    /// <summary>
    /// The deadline this instance enforces. Injected ONLY so a test can drive a millisecond bound and prove
    /// the timer behaviourally instead of waiting fifteen seconds; production composition passes nothing and
    /// therefore gets <see cref="DispatchDeadline"/>.
    /// </summary>
    private readonly TimeSpan _deadline = dispatchDeadline ?? DispatchDeadline;

    /// <summary>
    /// The named client. Registered in the composition root with an INFINITE <see cref="HttpClient.Timeout"/>
    /// and the ambient behaviours off — see <see cref="DispatchDeadline"/> for why the timeout moved here.
    /// </summary>
    public const string ClientName = "connector-ingest";

    /// <summary>
    /// ITEM 11, O3a — THE ONE AUTHORITATIVE DEADLINE FOR A DISPATCH, owned here rather than by the client.
    ///
    /// WHY IT MOVED. Two timers cannot both be authoritative. When <see cref="HttpClient.Timeout"/> held the
    /// bound, a stall was classified by whichever timer happened to win, and the client's timer surfaces as a
    /// bare cancellation that carries no evidence about whether the request was transmitted. One linked
    /// deadline, created here and cancelled here, makes the classification deterministic.
    ///
    /// IT COVERS DNS, CONNECT, TLS, THE REQUEST BODY AND THE RESPONSE HEADERS — and nothing after, because
    /// nothing after is read.
    /// </summary>
    public static readonly TimeSpan DispatchDeadline = TimeSpan.FromSeconds(15);

    /// <summary>The ingest endpoint a connector posts one raw event to.</summary>
    public const string EventsPath = ConnectorIngestOptionsValidator.EventsPath;

    /// <summary>The header that carries the operation's request id to orqentra-ingest.</summary>
    public const string RequestIdHeader = "X-Request-Id";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// RUNTIME EVENT-TYPE H1c-F3 — the run's frozen event-type fence. Built here from the
    /// <see cref="ConnectorEventTypeFence"/> the caller holds and from nothing else: no inbound request header,
    /// body field or configuration value is ever copied onto this request.
    /// </summary>
    public const string EventTypeFenceHeader = ConnectorEventTypeFence.HeaderName;

    public async Task<ConnectorDispatchResult> DispatchAsync(
        ConnectorRawEvent rawEvent,
        ConnectorEventTypeFence fence,
        ConnectorRequestProvenance provenance,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rawEvent);
        ArgumentNullException.ThrowIfNull(fence);

        var endpoint = ResolveEndpoint();
        var body = Serialize(rawEvent);

        // THE OPERATION'S REQUEST ID, OR NONE. Only a canonical id is forwarded, verbatim; a null (System) or
        // non-canonical one is simply not sent, and orqentra-ingest mints its own. It is never minted here —
        // a per-event id would fork the one trace an operation is supposed to have — and the provenance
        // address is never read at all.
        var requestId = RequestIdFormat.IsValid(provenance.RequestId) ? provenance.RequestId : null;

        // ONE deadline for the whole dispatch — token acquisition AND the exchange — linked to the caller's
        // token so whichever ends first ends this dispatch. The client carries no timeout of its own (Item 11,
        // O3a) and the IAM exchange's own 5-second bound lives inside this one, so the 15 seconds the Odoo
        // claim lease counts on are not enlarged.
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // WHETHER THE SEND WAS ENTERED IS THE ONLY EVIDENCE OF NON-DELIVERY THERE WILL EVER BE. Once
        // SendAsync has been called nothing observable afterwards distinguishes "cancelled before the first
        // byte" from "cancelled after ingest accepted the request", so the flag is read, never re-derived.
        var sendStarted = false;

        try
        {
            exchange.CancelAfter(_deadline);

            // Cancelled before the send was entered: nothing was transmitted and we can prove it.
            if (ct.IsCancellationRequested)
                throw new OperationCanceledException(ct);

            // ── THE SERVICE TOKEN, BEFORE ANY INGEST REQUEST EXISTS (Item 12, S5a) ─────────────────────
            // The organization is the event's TRUSTED execution organization — never payload text — and the
            // provider refuses a non-canonical one rather than rewriting it, because this exact string is
            // also the body's organization_id and one side of ingest's S3b equality check.
            var acquisition = await serviceTokens.GetAsync(rawEvent.OrganizationId, exchange.Token);
            if (acquisition.Token is not { } token)
                return AcquisitionFailed(acquisition.Failure, requestId);

            // The request — and the bearer credential on it — is built only once a token exists.
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            token.ApplyTo(request.Headers);
            if (requestId is not null)
                request.Headers.Add(RequestIdHeader, requestId);

            // EXACTLY ONE fence value, constructed from the run's frozen fence. Never logged: the generation is
            // protocol state, and the classification below logs only the status and the request id.
            request.Headers.Add(EventTypeFenceHeader, fence.HeaderValue);

            var client = httpClientFactory.CreateClient(ClientName);

            sendStarted = true;

            // ResponseHeadersRead: the verdict is the status line, so no body is ever buffered.
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);

            return Classify((int)response.StatusCode, requestId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // THE CALLER STOPPED US. It stays a cancellation — converting it into an ordinary failure would
            // let a caller read "you stopped me" as "the platform refused" — but it now carries the one fact
            // the caller cannot reconstruct: whether anything went out.
            throw new ConnectorDispatchCanceledException(
                sendStarted
                    ? ConnectorDeliveryCertainty.PossiblyDelivered
                    : ConnectorDeliveryCertainty.DefinitelyNotSent,
                ct);
        }
        catch (OperationCanceledException)
        {
            // OUR OWN DEADLINE, not the caller's. AFTER the send was entered it says nothing about delivery:
            // it fires because no RESPONSE arrived in time, and ingest answers 202 only after its publish
            // resolves, so a slow answer is indistinguishable from a lost one. BEFORE the send — the deadline
            // expired while a service token was still being acquired — no ingest request existed at all.
            var certainty = sendStarted
                ? ConnectorDeliveryCertainty.PossiblyDelivered
                : ConnectorDeliveryCertainty.DefinitelyNotSent;

            logger.LogWarning(
                "Raw event dispatch exceeded the dispatch deadline certainty={Certainty} request_id={RequestId}",
                certainty, requestId);

            return ConnectorDispatchResult.TransientFailed(certainty);
        }
        catch (HttpRequestException ex)
        {
            // NO EXCEPTION OBJECT REACHES THE LOGGER (Item 11, O3a). HttpRequestException.ToString() prints
            // inner exceptions, and the inner here is typically a SocketException naming the INTERNAL ingest
            // address and port. The exception is CLASSIFIED and then DROPPED: what survives is a closed
            // enum, not a service-controlled string, so there is nothing to redact.
            var certainty = ConnectorDispatchTransport.CertaintyOf(ex);

            logger.LogWarning(
                "Raw event dispatch failed at the transport layer certainty={Certainty} request_id={RequestId}",
                certainty, requestId);

            return ConnectorDispatchResult.TransientFailed(certainty);
        }
    }

    /// <summary>
    /// ITEM 12, S5a — A SERVICE TOKEN COULD NOT BE OBTAINED, SO NO INGEST REQUEST WAS EVER BUILT.
    ///
    /// Every branch is provably before the send, so every branch is <see cref="ConnectorDeliveryCertainty.DefinitelyNotSent"/>.
    /// IAM availability (transport, the acquisition deadline, 429, 5xx) is transient and uses the existing
    /// release-eligible pair; everything else — credentials refused, IAM misconfigured or answering outside its
    /// contract, a non-canonical organization, the credential back-off — blames the DEPLOYMENT and uses the
    /// narrow <see cref="ConnectorDispatchResult.ProtocolFailedBeforeSend"/>. Only the closed kind is logged.
    /// </summary>
    private ConnectorDispatchResult AcquisitionFailed(IngestServiceTokenFailure? failure, string? requestId)
    {
        var kind = failure ?? IngestServiceTokenFailure.MalformedResponse;
        logger.LogWarning(
            "Ingest service token unavailable; nothing was sent kind={Kind} request_id={RequestId}",
            kind, requestId);

        return IngestServiceTokenFailures.IsTransient(kind)
            ? ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent)
            : ConnectorDispatchResult.ProtocolFailedBeforeSend();
    }

    /// <summary>
    /// 202 is acceptance and nothing else. 400/413 blame the EVENT and are terminal for it. 401/403/404
    /// and any unexpected 2xx blame the DEPLOYMENT — they must never mark a source record permanently
    /// failed, because the ledger has no delete and a misconfigured endpoint would poison every record
    /// it touched. 409 is the ingest event-type fence refusal (H1c-F3): the run is superseded, nothing was
    /// published. Everything else is a transient service condition.
    ///
    /// <paramref name="requestId"/> is already canonical or null; it is logged so a failed dispatch can be tied to
    /// the operation that made it, and it never influences the verdict.
    /// </summary>
    private ConnectorDispatchResult Classify(int status, string? requestId)
    {
        if (status == (int)HttpStatusCode.Accepted)
            return ConnectorDispatchResult.Accepted();

        if (status is >= 200 and < 300)
        {
            logger.LogWarning(
                "Ingest answered an unexpected success status {Status}; only 202 means durably queued request_id={RequestId}",
                status, requestId);
            return ConnectorDispatchResult.ProtocolFailed();
        }

        if (status is (int)HttpStatusCode.BadRequest or (int)HttpStatusCode.RequestEntityTooLarge)
        {
            logger.LogWarning(
                "Ingest rejected an event's content status={Status} request_id={RequestId}", status, requestId);
            return ConnectorDispatchResult.PermanentRejected();
        }

        if (status is (int)HttpStatusCode.Unauthorized
                   or (int)HttpStatusCode.Forbidden
                   or (int)HttpStatusCode.NotFound)
        {
            logger.LogWarning(
                "Ingest refused the dispatch deployment-wide status={Status} request_id={RequestId}", status, requestId);
            return ConnectorDispatchResult.ProtocolFailed();
        }

        // RUNTIME EVENT-TYPE H1c-F3 — 409 ON THE EVENT ENDPOINT IS THE INGEST FENCE REFUSAL (DF-3), decided by the
        // status alone (the body is never read). The ingest contract refuses a stale, unknown, missing or malformed
        // fence BEFORE any raw publish (enforced from H1c-F4; the current ingest never answers 409), so it is
        // definitely not sent. The fence value is not logged.
        if (status == (int)HttpStatusCode.Conflict)
        {
            logger.LogWarning(
                "Ingest refused the run's event-type fence; the run is superseded request_id={RequestId}", requestId);
            return ConnectorDispatchResult.FenceRejected();
        }

        logger.LogWarning("Ingest dispatch failed status={Status} request_id={RequestId}", status, requestId);
        return ConnectorDispatchResult.TransientFailed();
    }

    private string Serialize(ConnectorRawEvent rawEvent)
    {
        // Built explicitly, in a fixed order, from the closed contract: no reflection over a model whose
        // property order could change, and no dictionary whose order is incidental.
        var root = new JsonObject
        {
            ["organization_id"] = rawEvent.OrganizationId,
            ["connector_id"] = rawEvent.ConnectorId.ToString("D"),
            ["event_time"] = EventTimeText(rawEvent),
            ["source_category"] = rawEvent.SourceCategory,
            ["source_system"] = rawEvent.SourceSystem,
            ["source_raw"] = rawEvent.SourceRaw,
            ["payload"] = rawEvent.Payload.DeepClone(),
        };

        return root.ToJsonString(SerializerOptions);
    }

    /// <summary>
    /// ITEM 11, O3a — THE EVENT'S IDENTITY-BEARING TIMESTAMP TEXT.
    ///
    /// <c>event_time</c> is not a display field: orqentra-ingest hashes it VERBATIM into the key that decides
    /// whether two submissions are the same event. So this method has exactly two behaviours and no third.
    ///
    /// NO WIRE TEXT SUPPLIED — the platform format, unchanged since Item 10, which is what Business Central
    /// emits and must keep emitting.
    ///
    /// WIRE TEXT SUPPLIED — that exact text, after it has been proven bounded, exactly ISO-8601, UTC, and the
    /// SAME INSTANT as <see cref="ConnectorRawEvent.EventTime"/>. It is returned byte-for-byte; normalizing a
    /// value whose whole purpose is preservation would defeat it. A value that disagrees with the typed
    /// instant throws rather than winning, so the typed field always remains the meaning.
    /// </summary>
    internal static string EventTimeText(ConnectorRawEvent rawEvent)
        => rawEvent.EventTimeWire is null
            ? rawEvent.EventTime.ToUniversalTime().ToString(
                "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
            : ConnectorEventTimeWire.Validate(rawEvent.EventTimeWire, rawEvent.EventTime);

    /// <summary>
    /// The internal ingest address, from VALIDATED application configuration only — never a raw
    /// configuration lookup scattered through production code, and never anything tenant-supplied: a
    /// connector's configuration schema has no URL field, and a continuation link cannot become a
    /// dispatch destination.
    ///
    /// The shape was already proven at startup, so this only composes the route, appending it EXACTLY
    /// once to the configured base.
    /// </summary>
    private string ResolveEndpoint()
    {
        var configured = options.Value.IngestBaseUrl;

        if (string.IsNullOrWhiteSpace(configured))
        {
            // Unreachable when the host validated its options; kept so a hand-constructed instance
            // cannot dispatch to nowhere silently.
            throw new InvalidOperationException(
                "Connectors:IngestBaseUrl is not configured (environment: Connectors__IngestBaseUrl).");
        }

        return new Uri(new Uri(configured.Trim().TrimEnd('/') + "/", UriKind.Absolute),
            EventsPath.TrimStart('/')).ToString();
    }
}
