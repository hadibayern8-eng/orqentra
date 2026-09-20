using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Text;
using FluentAssertions;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O2b — AN ODOO EXCHANGE IS BOUNDED IN TIME AND IN BYTES.
///
/// THE STALL THESE TESTS EXIST FOR WAS MEASURED, NOT ASSUMED. Odoo streams with <c>ResponseHeadersRead</c>, and
/// under that option <c>HttpClient.Timeout</c> stops governing once the headers arrive: on this runtime a
/// 2-second client timeout was still reading a stalled body twelve seconds later. Every test below therefore
/// drives the real production path — the same <see cref="OdooTransport"/>, the same reader, the same clients —
/// with MILLISECOND bounds, and every one of them is wrapped in a safety window that FAILS rather than hangs,
/// because a test that hangs when the bound regresses proves nothing to anybody reading a CI log.
///
/// A CEILING IS NOT A SUGGESTION. Exactly the cap is accepted, one byte more is refused, a declared
/// over-length body is refused before a byte is read, and a body that declares nothing is refused by what
/// actually arrives.
/// </summary>
public sealed class OdooTransportBoundsTests
{
    private const string BaseUrl = "https://odoo.example.com";

    /// <summary>How long a bounded exchange gets before the TEST declares the bound broken.</summary>
    private static readonly TimeSpan SafetyWindow = TimeSpan.FromSeconds(10);

    private static readonly OdooResponseLimits TinyLimits = new(
        Auth: 64, Metadata: 64, DataPage: 64, IngestFailure: 64);

    // ── DEADLINES ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task HeadersThatNeverArrive_EndAtTheDeadline_AsAFixedMessage()
    {
        using var client = InfiniteTimeoutClient(Handlers.HeadersNeverArrive());

        var error = await CaptureAsync(() => SendAsync(client, TimeSpan.FromMilliseconds(200), 1024));

        error.Should().BeOfType<OdooTransportException>()
            .Which.Message.Should().Be(OdooTransportMessages.SourceTimedOut);
    }

    [Fact]
    public async Task ABodyThatStallsAfterTheHeaders_StillEndsAtTheDeadline()
    {
        // THE MEASURED GAP. The headers arrive at once, one body byte is served, and the body then stops for
        // ever: this is the exchange HttpClient.Timeout does not bound under ResponseHeadersRead.
        var stall = new StallingStream();
        using var client = InfiniteTimeoutClient(Handlers.BodyStallsAfterHeaders(stall));

        var error = await CaptureAsync(() => SendAsync(client, TimeSpan.FromMilliseconds(200), 1024));

        // WHAT ENDED IT, NOT MERELY THAT IT ENDED. A fixed-message OdooTransportException can only come from
        // the transport's own catch, whose filter EXCLUDES a cancelled caller — so this one assertion rules out
        // both "the caller cancelled" and "some other fault", and names the deadline as the cause.
        error.Should().BeOfType<OdooTransportException>()
            .Which.Message.Should().Be(OdooTransportMessages.SourceTimedOut);

        // AND THE BODY READ HAD REALLY BEGUN: headers were delivered, a byte was consumed, and the read was
        // waiting on the stream when the deadline cancelled it. Without this the test could pass on a
        // connection that never reached the body at all.
        stall.BytesServed.Should().BeGreaterThan(0, "the body read started before it stalled");
        stall.WasCancelled.Should().BeTrue("the stalled read ended because its token was cancelled");

        // The safety window inside CaptureAsync remains the CI escape hatch: with no deadline on the body the
        // read never ends, and the window fails the test loudly instead of hanging the suite. It is NOT what
        // makes this test pass — the three assertions above are — and there is deliberately no elapsed-time
        // bound here, because a stopwatch threshold measures the machine rather than the transport contract.
    }

    [Fact]
    public async Task TheCallersCancellation_IsNeverReportedAsASourceTimeout()
    {
        using var client = InfiniteTimeoutClient(Handlers.BodyStallsAfterHeaders());
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        // The deadline is far away; the caller is the only thing that can end this exchange.
        var error = await CaptureAsync(() =>
            SendAsync(client, TimeSpan.FromSeconds(30), 1024, caller.Token));

        error.Should().BeAssignableTo<OperationCanceledException>(
            "a caller who went away is not a statement about Odoo");
        error.Should().NotBeOfType<OdooTransportException>();
    }

    /// <summary>
    /// THE CATEGORY MATRIX, MEASURED PER CALL. The probe waits inside the handler until the exchange's own token
    /// fires and records how long that took, so each call reports the deadline it was actually given — not the
    /// total of however many round trips a client method happens to make.
    /// </summary>
    [Theory]
    [InlineData("auth",      60,  500)]
    [InlineData("metadata",  300, 1100)]
    [InlineData("data_page", 800, 2500)]
    public async Task EachCategory_IsBoundedByItsOwnDeadline(string category, int floorMs, int ceilingMs)
    {
        // Distinct millisecond values, so which timer fired is observable rather than inferred.
        var deadlines = new OdooHttpDeadlines(
            Auth:               TimeSpan.FromMilliseconds(150),
            Metadata:           TimeSpan.FromMilliseconds(600),
            DataPage:           TimeSpan.FromMilliseconds(1500),
            Ingest:             TimeSpan.FromMilliseconds(150),
            DiscoveryOperation: TimeSpan.FromMinutes(5));

        var probe = new DeadlineProbeHandler();
        var client = new OdooXmlRpcClient(
            BaseUrl, new SingleClientFactory(probe), deadlines, OdooResponseLimits.Default);

        await WithinWindow(async () =>
        {
            switch (category)
            {
                case "auth":
                    await client.AuthenticateAsync("db", "user", "key");
                    break;
                case "metadata":
                    await client.GetAvailableFieldsAsync("db", 1, "key", "sale.order");
                    break;
                default:
                    await client.FetchRecordsAsync("db", 1, "key", "sale.order", null, ["id", "write_date"],
                        200, OdooSourceOrder.WriteDateAscIdAsc);
                    break;
            }
            return 0;
        });

        probe.Deadlines.Should().NotBeEmpty("the call must have reached the transport");
        probe.Deadlines.Should().AllSatisfy(d =>
        {
            d.Should().BeGreaterThan(TimeSpan.FromMilliseconds(floorMs),
                "a shorter category's deadline would end this call too early");
            d.Should().BeLessThan(TimeSpan.FromMilliseconds(ceilingMs),
                "a longer category's deadline would let this call run on");
        });
    }

    // ── BYTE CEILINGS ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ADeclaredLengthOverTheCap_IsRefusedWithoutReadingTheBody()
    {
        var body = Handlers.DeclaredLength(declared: 4096, actual: 8);
        using var client = InfiniteTimeoutClient(body.Handler);

        var outcome = await WithinWindow(() => SendAsync(client, TimeSpan.FromSeconds(5), maxBytes: 64));

        outcome.BodyTooLarge.Should().BeTrue();
        outcome.Body.Should().BeNull();
        body.WasRead.Should().BeFalse("a header claiming more than the cap costs one comparison, not a read");
    }

    [Fact]
    public async Task ABodyThatDeclaresNothing_IsRefusedByWhatActuallyArrives()
    {
        // Chunked: no Content-Length at all, so only the bytes on the wire can catch it.
        using var client = InfiniteTimeoutClient(Handlers.Undeclared(new byte[65]));

        var outcome = await WithinWindow(() => SendAsync(client, TimeSpan.FromSeconds(5), maxBytes: 64));

        outcome.BodyTooLarge.Should().BeTrue();
        outcome.Body.Should().BeNull();
    }

    [Theory]
    [InlineData(63, false)]
    [InlineData(64, false)]
    [InlineData(65, true)]
    public async Task TheCapIsExact(int size, bool refused)
    {
        using var client = InfiniteTimeoutClient(Handlers.Undeclared(new byte[size]));

        var outcome = await WithinWindow(() => SendAsync(client, TimeSpan.FromSeconds(5), maxBytes: 64));

        outcome.BodyTooLarge.Should().Be(refused);
        if (!refused)
        {
            outcome.Body.Should().NotBeNull();
            outcome.Body!.Length.Should().Be(size);
            outcome.Body.Dispose();
        }
    }

    [Fact]
    public async Task AFailedStatus_ReadsNoBody_UnlessTheCallerAsksForOne()
    {
        var silent = Handlers.DeclaredLength(declared: 8, actual: 8, HttpStatusCode.InternalServerError);
        using var client = InfiniteTimeoutClient(silent.Handler);

        var outcome = await WithinWindow(() => SendAsync(client, TimeSpan.FromSeconds(5), maxBytes: 64));

        outcome.IsSuccess.Should().BeFalse();
        outcome.Body.Should().BeNull();
        silent.WasRead.Should().BeFalse("a status is enough unless the caller needs the reason");

        var wanted = Handlers.DeclaredLength(declared: 8, actual: 8, HttpStatusCode.InternalServerError);
        using var second = InfiniteTimeoutClient(wanted.Handler);

        var withBody = await WithinWindow(() =>
            SendAsync(second, TimeSpan.FromSeconds(5), maxBytes: 64, readBodyOnFailure: true));

        withBody.Body.Should().NotBeNull();
        withBody.Body!.Dispose();
        wanted.WasRead.Should().BeTrue();
    }

    // ── POOLED MEMORY ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ADisposedLease_ReturnsItsBufferCleared()
    {
        var pool = new TrackingPool();
        using var client = InfiniteTimeoutClient(Handlers.Undeclared(Encoding.UTF8.GetBytes("tenant-record-data")));

        var outcome = await WithinWindow(() => SendAsync(client, TimeSpan.FromSeconds(5), 64, pool: pool));

        outcome.Body.Should().NotBeNull();
        Encoding.UTF8.GetString(outcome.Body!.Memory.Span).Should().Be("tenant-record-data");
        pool.Returned.Should().BeEmpty("the lease owns the bytes until the caller has finished parsing them");

        outcome.Body.Dispose();

        pool.Returned.Should().ContainSingle();
        pool.EveryReturnCleared.Should().BeTrue();
        pool.Rented.Single().Should().OnlyContain(b => b == 0,
            "a pooled buffer that held tenant data must not be readable by its next renter");
    }

    [Fact]
    public async Task AnOverCapBody_ReturnsItsBufferCleared_EvenThoughNoLeaseIsHandedOut()
    {
        var pool = new TrackingPool();
        using var client = InfiniteTimeoutClient(Handlers.Undeclared(Encoding.UTF8.GetBytes(new string('x', 200))));

        var outcome = await WithinWindow(() => SendAsync(client, TimeSpan.FromSeconds(5), 64, pool: pool));

        outcome.BodyTooLarge.Should().BeTrue();
        pool.Returned.Should().ContainSingle("the refused read still borrowed a buffer");
        pool.EveryReturnCleared.Should().BeTrue();
        pool.Rented.Single().Should().OnlyContain(b => b == 0);
    }

    [Fact]
    public async Task ATimedOutRead_ReturnsItsBufferCleared()
    {
        var pool = new TrackingPool();
        using var client = InfiniteTimeoutClient(Handlers.BodyStallsAfterHeaders());

        var error = await CaptureAsync(() => SendAsync(client, TimeSpan.FromMilliseconds(200), 64, pool: pool));

        error.Should().BeOfType<OdooTransportException>();
        pool.Returned.Should().ContainSingle("an abandoned read must not leak the buffer it borrowed");
        pool.EveryReturnCleared.Should().BeTrue();
    }

    // ── INGEST ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnAcceptedDispatch_NeverReadsTheIngestResponseBody()
    {
        var accepted = Handlers.DeclaredLength(declared: 8, actual: 8);
        using var client = InfiniteTimeoutClient(accepted.Handler);

        var outcome = await WithinWindow(() => OdooTransport.SendIngestAsync(
            client, Post(), TimeSpan.FromSeconds(5), OdooTransportMessages.IngestTimedOut,
            CancellationToken.None, failureBodyMaxBytes: 64));

        outcome.IsSuccess.Should().BeTrue();
        outcome.Body.Should().BeNull();
        accepted.WasRead.Should().BeFalse("acceptance is the status; the bytes are of no use to the connector");
    }

    [Fact]
    public async Task ARejectedDispatch_ReadsItsReasonUnderTheDiagnosticCap()
    {
        using var client = InfiniteTimeoutClient(
            Handlers.Undeclared(Encoding.UTF8.GetBytes("schema_version unsupported"), HttpStatusCode.BadRequest));

        var outcome = await WithinWindow(() => OdooTransport.SendIngestAsync(
            client, Post(), TimeSpan.FromSeconds(5), OdooTransportMessages.IngestTimedOut,
            CancellationToken.None, failureBodyMaxBytes: 64));

        outcome.IsSuccess.Should().BeFalse();
        outcome.Body.Should().NotBeNull();
        Encoding.UTF8.GetString(outcome.Body!.Memory.Span).Should().Be("schema_version unsupported");
        outcome.Body.Dispose();
    }

    [Fact]
    public async Task ARejectionLongerThanTheDiagnosticCap_IsRefusedRatherThanCarried()
    {
        using var client = InfiniteTimeoutClient(
            Handlers.Undeclared(new byte[65], HttpStatusCode.BadRequest));

        var outcome = await WithinWindow(() => OdooTransport.SendIngestAsync(
            client, Post(), TimeSpan.FromSeconds(5), OdooTransportMessages.IngestTimedOut,
            CancellationToken.None, failureBodyMaxBytes: 64));

        outcome.BodyTooLarge.Should().BeTrue();
        outcome.Body.Should().BeNull();
    }

    [Fact]
    public async Task AStalledDispatch_EndsAtTheIngestDeadline_WithTheIngestMessage()
    {
        using var client = InfiniteTimeoutClient(Handlers.HeadersNeverArrive());

        var error = await CaptureAsync(() => OdooTransport.SendIngestAsync(
            client, Post(), TimeSpan.FromMilliseconds(200), OdooTransportMessages.IngestTimedOut,
            CancellationToken.None));

        error.Should().BeOfType<OdooTransportException>()
            .Which.Message.Should().Be(OdooTransportMessages.IngestTimedOut);
    }

    [Fact]
    public async Task AnEnclosingBudget_EndsADispatchAsCancellation_NotAsAnIngestFailure()
    {
        using var client = InfiniteTimeoutClient(Handlers.HeadersNeverArrive());
        using var budget = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        var error = await CaptureAsync(() => OdooTransport.SendIngestAsync(
            client, Post(), TimeSpan.FromSeconds(30), OdooTransportMessages.IngestTimedOut, budget.Token));

        error.Should().BeAssignableTo<OperationCanceledException>(
            "only the caller knows which of its own budgets that was");
        error.Should().NotBeOfType<OdooTransportException>();
    }

    // ── XML HARDENING ─────────────────────────────────────────────────────────

    [Fact]
    public async Task AnXmlResponseCarryingADoctype_IsRefused_WithoutResolvingTheEntity()
    {
        const string hostile = """
            <?xml version="1.0"?>
            <!DOCTYPE methodResponse [<!ENTITY xxe SYSTEM "http://169.254.169.254/latest/meta-data/">]>
            <methodResponse><params><param><value><int>&xxe;</int></value></param></params></methodResponse>
            """;
        var handler = Handlers.Undeclared(Encoding.UTF8.GetBytes(hostile));
        var client = new OdooXmlRpcClient(BaseUrl, new SingleClientFactory(handler),
            OdooHttpDeadlines.Default, TinyLimits with { DataPage = 4096 });

        var result = await WithinWindow(() => client.FetchRecordsAsync(
            "db", 1, "key", "sale.order", null, ["id"], 200, OdooSourceOrder.WriteDateAscIdAsc));

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(OdooTransportMessages.SourceResponseUnreadable);
        result.Error.Should().NotContain("169.254.169.254").And.NotContain("DTD");
        handler.Calls.Should().Be(1, "the parser resolved nothing: only the response itself was fetched");
    }

    [Fact]
    public async Task AnXmlResponseWithAnInternalEntity_IsAlsoRefused_BecauseANYDoctypeIs()
    {
        // No external reference at all: the point is that the DOCTYPE itself is refused, not that this
        // particular entity looked dangerous. A parser that merely declined to FOLLOW external entities would
        // still expand this one — and still be one configuration change away from following them.
        const string expanding = """
            <?xml version="1.0"?>
            <!DOCTYPE methodResponse [<!ENTITY who "1042">]>
            <methodResponse><params><param><value><int>&who;</int></value></param></params></methodResponse>
            """;
        var client = new OdooXmlRpcClient(
            BaseUrl, new SingleClientFactory(Handlers.Undeclared(Encoding.UTF8.GetBytes(expanding))),
            OdooHttpDeadlines.Default, TinyLimits with { DataPage = 4096 });

        var result = await WithinWindow(() => client.FetchRecordsAsync(
            "db", 1, "key", "sale.order", null, ["id"], 200, OdooSourceOrder.WriteDateAscIdAsc));

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(OdooTransportMessages.SourceResponseUnreadable);
    }

    [Fact]
    public async Task AnOversizeXmlPage_IsRefused_WithoutNamingTheSource()
    {
        var oversize = Encoding.UTF8.GetBytes(new string('x', 200));
        var client = new OdooXmlRpcClient(BaseUrl, new SingleClientFactory(Handlers.Undeclared(oversize)),
            OdooHttpDeadlines.Default, TinyLimits);

        var result = await WithinWindow(() => client.FetchRecordsAsync(
            "db", 1, "key", "sale.order", null, ["id"], 200, OdooSourceOrder.WriteDateAscIdAsc));

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(OdooTransportMessages.SourceResponseTooLarge);
        result.Error.Should().NotContain(BaseUrl);
    }

    [Fact]
    public async Task AnOversizeJsonPage_IsRefused_WithoutNamingTheSource()
    {
        var oversize = Encoding.UTF8.GetBytes(new string('x', 200));
        var client = new OdooJson2Client(BaseUrl, new SingleClientFactory(Handlers.Undeclared(oversize)),
            OdooHttpDeadlines.Default, TinyLimits);

        // JSON-2 refuses the PAGING orders before it dials at all (O1b), so the cap is proved on the read it
        // does perform.
        var result = await WithinWindow(() => client.FetchSaleOrdersAsync("db", 1, "key", ["id", "name"], 20));

        result.Success.Should().BeFalse();
        result.Error.Should().Be(OdooTransportMessages.SourceResponseTooLarge);
    }

    [Fact]
    public async Task AnOversizeLegacyJsonPage_IsRefused_WithoutNamingTheSource()
    {
        var oversize = Encoding.UTF8.GetBytes(new string('x', 200));
        var client = new OdooLegacyJsonRpcClient(BaseUrl, new SingleClientFactory(Handlers.Undeclared(oversize)),
            OdooHttpDeadlines.Default, TinyLimits);

        var result = await WithinWindow(() => client.FetchRecordsAsync(
            "db", 1, "key", "sale.order", null, ["id"], 200, OdooSourceOrder.WriteDateAscIdAsc));

        result.Success.Should().BeFalse();
        result.Error.Should().Be(OdooTransportMessages.SourceResponseTooLarge);
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static Task<OdooExchangeOutcome> SendAsync(
        HttpClient client, TimeSpan deadline, int maxBytes,
        CancellationToken ct = default, bool readBodyOnFailure = false, ArrayPool<byte>? pool = null)
        => OdooTransport.SendAsync(
            client, Post(), BaseUrl, deadline, maxBytes, OdooTransportMessages.SourceTimedOut, ct,
            readBodyOnFailure, pool);

    private static HttpRequestMessage Post() =>
        new(HttpMethod.Post, $"{BaseUrl}/xmlrpc/2/object") { Content = new StringContent("<x/>") };

    /// <summary>An Odoo client composed as production composes it: no client timeout, only the exchange's own.</summary>
    private static HttpClient InfiniteTimeoutClient(HttpMessageHandler handler) =>
        new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Runs work that must END — the window FAILS the test instead of letting the suite hang.</summary>
    private static async Task<T> WithinWindow<T>(Func<Task<T>> work)
    {
        var task = work();
        var finished = await Task.WhenAny(task, Task.Delay(SafetyWindow));
        finished.Should().BeSameAs(task, "the exchange must end at its own bound rather than hang");
        return await task;
    }

    /// <summary>The exception a bounded exchange ended with, or null — within the same safety window.</summary>
    private static async Task<Exception?> CaptureAsync(Func<Task> work)
    {
        var task = work();
        var finished = await Task.WhenAny(task, Task.Delay(SafetyWindow));
        finished.Should().BeSameAs(task, "the exchange must end at its own bound rather than hang");

        try { await task; return null; }
        catch (Exception ex) { return ex; }
    }
}

// ── fakes ─────────────────────────────────────────────────────────────────────

/// <summary>The four source behaviours O2b exists for: no headers, a stalled body, a declared size, a raw size.</summary>
file static class Handlers
{
    public static ScriptedHandler HeadersNeverArrive() => new(async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        return new HttpResponseMessage(HttpStatusCode.OK);
    });

    public static ScriptedHandler BodyStallsAfterHeaders(StallingStream? stall = null) => new((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            // Headers at once, then nothing: the shape HttpClient.Timeout stops bounding.
            Content = new StreamContent(stall ?? new StallingStream()),
        }));

    /// <summary>A body whose declared length and actual length may disagree, with a read flag.</summary>
    public static DeclaredBody DeclaredLength(long declared, int actual, HttpStatusCode status = HttpStatusCode.OK)
    {
        var (handler, read) = DeclaredLengthCore(declared, actual, status);
        return new DeclaredBody(handler, read);
    }

    private static (ScriptedHandler, Func<bool>) DeclaredLengthCore(long declared, int actual, HttpStatusCode status)
    {
        var stream = new WatchedStream(new byte[actual]);
        var handler = new ScriptedHandler((_, _) =>
        {
            var content = new StreamContent(stream);
            content.Headers.ContentLength = declared;
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        });
        return (handler, () => stream.WasRead);
    }

    /// <summary>Bytes with NO declared length — the chunked case, where only what arrives can be counted.</summary>
    public static ScriptedHandler Undeclared(byte[] body, HttpStatusCode status = HttpStatusCode.OK) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StreamContent(new WatchedStream(body)),
        }));
}

file sealed record DeclaredBody(ScriptedHandler Handler, Func<bool> ReadFlag)
{
    public bool WasRead => ReadFlag();
}

file sealed class ScriptedHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    : HttpMessageHandler
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        return respond(request, ct);
    }
}

/// <summary>Serves bytes once and records whether anything read it at all.</summary>
file sealed class WatchedStream(byte[] payload) : Stream
{
    private int _offset;

    public bool WasRead { get; private set; }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        WasRead = true;
        var remaining = payload.Length - _offset;
        if (remaining <= 0) return ValueTask.FromResult(0);

        var n = Math.Min(buffer.Length, remaining);
        payload.AsSpan(_offset, n).CopyTo(buffer.Span);
        _offset += n;
        return ValueTask.FromResult(n);
    }

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A body that begins and then never continues, ending only when the exchange's token says so.</summary>
file sealed class StallingStream : Stream
{
    private int _served;
    private int _cancelled;

    /// <summary>How many body bytes this stream handed over before it stopped answering.</summary>
    public int BytesServed => Volatile.Read(ref _served);

    /// <summary>Whether the stalled read ended by CANCELLATION rather than by anything else.</summary>
    public bool WasCancelled => Volatile.Read(ref _cancelled) == 1;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _served) == 0 && buffer.Length > 0)
        {
            Interlocked.Exchange(ref _served, 1);
            buffer.Span[0] = (byte)'{';
            return 1;
        }

        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException)
        {
            Interlocked.Exchange(ref _cancelled, 1);
            throw;
        }

        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count)
        => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>
/// Never answers, and records how long the exchange's own token let it wait. That interval IS the deadline the
/// call was given, measured where it is applied rather than inferred from a method's total duration.
/// </summary>
file sealed class DeadlineProbeHandler : HttpMessageHandler
{
    public List<TimeSpan> Deadlines { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var started = Stopwatch.StartNew();
        var cancelled = new TaskCompletionSource();
        await using (ct.Register(() => cancelled.TrySetResult()))
        {
            await cancelled.Task;
        }

        started.Stop();
        lock (Deadlines) Deadlines.Add(started.Elapsed);
        ct.ThrowIfCancellationRequested();
        return new HttpResponseMessage(HttpStatusCode.OK);
    }
}

/// <summary>Hands out real pooled arrays and remembers how they came back.</summary>
file sealed class TrackingPool : ArrayPool<byte>
{
    private readonly ArrayPool<byte> _inner = Create();

    public List<byte[]> Rented { get; } = [];
    public List<byte[]> Returned { get; } = [];
    public bool EveryReturnCleared { get; private set; } = true;

    public override byte[] Rent(int minimumLength)
    {
        var buffer = _inner.Rent(minimumLength);
        Rented.Add(buffer);
        return buffer;
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        Returned.Add(array);
        if (!clearArray) EveryReturnCleared = false;
        _inner.Return(array, clearArray);
    }
}

/// <summary>Every named client resolves to the one handler under test, with no timeout of its own.</summary>
file sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) =>
        new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
}
