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
    ILogger<ConnectorRawEventDispatcher> logger)
    : IConnectorRawEventDispatcher
{
    /// <summary>The named client, registered with an explicit timeout in the composition root.</summary>
    public const string ClientName = "connector-ingest";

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

        try
        {
            // ResponseHeadersRead: the verdict is the status line, so no body is ever buffered.
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct);

            return Classify((int)response.StatusCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The client's own deadline, not the caller's. The event may or may not have been accepted:
            // the caller owns that ambiguity, and transient is the only honest answer here.
            logger.LogWarning("Raw event dispatch exceeded the ingest deadline");
            return ConnectorDispatchResult.TransientFailed();
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Raw event dispatch failed at the transport layer");
            return ConnectorDispatchResult.TransientFailed();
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
            ["event_time"] = rawEvent.EventTime.ToUniversalTime().ToString(
                "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["source_category"] = rawEvent.SourceCategory,
            ["source_system"] = rawEvent.SourceSystem,
            ["source_raw"] = rawEvent.SourceRaw,
            ["payload"] = rawEvent.Payload.DeepClone(),
        };

        return root.ToJsonString(SerializerOptions);
    }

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
