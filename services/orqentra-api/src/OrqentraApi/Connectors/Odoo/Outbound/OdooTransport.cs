using System.Buffers;
using System.Net;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>What one bounded exchange produced. The body is null unless it was read and fitted under the cap.</summary>
public sealed record OdooExchangeOutcome(HttpStatusCode Status, OdooBoundedBody? Body, bool BodyTooLarge)
{
    public bool IsSuccess => (int)Status is >= 200 and <= 299;
}

/// <summary>
/// ITEM 11, O2b — ONE EXCHANGE, ONE DEADLINE, ONE CEILING.
///
/// Every Odoo request — source or ingest — goes through here, so the transport rules live in ONE place instead
/// of being re-stated at twenty call sites where one could be forgotten:
///   * the destination is declared, so O2a's guard admits the request;
///   * ONE <see cref="CancellationTokenSource"/> linked to the caller is cancelled after the category deadline,
///     and that single token covers DNS, connect, TLS, send, headers AND every byte of the body;
///   * the response is streamed with <c>ResponseHeadersRead</c> — nothing is buffered by HttpClient;
///   * the body is read only when the caller wants it, and only under <paramref name="maxBytes"/>.
///
/// WHO CANCELLED DECIDES WHAT IT MEANS. If OUR deadline fired, this throws a fixed-message
/// <see cref="OdooTransportException"/>. If the CALLER's token fired — a caller who went away, an O1 model
/// budget, Discovery's operation budget — the <see cref="OperationCanceledException"/> propagates untouched and
/// the caller classifies it, because only the caller knows which of its own budgets that was.
/// </summary>
public static class OdooTransport
{
    public static async Task<OdooExchangeOutcome> SendAsync(
        HttpClient client,
        HttpRequestMessage request,
        string declaredOrigin,
        TimeSpan deadline,
        int maxBytes,
        string timeoutMessage,
        CancellationToken ct,
        bool readBodyOnFailure = false,
        ArrayPool<byte>? pool = null)
    {
        OdooOutboundDeclaration.Declare(request, declaredOrigin);

        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(ct);
        exchange.CancelAfter(deadline);

        try
        {
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);

            if (!response.IsSuccessStatusCode && !readBodyOnFailure)
                return new OdooExchangeOutcome(response.StatusCode, null, false);

            var body = await OdooResponseReader.ReadBoundedAsync(response, maxBytes, exchange.Token, pool);
            return new OdooExchangeOutcome(response.StatusCode, body, body is null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // OUR deadline, anywhere in the exchange. A cancelled caller is excluded by the filter and its
            // exception propagates: it is never reported as a source failure.
            throw new OdooTransportException(timeoutMessage);
        }
    }

    /// <summary>
    /// ONE INGEST DISPATCH, under one deadline covering DNS, connect, TLS, the request body, the headers and
    /// whatever is read afterwards.
    ///
    /// NO DESTINATION DECLARATION. O2a's guard governs where a TENANT can send Orqentra — the Odoo source. The
    /// ingest endpoint is Orqentra's own, configured by the operator, and is not reached through that boundary.
    ///
    /// A SUCCESSFUL RESPONSE BODY IS NEVER READ: acceptance is the status, and the connector has no use for the
    /// bytes. A failure body is read only when <paramref name="failureBodyMaxBytes"/> is positive — the caller
    /// then owns the returned lease — and even then only under that cap, because a rejection message is a
    /// diagnostic, not a payload.
    /// </summary>
    public static async Task<OdooExchangeOutcome> SendIngestAsync(
        HttpClient client,
        HttpRequestMessage request,
        TimeSpan deadline,
        string timeoutMessage,
        CancellationToken ct,
        int failureBodyMaxBytes = 0,
        ArrayPool<byte>? pool = null)
    {
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(ct);
        exchange.CancelAfter(deadline);

        try
        {
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);

            if (response.IsSuccessStatusCode || failureBodyMaxBytes <= 0)
                return new OdooExchangeOutcome(response.StatusCode, null, false);

            var body = await OdooResponseReader.ReadBoundedAsync(
                response, failureBodyMaxBytes, exchange.Token, pool);
            return new OdooExchangeOutcome(response.StatusCode, body, body is null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new OdooTransportException(timeoutMessage);
        }
    }
}

/// <summary>
/// ITEM 11, O2b — ODOO'S OWN INGEST CLIENT.
///
/// SEPARATE FROM THE GENERIC ONE ON PURPOSE. The generic <c>connector-ingest</c> client carries a 15-second
/// <c>HttpClient.Timeout</c>, and Business Central's dispatcher depends on exactly that. Odoo now owns an
/// explicit per-dispatch deadline instead, which requires an INFINITE client timeout — so Odoo gets its own
/// named client rather than changing a client another connector relies on.
/// </summary>
public static class OdooIngestClient
{
    public const string Name = "odoo-ingest";
}
