using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Connectors.Framework.Dispatch;

/// <summary>
/// The production ingest dispatcher: one event, one POST, one closed verdict.
///
/// THE DESTINATION IS INTERNAL AND COMES FROM APPLICATION CONFIGURATION. It is a different trust
/// boundary from a vendor API: no outbound host policy applies, and — crucially — NO CONNECTOR
/// CONFIGURATION AND NO SOURCE RECORD MAY INFLUENCE IT. The URL is composed once, from configuration
/// only, and validated as an absolute http/https address at composition time.
///
/// NO AUTHENTICATION IS SENT. The ingest service currently enforces none, and inventing a bearer token
/// that nothing validates would be security theatre that hides the real gap. The missing ingest
/// authentication is recorded platform debt, not something this connector slice papers over.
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

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public async Task<ConnectorDispatchResult> DispatchAsync(
        ConnectorRawEvent rawEvent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rawEvent);

        var endpoint = ResolveEndpoint();
        var body = Serialize(rawEvent);

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        var client = httpClientFactory.CreateClient(ClientName);

        // ONE deadline for the whole exchange, linked to the caller's token so whichever ends first ends
        // this dispatch. The client carries no timeout of its own (Item 11, O3a), so this is the only timer.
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

            sendStarted = true;

            // ResponseHeadersRead: the verdict is the status line, so no body is ever buffered.
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);

            return Classify((int)response.StatusCode);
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
            // OUR OWN DEADLINE, not the caller's — and it says nothing about delivery. It fires because no
            // RESPONSE arrived in time, and ingest answers 202 only after its publish resolves, so a slow
            // answer is indistinguishable from a lost one. Ambiguous is the only honest reading.
            logger.LogWarning(
                "Raw event dispatch exceeded the dispatch deadline certainty={Certainty}",
                ConnectorDeliveryCertainty.PossiblyDelivered);

            return ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.PossiblyDelivered);
        }
        catch (HttpRequestException ex)
        {
            // NO EXCEPTION OBJECT REACHES THE LOGGER (Item 11, O3a). HttpRequestException.ToString() prints
            // inner exceptions, and the inner here is typically a SocketException naming the INTERNAL ingest
            // address and port. The exception is CLASSIFIED and then DROPPED: what survives is a closed
            // enum, not a service-controlled string, so there is nothing to redact.
            var certainty = ConnectorDispatchTransport.CertaintyOf(ex);

            logger.LogWarning(
                "Raw event dispatch failed at the transport layer certainty={Certainty}", certainty);

            return ConnectorDispatchResult.TransientFailed(certainty);
        }
    }

    /// <summary>
    /// 202 is acceptance and nothing else. 400/413 blame the EVENT and are terminal for it. 401/403/404
    /// and any unexpected 2xx blame the DEPLOYMENT — they must never mark a source record permanently
    /// failed, because the ledger has no delete and a misconfigured endpoint would poison every record
    /// it touched. Everything else is a transient service condition.
    /// </summary>
    private ConnectorDispatchResult Classify(int status)
    {
        if (status == (int)HttpStatusCode.Accepted)
            return ConnectorDispatchResult.Accepted();

        if (status is >= 200 and < 300)
        {
            logger.LogWarning(
                "Ingest answered an unexpected success status {Status}; only 202 means durably queued",
                status);
            return ConnectorDispatchResult.ProtocolFailed();
        }

        if (status is (int)HttpStatusCode.BadRequest or (int)HttpStatusCode.RequestEntityTooLarge)
        {
            logger.LogWarning("Ingest rejected an event's content status={Status}", status);
            return ConnectorDispatchResult.PermanentRejected();
        }

        if (status is (int)HttpStatusCode.Unauthorized
                   or (int)HttpStatusCode.Forbidden
                   or (int)HttpStatusCode.NotFound)
        {
            logger.LogWarning("Ingest refused the dispatch deployment-wide status={Status}", status);
            return ConnectorDispatchResult.ProtocolFailed();
        }

        logger.LogWarning("Ingest dispatch failed status={Status}", status);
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
