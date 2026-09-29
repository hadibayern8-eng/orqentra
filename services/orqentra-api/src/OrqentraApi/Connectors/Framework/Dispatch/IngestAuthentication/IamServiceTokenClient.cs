using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

/// <summary>One IAM service-token exchange. The seam the caching provider is tested through.</summary>
public interface IIamServiceTokenExchange
{
    /// <summary>
    /// Exactly one HTTP attempt. Returns a token or a closed failure; throws only
    /// <see cref="OperationCanceledException"/>, and only for the CALLER's token.
    /// </summary>
    Task<IngestServiceTokenResult> ExchangeAsync(string organizationId, CancellationToken ct = default);
}

/// <summary>
/// ITEM 12, S4 — THE ONE HTTP EXCHANGE WITH <c>POST /v1/auth/service-token</c>.
///
/// REGISTERED (S5a). <c>ConnectorDispatchRegistration</c> registers it as a Singleton behind the caching
/// provider, with the named client composed by <see cref="IamServiceTokenHttp"/>.
///
/// THE REQUEST. Exactly three JSON properties — <c>clientId</c>, <c>clientSecret</c>,
/// <c>organizationId</c> — in the body of a POST to the one validated endpoint. The credentials never appear
/// in the URI, the query or a header, and NO <c>Authorization</c> header is sent to IAM.
///
/// THE RESPONSE. Only a 200 is read, under a 16 KiB cap enforced on the declared length AND on the bytes
/// actually streamed. Every other status is classified from the status line alone and its body is never
/// read — an internal service's error prose is not something to carry anywhere.
///
/// ONE DEADLINE, OWNED HERE. <see cref="AcquisitionDeadline"/> (5 s) covers DNS, connect, TLS, the request,
/// the response headers AND the streamed body, linked to the caller's token. The named client has an
/// infinite <see cref="HttpClient.Timeout"/>, so this is the only timer. The dispatcher runs the exchange inside the
/// existing 15-second dispatch deadline; the Odoo claim lease is not enlarged.
///
/// NOTHING ESCAPES. No exception object reaches the logger, no body is logged, no token, secret or URI
/// appears in any result or message: a failure is a closed <see cref="IngestServiceTokenFailure"/> plus, in
/// the log, at most an HTTP status integer.
/// </summary>
public sealed class IamServiceTokenClient : IIamServiceTokenExchange
{
    /// <summary>The named HttpClient; its primary handler is <see cref="IamServiceTokenHttp.CreatePrimaryHandler"/>.</summary>
    public const string ClientName = "iam-service-token";

    /// <summary>The acquisition's one deadline.</summary>
    public static readonly TimeSpan AcquisitionDeadline = TimeSpan.FromSeconds(5);

    /// <summary>The success-body cap. IAM's answer is a few hundred bytes.</summary>
    public const int MaxResponseBytes = 16 * 1024;

    /// <summary>IAM's own <c>expiresIn</c> contract (SERVICE_TOKEN_EXPIRES_IN, 120–900 s).</summary>
    public const int MinExpiresInSeconds = 120;
    public const int MaxExpiresInSeconds = 900;

    /// <summary>orqentra-ingest's S3a size bound; a larger token could never be accepted there.</summary>
    public const int MaxTokenLength = 8192;

    private static readonly Regex CompactJws = new(
        "^[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IamServiceTokenOptions _options;
    private readonly ILogger<IamServiceTokenClient> _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _deadline;
    private readonly Uri? _endpoint;
    private readonly bool _configured;

    public IamServiceTokenClient(
        IHttpClientFactory httpClientFactory,
        IOptions<IamServiceTokenOptions> options,
        ILogger<IamServiceTokenClient> logger,
        TimeProvider? time = null,
        TimeSpan? acquisitionDeadline = null)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        // Injected ONLY so a test can drive a millisecond bound; production passes nothing.
        _deadline = acquisitionDeadline ?? AcquisitionDeadline;

        _endpoint = IamServiceTokenDestination.TryResolveEndpoint(_options.BaseUrl);
        _configured = _endpoint is not null
                      && new IamServiceTokenOptionsValidator().Validate(null, _options).Succeeded;
    }

    public async Task<IngestServiceTokenResult> ExchangeAsync(string organizationId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!CanonicalOrganizationId.IsCanonical(organizationId))
            return Fail(IngestServiceTokenFailure.NonCanonicalOrganization);
        if (!_configured)
            return Fail(IngestServiceTokenFailure.ConfigurationInvalid);

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(RequestBody(organizationId), Encoding.UTF8, "application/json"),
        };

        var client = _httpClientFactory.CreateClient(ClientName);
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(ct);
        exchange.CancelAfter(_deadline);

        // Anchored BEFORE the request leaves: IAM stamps iat after receiving it, so start + expiresIn is never
        // later than the token's real exp.
        var requestStartedAt = _time.GetUtcNow();

        try
        {
            using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);

            var status = (int)response.StatusCode;
            if (status != (int)HttpStatusCode.OK)
            {
                var kind = ClassifyStatus(status);
                _logger.LogWarning("IAM service-token request refused status={Status} kind={Kind}", status, kind);
                return Fail(kind);
            }

            return await ReadGrantAsync(response, organizationId, requestStartedAt, exchange.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // THE CALLER STOPPED US. It stays a cancellation, with the caller's own token.
            throw new OperationCanceledException(ct);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("IAM service-token request exceeded its deadline kind={Kind}",
                IngestServiceTokenFailure.Timeout);
            return Fail(IngestServiceTokenFailure.Timeout);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // CLASSIFIED, THEN DROPPED. The exception's text and inner exceptions name the internal address.
            _logger.LogWarning("IAM service-token request failed at the transport layer kind={Kind}",
                IngestServiceTokenFailure.Transport);
            return Fail(IngestServiceTokenFailure.Transport);
        }
    }

    private string RequestBody(string organizationId)
        => new JsonObject
        {
            ["clientId"] = _options.ClientId,
            ["clientSecret"] = _options.ClientSecret,
            ["organizationId"] = organizationId,
        }.ToJsonString();

    private static IngestServiceTokenFailure ClassifyStatus(int status) => status switch
    {
        >= 300 and < 400 => IngestServiceTokenFailure.Redirected,
        400 => IngestServiceTokenFailure.BadRequest,
        401 => IngestServiceTokenFailure.CredentialsRejected,
        403 => IngestServiceTokenFailure.Forbidden,
        404 => IngestServiceTokenFailure.NotFound,
        429 => IngestServiceTokenFailure.RateLimited,
        >= 500 and < 600 => IngestServiceTokenFailure.Unavailable,
        _ => IngestServiceTokenFailure.UnexpectedStatus,
    };

    private async Task<IngestServiceTokenResult> ReadGrantAsync(
        HttpResponseMessage response, string organizationId, DateTimeOffset requestStartedAt, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            return Fail(IngestServiceTokenFailure.ResponseTooLarge);

        // One byte of headroom proves the stream exceeded the cap without buffering what follows. The buffer
        // held a live token, so it is cleared on every path.
        var buffer = new byte[MaxResponseBytes + 1];
        try
        {
            var read = 0;
            await using (var stream = await response.Content.ReadAsStreamAsync(ct))
            {
                int n;
                while (read < buffer.Length && (n = await stream.ReadAsync(buffer.AsMemory(read), ct)) > 0)
                    read += n;
            }

            if (read > MaxResponseBytes)
                return Fail(IngestServiceTokenFailure.ResponseTooLarge);

            return ParseGrant(buffer.AsSpan(0, read), organizationId, requestStartedAt);
        }
        finally
        {
            Array.Clear(buffer);
        }
    }

    private IngestServiceTokenResult ParseGrant(
        ReadOnlySpan<byte> body, string organizationId, DateTimeOffset requestStartedAt)
    {
        string? token = null;
        int? expiresIn = null;
        var expiryInvalid = false;

        try
        {
            var reader = new Utf8JsonReader(body, new JsonReaderOptions { MaxDepth = 4 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return Fail(IngestServiceTokenFailure.MalformedResponse);

            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                // EXACTLY two members, each once. A duplicate or an extra member is a shape IAM never sends.
                var name = reader.GetString()!;
                if (!seen.Add(name) || !reader.Read())
                    return Fail(IngestServiceTokenFailure.MalformedResponse);

                switch (name)
                {
                    case "accessToken" when reader.TokenType == JsonTokenType.String:
                        token = reader.GetString();
                        break;
                    case "expiresIn" when reader.TokenType == JsonTokenType.Number:
                        if (reader.TryGetInt32(out var seconds))
                            expiresIn = seconds;
                        else
                            expiryInvalid = true;
                        break;
                    default:
                        return Fail(IngestServiceTokenFailure.MalformedResponse);
                }
            }

            if (reader.Read())
                return Fail(IngestServiceTokenFailure.MalformedResponse);
        }
        catch (JsonException)
        {
            return Fail(IngestServiceTokenFailure.MalformedResponse);
        }

        if (string.IsNullOrEmpty(token) || token.Length > MaxTokenLength || !CompactJws.IsMatch(token))
            return Fail(IngestServiceTokenFailure.MalformedResponse);

        if (expiryInvalid || expiresIn is null
            || expiresIn < MinExpiresInSeconds || expiresIn > MaxExpiresInSeconds)
            return Fail(IngestServiceTokenFailure.InvalidExpiry);

        return IngestServiceTokenResult.Acquired(
            new IngestServiceToken(token, organizationId, requestStartedAt.AddSeconds(expiresIn.Value)));
    }

    private static IngestServiceTokenResult Fail(IngestServiceTokenFailure kind) => IngestServiceTokenResult.Failed(kind);
}

/// <summary>
/// The named client's primary handler, defined once so the production registration and the tests use the SAME
/// settings: redirects, cookies, proxy and decompression off; certificate validation at platform defaults.
/// A redirect is therefore a status the client classifies — it never receives a second request, and the
/// credentials in the body can never be replayed to the redirect target.
/// </summary>
public static class IamServiceTokenHttp
{
    public static SocketsHttpHandler CreatePrimaryHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
    };

    /// <summary>The client carries no timer of its own; <see cref="IamServiceTokenClient.AcquisitionDeadline"/> is the only one.</summary>
    public static void ConfigureClient(HttpClient client) => client.Timeout = Timeout.InfiniteTimeSpan;
}
