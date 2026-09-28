using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>Shared fixtures for the Item 12 S4 service-token tests.</summary>
internal static class S4
{
    public const string OrgA = "5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b";
    public const string OrgB = "00000000-0000-0000-0000-000000000001";
    public const string OrgC = "c0a80121-7f4e-4b2a-9d3c-5e6f7a8b9c0d";

    public const string ClientId = "orqentra-api-connector-dispatch";
    // Canaries: unique text that must never surface anywhere but where it belongs.
    public const string SecretCanary = "CANARYsecret4f1e9b27d3c8a06e5f41b7c2d9e03a8f6";
    public const string TokenCanary = "CANARYtoken8d2c6e";
    public const string BodyCanary = "CANARYbody5a91";

    public static string Jws(string marker = TokenCanary) => $"eyJhbGciOiJSUzI1NiJ9.{marker}.c2lnbmF0dXJl";

    public static IamServiceTokenOptions Options(string baseUrl = "http://127.0.0.1:59999") => new()
    {
        BaseUrl = baseUrl,
        ClientId = ClientId,
        ClientSecret = SecretCanary,
    };

    public static string GrantJson(string token, int expiresIn = 300)
        => $"{{\"accessToken\":\"{token}\",\"expiresIn\":{expiresIn}}}";
}

/// <summary>A clock tests move by hand.</summary>
internal sealed class S4Clock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now = _now.Add(by);
    public void Set(DateTimeOffset at) => _now = at;
}

/// <summary>Captures EVERY channel of a log call: template output, state values and the exception object.</summary>
internal sealed class S4LogSink<T> : ILogger<T>
{
    public ConcurrentQueue<string> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var sb = new StringBuilder(formatter(state, exception));
        if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
            foreach (var (key, value) in pairs)
                sb.Append(" | ").Append(key).Append('=').Append(value);
        if (exception is not null)
            sb.Append(" | ").Append(exception);
        Entries.Enqueue(sb.ToString());
    }

    public string All => string.Join("\n", Entries);
}

/// <summary>An IHttpClientFactory handing out clients over one handler, composed as S5 will compose them.</summary>
internal sealed class S4ClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public int Created { get; private set; }

    public HttpClient CreateClient(string name)
    {
        name.Should().Be(IamServiceTokenClient.ClientName);
        Created++;
        var client = new HttpClient(handler, disposeHandler: false);
        IamServiceTokenHttp.ConfigureClient(client);
        return client;
    }
}

/// <summary>What a stubbed IAM saw.</summary>
internal sealed record S4Seen(HttpMethod Method, Uri Uri, string Headers, string? ContentType, string Body);

/// <summary>A scripted, in-process IAM: records each request fully, then answers as told.</summary>
internal sealed class S4ScriptedHandler(Func<S4Seen, CancellationToken, Task<HttpResponseMessage>> respond)
    : HttpMessageHandler
{
    public ConcurrentQueue<S4Seen> Seen { get; } = new();

    public static S4ScriptedHandler Answer(HttpStatusCode status, string? body = null, bool chunked = false)
        => new((_, _) => Task.FromResult(Response(status, body, chunked)));

    public static HttpResponseMessage Response(HttpStatusCode status, string? body, bool chunked = false)
    {
        var response = new HttpResponseMessage(status);
        if (body is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            response.Content = chunked
                ? new StreamContent(new UnknownLengthStream(bytes))
                : new ByteArrayContent(bytes);
            response.Content.Headers.ContentType = new("application/json");
        }
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var seen = new S4Seen(request.Method, request.RequestUri!, request.Headers.ToString(),
            request.Content?.Headers.ContentType?.MediaType, body);
        Seen.Enqueue(seen);
        return await respond(seen, ct);
    }
}

/// <summary>A readable stream that reports no length, so HttpClient cannot learn the size up front.</summary>
internal sealed class UnknownLengthStream(byte[] data) : Stream
{
    private int _position;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = Math.Min(count, Math.Min(997, data.Length - _position));
        Array.Copy(data, _position, buffer, offset, n);
        _position += n;
        return n;
    }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A body that FAILS if anyone reads it — proves a status-only classification never touched it.</summary>
internal sealed class PoisonContent : HttpContent
{
    public bool Read { get; private set; }
    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        Read = true;
        throw new InvalidOperationException(S4.BodyCanary);
    }
    protected override bool TryComputeLength(out long length) { length = 64; return true; }
}

/// <summary>
/// A raw loopback HTTP/1.1 server, so tests exercise the REAL SocketsHttpHandler from
/// <see cref="IamServiceTokenHttp.CreatePrimaryHandler"/>: redirects, stalls and streamed bodies.
/// </summary>
internal sealed class S4LoopbackServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, NetworkStream, CancellationToken, Task> _respond;
    private readonly Task _loop;

    public ConcurrentQueue<string> RequestLines { get; } = new();

    public S4LoopbackServer(Func<string, NetworkStream, CancellationToken, Task> respond)
    {
        _respond = respond;
        _listener.Start();
        _loop = Task.Run(AcceptLoop);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    var stream = client.GetStream();
                    var head = await ReadHeadAsync(stream, _stop.Token);
                    if (head is null) return;
                    RequestLines.Enqueue(head.Split("\r\n")[0]);
                    try { await _respond(head, stream, _stop.Token); } catch { /* client went away */ }
                }
            });
        }
    }

    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new List<byte>();
        var one = new byte[1];
        try
        {
            while (true)
            {
                if (await stream.ReadAsync(one, ct) == 0) return null;
                buffer.Add(one[0]);
                if (buffer.Count >= 4 && buffer[^4] == '\r' && buffer[^3] == '\n' && buffer[^2] == '\r' && buffer[^1] == '\n')
                    break;
            }
            var head = Encoding.ASCII.GetString(buffer.ToArray());
            var lengthLine = head.Split("\r\n").FirstOrDefault(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
            if (lengthLine is not null)
            {
                var remaining = int.Parse(lengthLine["Content-Length:".Length..].Trim());
                var body = new byte[remaining];
                var read = 0;
                while (read < remaining)
                    read += await stream.ReadAsync(body.AsMemory(read), ct);
            }
            return head;
        }
        catch { return null; }
    }

    public static async Task WriteAsync(NetworkStream stream, string text, CancellationToken ct)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try { await _loop.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
    }
}

internal static class S4Factory
{
    public static IamServiceTokenClient Client(
        HttpMessageHandler handler, IamServiceTokenOptions? options = null, TimeProvider? time = null,
        TimeSpan? deadline = null, S4LogSink<IamServiceTokenClient>? log = null)
        => new(new S4ClientFactory(handler), Microsoft.Extensions.Options.Options.Create(options ?? S4.Options()),
            log ?? new S4LogSink<IamServiceTokenClient>(), time, deadline);
}
