using System.Net;
using System.Text.Json;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// ONE OAuth 2.0 client-credentials token request, and nothing else.
///
/// NO CACHE, ANYWHERE. Not static, not IMemoryCache, not a field on this class, not in the runtime
/// configuration, not in Vault and not in PostgreSQL. The contract is explicit — credentials are
/// "retrieved from Vault at runtime, never cached beyond the current request" — and an access token
/// derived from one is the same material. Two test connections therefore make two token requests,
/// which a test asserts.
///
/// RAW HTTP RATHER THAN MSAL, DELIBERATELY. Microsoft documents the plain form POST as fully
/// supported ("Any HTTP client can be used"). MSAL's central feature is a token cache, which is the
/// one behaviour this slice must not have.
///
/// expires_in IS NOT USED FOR CONTROL FLOW. The token is spent milliseconds after it is issued, so
/// there is no expiry arithmetic, no clock and no TimeProvider here.
/// </summary>
public sealed class BusinessCentralTokenClient(
    IHttpClientFactory httpClientFactory,
    BusinessCentralHttpDeadlines deadlines,
    ILogger<BusinessCentralTokenClient> logger)
{
    public async Task<BusinessCentralTokenResult> AcquireAsync(
        Guid entraTenantId,
        Guid clientId,
        string clientSecret,
        CancellationToken ct)
    {
        var path = BusinessCentralEndpointPolicy.TokenPath(entraTenantId);

        // FormUrlEncodedContent, never a hand-built body. Microsoft requires the secret and the scope
        // to be URL-encoded, and a secret containing a plus or a slash is exactly what a hand-rolled
        // body silently corrupts into an authentication failure nobody can explain.
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId.ToString("D"),
            ["client_secret"] = clientSecret,
            ["scope"] = BusinessCentralEndpointPolicy.Scope,
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Options.Set(BusinessCentralOutboundOptions.ExpectedTokenPath, path);

        var client = httpClientFactory.CreateClient(BusinessCentralEndpointPolicy.TokenClientName);

        // ONE DEADLINE FOR THE WHOLE EXCHANGE — send, headers AND body.
        //
        // ResponseHeadersRead means HttpClient's own timeout would stop at the headers, so a server
        // that answers promptly and then stalls the body would hold this operation open. The linked
        // source covers every byte, and the caller's token still wins instantly because it is the
        // thing this source is linked TO.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(deadlines.Token);

        try
        {
            // ResponseHeadersRead: the body is read under our own cap below, not buffered whole first.
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);

            var body = await BusinessCentralResponseReader.ReadBoundedAsync(
                response, BusinessCentralEndpointPolicy.TokenResponseMaxBytes, deadline.Token);

            if (body is null)
            {
                logger.LogWarning(
                    "Business Central token response exceeded the {Limit}-byte cap",
                    BusinessCentralEndpointPolicy.TokenResponseMaxBytes);
                return BusinessCentralTokenResult.Fail(BusinessCentralSourceMessages.TokenResponseInvalid);
            }

            // Redirects are disabled on the handler, so a 3xx arrives here as an ordinary response.
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                logger.LogWarning(
                    "Business Central token request answered {Status}; redirects are not followed",
                    (int)response.StatusCode);
                return BusinessCentralTokenResult.Fail(BusinessCentralSourceMessages.UnexpectedRedirect);
            }

            return response.IsSuccessStatusCode
                ? ParseToken(body, response.StatusCode)
                : ClassifyFailure(body, response.StatusCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // OUR deadline fired, anywhere in the exchange. Caller cancellation is excluded by the
            // filter and propagates untouched — it must never be reported as a source failure.
            logger.LogWarning("Business Central token exchange exceeded its deadline");
            return BusinessCentralTokenResult.Fail(BusinessCentralSourceMessages.IdentityTimedOut);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Business Central token request failed at the transport layer");
            return BusinessCentralTokenResult.Fail(BusinessCentralSourceMessages.IdentityUnavailable);
        }
    }

    /// <summary>
    /// Strict parsing. A response that is not exactly what the protocol promises is refused rather
    /// than salvaged — a token this connector cannot fully understand is one it must not send.
    /// </summary>
    private BusinessCentralTokenResult ParseToken(string body, HttpStatusCode status)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind is not JsonValueKind.Object)
                return Invalid("the token response was not a JSON object", status);

            if (!root.TryGetProperty("access_token", out var tokenElement)
                || tokenElement.ValueKind is not JsonValueKind.String
                || string.IsNullOrEmpty(tokenElement.GetString()))
            {
                return Invalid("the token response carried no access_token", status);
            }

            // RFC 6749 defines token_type as case-insensitive, and Microsoft returns "Bearer".
            // The comparison is ordinal-IGNORE-CASE deliberately, and a test pins that "bearer" works.
            if (!root.TryGetProperty("token_type", out var typeElement)
                || typeElement.ValueKind is not JsonValueKind.String
                || !string.Equals(typeElement.GetString(), "Bearer", StringComparison.OrdinalIgnoreCase))
            {
                return Invalid("the token response declared an unexpected token_type", status);
            }

            return BusinessCentralTokenResult.Ok(new BusinessCentralAccessToken(tokenElement.GetString()!));
        }
        catch (JsonException)
        {
            return Invalid("the token response was not valid JSON", status);
        }
    }

    private BusinessCentralTokenResult Invalid(string reason, HttpStatusCode status)
    {
        // The reason is a fixed internal phrase, not vendor text, and the body is never logged.
        logger.LogWarning(
            "Business Central token response rejected: {Reason} (status {Status})", reason, (int)status);
        return BusinessCentralTokenResult.Fail(BusinessCentralSourceMessages.TokenResponseInvalid);
    }

    /// <summary>
    /// Classification from the MACHINE-READABLE error field and the HTTP status only.
    ///
    /// Microsoft documents "error" as the field to react to, and says of "error_description":
    /// "Never use this field to react to an error in your code." It also disclaims the stability of
    /// the AADSTS numeric codes. So neither is parsed, and neither is ever surfaced or logged.
    /// </summary>
    private BusinessCentralTokenResult ClassifyFailure(string body, HttpStatusCode status)
    {
        var error = TryReadErrorCode(body);

        logger.LogWarning(
            "Business Central token request refused status={Status} error={Error}",
            (int)status, error ?? "(none)");

        if ((int)status == 429 || (int)status >= 500)
            return BusinessCentralTokenResult.Fail(BusinessCentralSourceMessages.IdentityUnavailable);

        return error switch
        {
            "invalid_client" => BusinessCentralTokenResult.Fail(
                BusinessCentralSourceMessages.CredentialsRejected),

            "unauthorized_client" => BusinessCentralTokenResult.Fail(
                BusinessCentralSourceMessages.ApplicationNotAuthorized),

            // The one token error Microsoft documents as retryable — reported, never retried here.
            "temporarily_unavailable" => BusinessCentralTokenResult.Fail(
                BusinessCentralSourceMessages.IdentityUnavailable),

            // invalid_scope, invalid_request, invalid_grant, unsupported_grant_type, invalid_resource
            // and anything else Microsoft may add: a configuration-shaped refusal.
            _ => BusinessCentralTokenResult.Fail(BusinessCentralSourceMessages.TokenRequestRefused),
        };
    }

    /// <summary>The error string, or null. Nothing else is read out of the body.</summary>
    private static string? TryReadErrorCode(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind is JsonValueKind.Object
                   && document.RootElement.TryGetProperty("error", out var error)
                   && error.ValueKind is JsonValueKind.String
                ? error.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
