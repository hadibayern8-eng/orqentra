using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 — ONE EXCHANGE WITH <c>POST /v1/auth/service-token</c>, against a scripted IAM (request shape,
/// statuses, body parsing, caps) and against a REAL loopback socket through the production primary handler
/// (redirects, stalls, streamed bodies). No real IAM, no external network.
/// </summary>
public sealed class IamServiceTokenClientTests
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(20);

    // ── The request ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Request_IsExactlyOnePost_ToTheEndpoint_WithThreeJsonProperties_AndNoAuthorization()
    {
        var iam = S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws()));

        var result = await S4Factory.Client(iam).ExchangeAsync(S4.OrgA);

        result.Succeeded.Should().BeTrue();
        iam.Seen.Should().ContainSingle();
        var seen = iam.Seen.Single();

        seen.Method.Should().Be(HttpMethod.Post);
        seen.Uri.ToString().Should().Be("http://127.0.0.1:59999/v1/auth/service-token");
        seen.Uri.Query.Should().BeEmpty();
        seen.Uri.ToString().Should().NotContain(S4.SecretCanary).And.NotContain(S4.ClientId);
        seen.ContentType.Should().Be("application/json");
        seen.Headers.Should().NotContainEquivalentOf("Authorization");
        seen.Headers.Should().NotContain(S4.SecretCanary);

        using var body = JsonDocument.Parse(seen.Body);
        body.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().Equal("clientId", "clientSecret", "organizationId");
        body.RootElement.GetProperty("clientId").GetString().Should().Be(S4.ClientId);
        body.RootElement.GetProperty("clientSecret").GetString().Should().Be(S4.SecretCanary);
        body.RootElement.GetProperty("organizationId").GetString().Should().Be(S4.OrgA,
            "the canonical organization is sent EXACTLY as given — never rewritten");
    }

    [Theory]
    [InlineData("5B1D4A8E-2F6C-4D3A-9E7B-1C2D3E4F5A6B")]
    [InlineData("{5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b}")]
    [InlineData("5b1d4a8e2f6c4d3a9e7b1c2d3e4f5a6b")]
    [InlineData(" 5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b")]
    [InlineData("5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b ")]
    [InlineData("not-a-uuid")]
    public async Task NonCanonicalOrganization_IsRefused_WithZeroIamRequests(string organizationId)
    {
        var iam = S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws()));

        var result = await S4Factory.Client(iam).ExchangeAsync(organizationId);

        result.Failure.Should().Be(IngestServiceTokenFailure.NonCanonicalOrganization);
        iam.Seen.Should().BeEmpty();
    }

    [Theory]
    [InlineData("http://iam.orqentra.example")]
    [InlineData("http://orqentra-ingest.orqentra-prod.svc.cluster.local")]
    [InlineData("https://iam.orqentra.example/?x=1")]
    public async Task InvalidConfiguration_IsRefused_WithZeroIamRequests(string baseUrl)
    {
        var iam = S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws()));

        var result = await S4Factory.Client(iam, S4.Options(baseUrl)).ExchangeAsync(S4.OrgA);

        result.Failure.Should().Be(IngestServiceTokenFailure.ConfigurationInvalid);
        iam.Seen.Should().BeEmpty();
    }

    // ── The success response ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Success_ProjectsTheToken_WithExpiryAnchoredAtRequestStart()
    {
        var clock = new S4Clock(T0);
        // IAM takes 7 seconds to answer: the expiry must still be start + expiresIn, not arrival + expiresIn.
        var iam = new S4ScriptedHandler((_, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(7));
            return Task.FromResult(S4ScriptedHandler.Response(HttpStatusCode.OK, S4.GrantJson(S4.Jws(), 300)));
        });

        var result = await S4Factory.Client(iam, time: clock).ExchangeAsync(S4.OrgA);

        result.Token!.ExpiresAt.Should().Be(T0.AddSeconds(300));
        result.Token.OrganizationId.Should().Be(S4.OrgA);
        using var probe = new HttpRequestMessage();
        result.Token.ApplyTo(probe.Headers);
        probe.Headers.Authorization!.Parameter.Should().Be(S4.Jws());
    }

    [Theory]
    [InlineData(120)]
    [InlineData(900)]
    public async Task ExpiresIn_AtTheContractBoundaries_IsAccepted(int expiresIn)
    {
        var result = await S4Factory.Client(
            S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws(), expiresIn))).ExchangeAsync(S4.OrgA);

        result.Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":119}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":901}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":0}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":-300}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":300.5}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":1e20}")]
    [InlineData("{\"accessToken\":\"T\"}")]
    public async Task ImpossibleExpiry_IsInvalidExpiry(string template)
    {
        var result = await S4Factory.Client(S4ScriptedHandler.Answer(
            HttpStatusCode.OK, template.Replace("\"T\"", $"\"{S4.Jws()}\""))).ExchangeAsync(S4.OrgA);

        result.Failure.Should().Be(IngestServiceTokenFailure.InvalidExpiry);
    }

    [Theory]
    [InlineData("not json CANARYbody5a91")]
    [InlineData("[\"CANARYbody5a91\"]")]
    [InlineData("\"CANARYbody5a91\"")]
    [InlineData("{\"expiresIn\":300}")]
    [InlineData("{\"accessToken\":\"\",\"expiresIn\":300}")]
    [InlineData("{\"accessToken\":null,\"expiresIn\":300}")]
    [InlineData("{\"accessToken\":42,\"expiresIn\":300}")]
    [InlineData("{\"accessToken\":\"CANARYbody5a91 not a jws\",\"expiresIn\":300}")]
    [InlineData("{\"accessToken\":\"only.two\",\"expiresIn\":300}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":\"300\"}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":300,\"tokenType\":\"Bearer\"}")]
    [InlineData("{\"accessToken\":\"T\",\"accessToken\":\"T\",\"expiresIn\":300}")]
    [InlineData("{\"accessToken\":\"T\",\"expiresIn\":300}{}")]
    [InlineData("{\"accessToken\":{\"nested\":\"T\"},\"expiresIn\":300}")]
    public async Task MalformedSuccessBodies_AreMalformedResponse(string template)
    {
        var log = new S4LogSink<IamServiceTokenClient>();
        var result = await S4Factory.Client(S4ScriptedHandler.Answer(
            HttpStatusCode.OK, template.Replace("\"T\"", $"\"{S4.Jws()}\"")), log: log).ExchangeAsync(S4.OrgA);

        result.Failure.Should().Be(IngestServiceTokenFailure.MalformedResponse);
        result.ToString().Should().NotContain(S4.BodyCanary).And.NotContain(S4.TokenCanary);
        log.All.Should().NotContain(S4.BodyCanary).And.NotContain(S4.TokenCanary);
    }

    [Fact]
    public async Task ATokenLongerThanIngestAccepts_IsMalformed()
    {
        var huge = $"a.{new string('b', IamServiceTokenClient.MaxTokenLength)}.c";
        var result = await S4Factory.Client(S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(huge)))
            .ExchangeAsync(S4.OrgA);

        result.Failure.Should().Be(IngestServiceTokenFailure.MalformedResponse);
    }

    // ── Response cap (16 KiB) ─────────────────────────────────────────────────────────────────────

    private static string PaddedGrant(int totalBytes)
    {
        var core = S4.GrantJson(S4.Jws());
        return core.Insert(1, new string(' ', totalBytes - Encoding.UTF8.GetByteCount(core)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABodyOfExactlyTheCap_IsAccepted(bool chunked)
    {
        var body = PaddedGrant(IamServiceTokenClient.MaxResponseBytes);
        Encoding.UTF8.GetByteCount(body).Should().Be(16 * 1024);

        var result = await S4Factory.Client(S4ScriptedHandler.Answer(HttpStatusCode.OK, body, chunked))
            .ExchangeAsync(S4.OrgA);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task AStreamedBodyOfCapPlusOne_WithNoDeclaredLength_IsTooLarge()
    {
        var body = PaddedGrant(IamServiceTokenClient.MaxResponseBytes + 1);

        var result = await S4Factory.Client(S4ScriptedHandler.Answer(HttpStatusCode.OK, body, chunked: true))
            .ExchangeAsync(S4.OrgA);

        result.Failure.Should().Be(IngestServiceTokenFailure.ResponseTooLarge);
    }

    [Fact]
    public async Task ADeclaredOversizedBody_IsRefused_WithoutReadingIt()
    {
        var poison = new PoisonContent();
        var iam = new S4ScriptedHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = poison };
            response.Content.Headers.ContentLength = IamServiceTokenClient.MaxResponseBytes + 1;
            return Task.FromResult(response);
        });

        var result = await S4Factory.Client(iam).ExchangeAsync(S4.OrgA);

        result.Failure.Should().Be(IngestServiceTokenFailure.ResponseTooLarge);
        poison.Read.Should().BeFalse();
    }

    // ── Every non-200 status, classified from the status line alone ───────────────────────────────

    [Theory]
    [InlineData(301, IngestServiceTokenFailure.Redirected)]
    [InlineData(302, IngestServiceTokenFailure.Redirected)]
    [InlineData(303, IngestServiceTokenFailure.Redirected)]
    [InlineData(307, IngestServiceTokenFailure.Redirected)]
    [InlineData(308, IngestServiceTokenFailure.Redirected)]
    [InlineData(400, IngestServiceTokenFailure.BadRequest)]
    [InlineData(401, IngestServiceTokenFailure.CredentialsRejected)]
    [InlineData(403, IngestServiceTokenFailure.Forbidden)]
    [InlineData(404, IngestServiceTokenFailure.NotFound)]
    [InlineData(429, IngestServiceTokenFailure.RateLimited)]
    [InlineData(500, IngestServiceTokenFailure.Unavailable)]
    [InlineData(502, IngestServiceTokenFailure.Unavailable)]
    [InlineData(503, IngestServiceTokenFailure.Unavailable)]
    [InlineData(504, IngestServiceTokenFailure.Unavailable)]
    [InlineData(201, IngestServiceTokenFailure.UnexpectedStatus)]
    [InlineData(202, IngestServiceTokenFailure.UnexpectedStatus)]
    [InlineData(204, IngestServiceTokenFailure.UnexpectedStatus)]
    [InlineData(405, IngestServiceTokenFailure.UnexpectedStatus)]
    [InlineData(409, IngestServiceTokenFailure.UnexpectedStatus)]
    public async Task EveryOtherStatus_IsClassified_AndItsBodyIsNeverRead(int status, IngestServiceTokenFailure expected)
    {
        var poison = new PoisonContent();
        var log = new S4LogSink<IamServiceTokenClient>();
        var iam = new S4ScriptedHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = poison }));

        var result = await S4Factory.Client(iam, log: log).ExchangeAsync(S4.OrgA);

        result.Failure.Should().Be(expected);
        result.Token.Should().BeNull();
        poison.Read.Should().BeFalse("an error body is internal prose and is never read");
        log.All.Should().NotContain(S4.BodyCanary).And.NotContain(S4.SecretCanary);
    }

    // ── Real sockets: redirect, deadline, transport ───────────────────────────────────────────────

    private static IamServiceTokenClient RealClient(string baseUrl, TimeSpan? deadline = null,
        S4LogSink<IamServiceTokenClient>? log = null)
        => S4Factory.Client(IamServiceTokenHttp.CreatePrimaryHandler(), S4.Options(baseUrl), deadline: deadline, log: log);

    [Theory]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task ARedirect_IsNotFollowed_AndItsTargetReceivesNothing(int status)
    {
        await using var target = new S4LoopbackServer((_, s, ct) =>
            S4LoopbackServer.WriteAsync(s, "HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n", ct));
        await using var iam = new S4LoopbackServer((_, s, ct) => S4LoopbackServer.WriteAsync(s,
            $"HTTP/1.1 {status} Moved\r\nLocation: {target.BaseUrl}/v1/auth/service-token\r\nContent-Length: 0\r\n\r\n", ct));

        var result = await RealClient(iam.BaseUrl).ExchangeAsync(S4.OrgA).WaitAsync(TestTimeout);

        result.Failure.Should().Be(IngestServiceTokenFailure.Redirected);
        iam.RequestLines.Should().ContainSingle().Which.Should().StartWith("POST /v1/auth/service-token ");
        await Task.Delay(200);
        target.RequestLines.Should().BeEmpty("a redirect must never receive a second request");
    }

    [Fact]
    public async Task TheRealHandler_ReturnsAGrant_OverALoopbackSocket()
    {
        var body = S4.GrantJson(S4.Jws());
        await using var iam = new S4LoopbackServer((_, s, ct) => S4LoopbackServer.WriteAsync(s,
            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}", ct));

        var result = await RealClient(iam.BaseUrl).ExchangeAsync(S4.OrgA).WaitAsync(TestTimeout);

        result.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task StalledHeaders_HitTheAcquisitionDeadline()
    {
        await using var iam = new S4LoopbackServer((_, _, ct) => Task.Delay(Timeout.Infinite, ct));

        var result = await RealClient(iam.BaseUrl, TimeSpan.FromMilliseconds(300))
            .ExchangeAsync(S4.OrgA).WaitAsync(TestTimeout);

        result.Failure.Should().Be(IngestServiceTokenFailure.Timeout);
    }

    [Fact]
    public async Task AStalledBody_HitsTheSameAcquisitionDeadline()
    {
        await using var iam = new S4LoopbackServer(async (_, s, ct) =>
        {
            await S4LoopbackServer.WriteAsync(s,
                "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{\"accessToken\":", ct);
            await Task.Delay(Timeout.Infinite, ct);
        });

        var result = await RealClient(iam.BaseUrl, TimeSpan.FromMilliseconds(300))
            .ExchangeAsync(S4.OrgA).WaitAsync(TestTimeout);

        result.Failure.Should().Be(IngestServiceTokenFailure.Timeout);
    }

    [Fact]
    public async Task CallerCancellation_StaysCallerCancellation()
    {
        await using var iam = new S4LoopbackServer((_, _, ct) => Task.Delay(Timeout.Infinite, ct));
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var act = () => RealClient(iam.BaseUrl, TimeSpan.FromSeconds(10)).ExchangeAsync(S4.OrgA, caller.Token);

        var thrown = await act.Should().ThrowAsync<OperationCanceledException>().WaitAsync(TestTimeout);
        thrown.Which.CancellationToken.Should().Be(caller.Token);
    }

    [Fact]
    public async Task AnAlreadyCancelledCaller_SendsNothing()
    {
        var iam = S4ScriptedHandler.Answer(HttpStatusCode.OK, S4.GrantJson(S4.Jws()));
        using var caller = new CancellationTokenSource();
        caller.Cancel();

        await FluentActions.Awaiting(() => S4Factory.Client(iam).ExchangeAsync(S4.OrgA, caller.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        iam.Seen.Should().BeEmpty();
    }

    [Fact]
    public async Task ARefusedConnection_IsTransport_WithNoAddressInTheLog()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var log = new S4LogSink<IamServiceTokenClient>();

        var result = await RealClient($"http://127.0.0.1:{port}", log: log).ExchangeAsync(S4.OrgA).WaitAsync(TestTimeout);

        result.Failure.Should().Be(IngestServiceTokenFailure.Transport);
        log.All.Should().NotContain(port.ToString()).And.NotContain("127.0.0.1");
    }

    // ── Leakage across every path ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoCanary_EscapesIntoLogsResultsOrUris()
    {
        var log = new S4LogSink<IamServiceTokenClient>();
        var outputs = new List<string>();
        foreach (var status in new[] { 200, 400, 401, 403, 404, 429, 500, 302 })
        {
            var body = status == 200 ? S4.GrantJson(S4.Jws()) : $"{{\"message\":\"{S4.BodyCanary}\"}}";
            var iam = S4ScriptedHandler.Answer((HttpStatusCode)status, body);
            var result = await S4Factory.Client(iam, log: log).ExchangeAsync(S4.OrgA);
            outputs.Add(result.ToString());
            outputs.Add(result.Token?.ToString() ?? "");
            outputs.Add(iam.Seen.Single().Uri.ToString());
        }

        var everything = string.Join("\n", outputs) + "\n" + log.All;
        everything.Should().NotContain(S4.SecretCanary).And.NotContain(S4.TokenCanary).And.NotContain(S4.BodyCanary);
    }

    [Fact]
    public void ThePrimaryHandler_HasTheAmbientBehavioursOff_AndTheClientNoTimer()
    {
        using var handler = IamServiceTokenHttp.CreatePrimaryHandler();

        handler.AllowAutoRedirect.Should().BeFalse();
        handler.UseCookies.Should().BeFalse();
        handler.UseProxy.Should().BeFalse();
        handler.AutomaticDecompression.Should().Be(DecompressionMethods.None);
        handler.SslOptions.RemoteCertificateValidationCallback.Should().BeNull();

        using var client = new HttpClient();
        IamServiceTokenHttp.ConfigureClient(client);
        client.Timeout.Should().Be(Timeout.InfiniteTimeSpan);
        IamServiceTokenClient.AcquisitionDeadline.Should().Be(TimeSpan.FromSeconds(5));
        IamServiceTokenClient.MaxResponseBytes.Should().Be(16 * 1024);
    }
}
