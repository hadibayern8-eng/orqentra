using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace OrqentraApi.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The Business Central standard API v2.0 client. It performs exactly TWO kinds of read: the company
/// probe that a connection test rests on (S2), and the minimal entity-collection probe Discovery uses
/// to learn whether an approved entity is readable (S4). Nothing else.
///
/// WHY THE COMPANIES COLLECTION AND NOT THE SINGLETON. Microsoft's API reference documents
/// GET companies (the collection); the companies(guid) singleton appears only in prose on two other
/// pages. A connection test is the wrong place to depend on the less-documented shape, so this filters
/// the documented collection and then verifies the answer itself.
///
/// THE FILTER IS NOT TRUSTED. $filter and $top bound what the service should return, but success
/// requires exactly one row whose id EQUALS the configured company. A service that ignored the filter,
/// or an environment holding a different company, therefore fails the probe rather than passing it.
///
/// NO BUSINESS DOCUMENTS IN THE COMPANY PROBE. It never touches an entity collection: proving a company
/// resolves needs no customer data, and per-entity accessibility belongs to the Discovery probe, which
/// asks each collection for at most one opaque id. Nothing from any response body — not a company name,
/// not a display name, not a returned id — reaches a message, a log, an audit row or the API response.
/// </summary>
public sealed class BusinessCentralApiClient(
    IHttpClientFactory httpClientFactory,
    BusinessCentralHttpDeadlines deadlines,
    ILogger<BusinessCentralApiClient> logger)
{
    public async Task<BusinessCentralSourceResult> ProbeCompanyAsync(
        string environmentName,
        Guid companyId,
        BusinessCentralAccessToken token,
        CancellationToken ct)
    {
        var prefix = BusinessCentralEndpointPolicy.ApiPrefix(environmentName);
        var path = BusinessCentralEndpointPolicy.CompanyProbePath(environmentName, companyId);

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        request.Options.Set(BusinessCentralOutboundOptions.ExpectedApiPrefix, prefix);

        var client = httpClientFactory.CreateClient(BusinessCentralEndpointPolicy.ApiClientName);

        // ONE DEADLINE FOR THE WHOLE EXCHANGE — send, headers AND body. See the token client: under
        // ResponseHeadersRead, HttpClient's own timeout would stop at the headers, so a stalled body
        // would be unbounded. The caller's token still wins instantly.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(deadlines.Api);

        try
        {
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);

            var status = (int)response.StatusCode;

            // AllowAutoRedirect is false, so a 3xx is a response, not a followed hop. The Location
            // header is never read and never dereferenced.
            if (status is >= 300 and < 400)
            {
                logger.LogWarning(
                    "Business Central company probe answered {Status}; redirects are not followed", status);
                return BusinessCentralSourceResult.Fail(BusinessCentralSourceMessages.UnexpectedRedirect);
            }

            if (!response.IsSuccessStatusCode)
                return ClassifyFailure(response.StatusCode);

            var body = await BusinessCentralResponseReader.ReadBoundedAsync(
                response, BusinessCentralEndpointPolicy.ApiResponseMaxBytes, deadline.Token);

            if (body is null)
            {
                logger.LogWarning(
                    "Business Central company probe response exceeded the {Limit}-byte cap",
                    BusinessCentralEndpointPolicy.ApiResponseMaxBytes);
                return BusinessCentralSourceResult.Fail(
                    BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            }

            return MatchesConfiguredCompany(body, companyId);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Business Central company probe exceeded its deadline");
            return BusinessCentralSourceResult.Fail(BusinessCentralSourceMessages.BusinessCentralTimedOut);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Business Central company probe failed at the transport layer");
            return BusinessCentralSourceResult.Fail(
                BusinessCentralSourceMessages.BusinessCentralUnavailable);
        }
    }

    /// <summary>
    /// S4 DISCOVERY: ONE bounded probe of ONE approved entity collection — <c>$top=1&amp;$select=id</c> —
    /// classified into a closed result.
    ///
    /// Same named client, same guard, same single deadline over send, headers and body, same response
    /// cap, and no retry. The caller has already proved the company with the SAME token in the SAME
    /// operation, which is the baseline that lets an entity-level 401, 403 or 404 be recorded as a fact
    /// about that entity. It does not prove WHY a refusal happened, and the result never claims to.
    ///
    /// CLASSIFICATION IS BY HTTP STATUS ONLY. Microsoft's error codes are not documented as a stable or
    /// exhaustive list, and its messages are human text, so no response body is read on a failure path.
    /// </summary>
    public async Task<BusinessCentralEntityProbeResult> ProbeEntityCollectionAsync(
        string environmentName,
        Guid companyId,
        BusinessCentralDiscoveryEntity entity,
        BusinessCentralAccessToken token,
        CancellationToken ct)
    {
        var prefix = BusinessCentralEndpointPolicy.ApiPrefix(environmentName);
        var path = BusinessCentralEndpointPolicy.EntityCollectionProbePath(environmentName, companyId, entity);
        var entityKey = BusinessCentralEndpointPolicy.EntitySourceKey(entity);

        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        request.Options.Set(BusinessCentralOutboundOptions.ExpectedApiPrefix, prefix);

        var client = httpClientFactory.CreateClient(BusinessCentralEndpointPolicy.ApiClientName);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(deadlines.Api);

        try
        {
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);

            var status = (int)response.StatusCode;

            // Redirects are disabled, so a 3xx is an answer. Its Location is never read.
            if (status is >= 300 and < 400)
            {
                logger.LogWarning(
                    "Business Central entity probe {Entity} answered {Status}; redirects are not followed",
                    entityKey, status);
                return BusinessCentralEntityProbeResult.Fail(BusinessCentralSourceMessages.UnexpectedRedirect);
            }

            if (status is 401 or 403)
            {
                logger.LogInformation(
                    "Business Central entity probe {Entity} was refused status={Status}", entityKey, status);
                return BusinessCentralEntityProbeResult.AccessDenied();
            }

            if (status == 404)
            {
                logger.LogInformation(
                    "Business Central entity probe {Entity} reported the entity absent status={Status}",
                    entityKey, status);
                return BusinessCentralEntityProbeResult.NotAvailable();
            }

            // Only a 200 carries a collection. Any other status — 400, 405, 410, 413, 429, 5xx, or an
            // unexpected 2xx — is not an entity fact and fails the discovery.
            if (status != 200)
                return ClassifyEntityFailure(entityKey, status);

            var body = await BusinessCentralResponseReader.ReadBoundedAsync(
                response, BusinessCentralEndpointPolicy.ApiResponseMaxBytes, deadline.Token);

            if (body is null)
            {
                logger.LogWarning(
                    "Business Central entity probe {Entity} response exceeded the {Limit}-byte cap",
                    entityKey, BusinessCentralEndpointPolicy.ApiResponseMaxBytes);
                return BusinessCentralEntityProbeResult.Fail(
                    BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            }

            return InterpretCollection(entityKey, body);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Business Central entity probe {Entity} exceeded its deadline", entityKey);
            return BusinessCentralEntityProbeResult.Fail(BusinessCentralSourceMessages.BusinessCentralTimedOut);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Business Central entity probe {Entity} failed at the transport layer", entityKey);
            return BusinessCentralEntityProbeResult.Fail(BusinessCentralSourceMessages.BusinessCentralUnavailable);
        }
    }

    /// <summary>
    /// THE MINIMAL-DATA RESPONSE CONTRACT. A JSON object whose <c>value</c> is an array of ZERO or ONE
    /// rows, and a row must carry a GUID <c>id</c>. An empty array is a readable, currently empty
    /// collection — never "unavailable".
    ///
    /// A server that returned more than one row ignored <c>$top</c>, and one whose row has no usable id
    /// did not honour <c>$select=id</c>: either way the source failed the contract this probe relies on
    /// to stay minimal, so the discovery fails closed instead of accepting it. Nothing else in the
    /// payload is read, and the id itself is only validated — never logged, returned or persisted.
    /// </summary>
    private BusinessCentralEntityProbeResult InterpretCollection(string entityKey, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind is not JsonValueKind.Object
                || !root.TryGetProperty("value", out var value)
                || value.ValueKind is not JsonValueKind.Array)
            {
                logger.LogWarning(
                    "Business Central entity probe {Entity} returned an unexpected response shape", entityKey);
                return BusinessCentralEntityProbeResult.Fail(
                    BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            }

            var rows = value.GetArrayLength();
            if (rows > 1)
            {
                logger.LogWarning(
                    "Business Central entity probe {Entity} returned {Count} rows for a single-row probe",
                    entityKey, rows);
                return BusinessCentralEntityProbeResult.Fail(
                    BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            }

            if (rows == 1)
            {
                var row = value[0];
                if (row.ValueKind is not JsonValueKind.Object
                    || !row.TryGetProperty("id", out var id)
                    || id.ValueKind is not JsonValueKind.String
                    || !Guid.TryParse(id.GetString(), out _))
                {
                    logger.LogWarning(
                        "Business Central entity probe {Entity} returned a row without a usable id", entityKey);
                    return BusinessCentralEntityProbeResult.Fail(
                        BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
                }
            }

            return BusinessCentralEntityProbeResult.Accessible();
        }
        catch (JsonException)
        {
            logger.LogWarning("Business Central entity probe {Entity} response was not valid JSON", entityKey);
            return BusinessCentralEntityProbeResult.Fail(
                BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
        }
    }

    /// <summary>
    /// Every non-fact status. 408, 429 and the 5xx range are the documented transient answers; anything
    /// else is a response this connector did not ask for. Both fail the discovery, and neither is retried.
    /// </summary>
    private BusinessCentralEntityProbeResult ClassifyEntityFailure(string entityKey, int status)
    {
        logger.LogWarning(
            "Business Central entity probe {Entity} failed status={Status}", entityKey, status);

        return status is 408 or 429 or (>= 500 and <= 599)
            ? BusinessCentralEntityProbeResult.Fail(BusinessCentralSourceMessages.BusinessCentralUnavailable)
            : BusinessCentralEntityProbeResult.Fail(BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
    }

    /// <summary>
    /// Success requires EXACTLY ONE returned company whose id is the configured one. Zero rows, more
    /// than one row, or a different id are all failures — a test that passed on "something came back"
    /// would certify a configuration pointing at the wrong company.
    /// </summary>
    private BusinessCentralSourceResult MatchesConfiguredCompany(string body, Guid companyId)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            if (root.ValueKind is not JsonValueKind.Object
                || !root.TryGetProperty("value", out var value)
                || value.ValueKind is not JsonValueKind.Array)
            {
                logger.LogWarning("Business Central company probe returned an unexpected response shape");
                return BusinessCentralSourceResult.Fail(
                    BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            }

            if (value.GetArrayLength() != 1)
            {
                logger.LogWarning(
                    "Business Central company probe returned {Count} companies for the configured id",
                    value.GetArrayLength());
                return BusinessCentralSourceResult.Fail(BusinessCentralSourceMessages.CompanyNotResolved);
            }

            var first = value[0];
            if (first.ValueKind is not JsonValueKind.Object
                || !first.TryGetProperty("id", out var id)
                || id.ValueKind is not JsonValueKind.String
                || !Guid.TryParse(id.GetString(), out var returned))
            {
                logger.LogWarning("Business Central company probe returned a company without a usable id");
                return BusinessCentralSourceResult.Fail(
                    BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
            }

            if (returned != companyId)
            {
                // The returned id is NOT logged: it is a tenant-identifying value from a remote system.
                logger.LogWarning("Business Central returned a company other than the configured one");
                return BusinessCentralSourceResult.Fail(BusinessCentralSourceMessages.CompanyNotResolved);
            }

            return BusinessCentralSourceResult.Ok();
        }
        catch (JsonException)
        {
            logger.LogWarning("Business Central company probe response was not valid JSON");
            return BusinessCentralSourceResult.Fail(
                BusinessCentralSourceMessages.BusinessCentralResponseInvalid);
        }
    }

    /// <summary>
    /// Status classification. 401 and 403 get their own message because Microsoft's own setup
    /// documentation makes the cause specific and actionable: a correctly issued token is still
    /// refused until the app registration is enabled in Business Central with permission sets.
    /// </summary>
    private BusinessCentralSourceResult ClassifyFailure(HttpStatusCode statusCode)
    {
        var status = (int)statusCode;
        logger.LogWarning("Business Central company probe refused status={Status}", status);

        return status switch
        {
            401 or 403 => BusinessCentralSourceResult.Fail(
                BusinessCentralSourceMessages.BusinessCentralRefused),

            404 => BusinessCentralSourceResult.Fail(
                BusinessCentralSourceMessages.CompanyNotResolved),

            // Microsoft documents 429 and 503 as retry-with-cooldown, 504 as "split the request" and
            // 502 as a transient data-plane fault. S2 retries none of them: a connection test reports
            // and returns, and 408 joins them as the same operator-visible condition.
            408 or 429 or 502 or 503 or 504 => BusinessCentralSourceResult.Fail(
                BusinessCentralSourceMessages.BusinessCentralUnavailable),

            _ => BusinessCentralSourceResult.Fail(
                BusinessCentralSourceMessages.BusinessCentralResponseInvalid),
        };
    }
}
