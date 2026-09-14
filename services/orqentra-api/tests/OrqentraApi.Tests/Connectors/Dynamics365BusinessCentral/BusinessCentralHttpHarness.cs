using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// The deterministic Microsoft. CI NEVER calls login.microsoftonline.com or
/// api.businesscentral.dynamics.com, and nothing in this harness can: it is an
/// <see cref="HttpMessageHandler"/> that answers from a scripted queue and records what it was asked.
///
/// IT SITS BENEATH THE REAL GUARD. Every helper here composes the PRODUCTION
/// <see cref="BusinessCentralOutboundGuardHandler"/> in front of it, so a guard test proves the
/// forbidden request never reached this recorder — which is the only evidence that actually means
/// "the request was not sent".
/// </summary>
public sealed class RecordingHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    /// <summary>Every request that got PAST the guard, in order.</summary>
    public List<HttpRequestMessage> Requests { get; } = [];

    public int CallCount => Requests.Count;

    /// <summary>Bodies captured at send time, because the content is disposed afterwards.</summary>
    public List<string> Bodies { get; } = [];

    public RecordingHttpHandler Respond(HttpStatusCode status, string body, string contentType = "application/json")
    {
        _responses.Enqueue(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, contentType),
        });
        return this;
    }

    /// <summary>A throttling answer that asks for a specific cool-off, as 502 and 503 documentedly do.</summary>
    public RecordingHttpHandler RespondWithRetryAfter(HttpStatusCode status, TimeSpan retryAfter)
    {
        _responses.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            response.Headers.TryAddWithoutValidation(
                "Retry-After", ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture));
            return response;
        });
        return this;
    }

    /// <summary>A redirect, with a Location the connector must never follow or dereference.</summary>
    public RecordingHttpHandler RespondRedirect(HttpStatusCode status, string location)
    {
        _responses.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status);
            response.Headers.Location = new Uri(location);
            return response;
        });
        return this;
    }

    /// <summary>
    /// Answers, and runs a side effect FIRST — the deterministic race window.
    ///
    /// The orchestrator calls the tester and then the compare-and-set with nothing in between, so the
    /// only place to move the configuration underneath a running test is inside the source response.
    /// That makes the stale-verification race reproducible without timing.
    /// </summary>
    public RecordingHttpHandler RespondAfter(
        Action beforeAnswering, HttpStatusCode status, string body)
    {
        _responses.Enqueue(_ =>
        {
            beforeAnswering();
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        });
        return this;
    }

    /// <summary>
    /// HEADERS PROMPTLY, THEN A BODY THAT NEVER ARRIVES.
    ///
    /// This is the case HttpClient.Timeout does NOT cover under ResponseHeadersRead, so it is the only
    /// shape that can prove the connector's own deadline is real. The stall honours the read token, so
    /// whichever cancellation arrives first — the operation deadline or the caller — ends it.
    /// </summary>
    public RecordingHttpHandler RespondWithStalledBody(HttpStatusCode status = HttpStatusCode.OK)
    {
        _responses.Enqueue(_ => new HttpResponseMessage(status) { Content = new StallingContent() });
        return this;
    }

    /// <summary>
    /// A body with NO Content-Length, as a chunked response has. The declared-length precheck cannot
    /// help here, so only the streaming limit+1 read can refuse it.
    /// </summary>
    public RecordingHttpHandler RespondWithoutContentLength(HttpStatusCode status, string body)
    {
        _responses.Enqueue(_ => new HttpResponseMessage(status) { Content = new LengthlessContent(body) });
        return this;
    }

    /// <summary>A client-side timeout: what HttpClient surfaces when its own timeout elapses.</summary>
    public RecordingHttpHandler RespondTimeout()
    {
        _responses.Enqueue(_ => throw new TaskCanceledException("simulated client timeout"));
        return this;
    }

    public RecordingHttpHandler RespondTransportFailure()
    {
        _responses.Enqueue(_ => throw new HttpRequestException("simulated transport failure"));
        return this;
    }

    /// <summary>
    /// A REQUEST-AWARE answer, for tests where two operations run CONCURRENTLY over one handler: a FIFO
    /// queue would hand run B the page scripted for run A. When set, it answers every request that the
    /// queue does not, so concurrency tests script by shape rather than by order.
    /// </summary>
    public RecordingHttpHandler Always(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        _always = answer;
        return this;
    }

    private Func<HttpRequestMessage, HttpResponseMessage>? _always;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Func<HttpRequestMessage, HttpResponseMessage>? scripted;

        lock (_gate)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? "" : request.Content.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult());
            scripted = _responses.Count > 0 ? _responses.Dequeue() : _always;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();

        if (scripted is null)
            throw new InvalidOperationException("The harness was asked for an unscripted response.");

        return scripted(request);
    }

    private readonly object _gate = new();
}

/// <summary>Content whose read stream stalls until the reader's token is cancelled.</summary>
public sealed class StallingContent : HttpContent
{
    private sealed class StallingStream : Stream
    {
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Infinite, but cancellable: the production deadline or the caller ends it, never a sleep.
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count)
            => ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new StallingStream());

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => Task.CompletedTask;

    // No length: a stalled body has none, exactly as a chunked response has none.
    protected override bool TryComputeLength(out long length)
    {
        length = -1;
        return false;
    }
}

/// <summary>Content that delivers real bytes but reports NO Content-Length.</summary>
public sealed class LengthlessContent(string body) : HttpContent
{
    private readonly byte[] _payload = Encoding.UTF8.GetBytes(body);

    protected override Task<Stream> CreateContentReadStreamAsync()
        => Task.FromResult<Stream>(new MemoryStream(_payload, writable: false));

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        => stream.WriteAsync(_payload, 0, _payload.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = -1;
        return false;
    }
}

/// <summary>
/// An <see cref="IHttpClientFactory"/> that mirrors the PRODUCTION pipeline for the two Business
/// Central clients: the real guard handler in front of the recorder, the real base address, and the
/// same infinite HttpClient timeout. A unit test therefore exercises the composition the application
/// registers.
/// </summary>
public sealed class BusinessCentralClientFactory(RecordingHttpHandler handler) : IHttpClientFactory
{
    public RecordingHttpHandler Handler { get; } = handler;

    public HttpClient CreateClient(string name)
    {
        DelegatingHandler guard = name switch
        {
            BusinessCentralEndpointPolicy.TokenClientName =>
                new BusinessCentralTokenGuardHandler(NullLogger<BusinessCentralTokenGuardHandler>.Instance),
            BusinessCentralEndpointPolicy.ApiClientName =>
                new BusinessCentralApiGuardHandler(NullLogger<BusinessCentralApiGuardHandler>.Instance),
            _ => throw new InvalidOperationException($"Unexpected client name '{name}'."),
        };

        guard.InnerHandler = Handler;

        return new HttpClient(guard, disposeHandler: false)
        {
            BaseAddress = new Uri(name == BusinessCentralEndpointPolicy.TokenClientName
                ? BusinessCentralEndpointPolicy.TokenOrigin
                : BusinessCentralEndpointPolicy.ApiOrigin),
            // MIRRORS PRODUCTION: the named clients are registered with an infinite HttpClient.Timeout
            // so the connector's own deadline is the ONLY timer. A second one here would end a stalled
            // body on its own and the deadline tests would prove nothing.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }
}

/// <summary>Shared S2 fixtures. Both fake values are distinctive so a leak is trivially searchable.</summary>
public static class BusinessCentralS2Fixtures
{
    public const string ClientSecret = "bc-s2-fixture-secret-NOT-A-REAL-CREDENTIAL";
    public const string AccessToken = "bc-s2-fixture-access-token-NOT-A-REAL-TOKEN";

    public static readonly Guid TenantId = Guid.Parse("0bc10000-0000-4000-8000-00000000e001");
    public static readonly Guid ClientId = Guid.Parse("0bc10000-0000-4000-8000-00000000c001");
    public static readonly Guid CompanyId = Guid.Parse("0bc10000-0000-4000-8000-00000000f001");
    public static readonly Guid OtherCompanyId = Guid.Parse("0bc10000-0000-4000-8000-00000000f002");

    public const string EnvironmentName = "production";

    public static string TokenSuccessBody(string token = AccessToken, string tokenType = "Bearer")
        => $$"""{"token_type":"{{tokenType}}","expires_in":3599,"access_token":"{{token}}"}""";

    /// <summary>
    /// The AADSTS shape Microsoft actually returns, INCLUDING error_description, trace and correlation
    /// ids — present precisely so tests can prove none of it escapes into a message, log or audit row.
    /// </summary>
    public static string TokenErrorBody(string error)
        => $$"""
           {"error":"{{error}}",
            "error_description":"AADSTS7000215: LEAK-CANARY-ERROR-DESCRIPTION",
            "error_codes":[7000215],
            "trace_id":"LEAK-CANARY-TRACE",
            "correlation_id":"LEAK-CANARY-CORRELATION"}
           """;

    public static string CompanyBody(Guid id, string name = "LEAK-CANARY-COMPANY-NAME")
        => $$"""{"@odata.context":"ctx","value":[{"id":"{{id:D}}","name":"{{name}}","displayName":"{{name}}"}]}""";

    public static string EmptyCompanyBody() => """{"@odata.context":"ctx","value":[]}""";
}
