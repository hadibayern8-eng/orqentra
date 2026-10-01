using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>Runs only when the S5a end-to-end harness has started IAM and ingest; skipped otherwise.</summary>
public sealed class RequiresS5EndToEndFactAttribute : FactAttribute
{
    public RequiresS5EndToEndFactAttribute()
    {
        if (S5EndToEnd.Missing is { } missing)
            Skip = $"S5a end-to-end harness not running ({missing}); see scripts/test-ingest-auth-e2e-harness.ps1";
    }
}

internal static class S5EndToEnd
{
    public static string? Get(string name) => Environment.GetEnvironmentVariable(name);

    public static readonly string[] Required =
    [
        "ORQENTRA_S5_E2E_IAM_URL", "ORQENTRA_S5_E2E_INGEST_URL", "ORQENTRA_S5_E2E_CLIENT_ID",
        "ORQENTRA_S5_E2E_CLIENT_SECRET", "ORQENTRA_S5_E2E_ISSUER", "ORQENTRA_S5_E2E_PRIVATE_KEY_FILE",
        "ORQENTRA_S5_E2E_RECORD_FILE", "ORQENTRA_S5_E2E_INGEST_LOG", "ORQENTRA_S5_E2E_IAM_LOG",
    ];

    public static string? Missing => Required.FirstOrDefault(n => string.IsNullOrEmpty(Get(n)));
}

/// <summary>
/// ITEM 12, S5a — THE REAL CHAIN, ACROSS THREE PROCESSES.
///
/// real IAM service-token issuance (real Argon2id, real RS256 signing) → the real S4 <see cref="IamServiceTokenClient"/>
/// and <see cref="CachingIngestServiceTokenProvider"/> → the real generic <see cref="ConnectorRawEventDispatcher"/>
/// with its real Authorization header → the real Nest POST /v1/events → the real S3a verifier → the real S3b
/// binder → real PostgreSQL as the literal orqentra_ingest role under real RLS → a Kafka recorder.
///
/// Every request uses the harness's throwaway cluster and loopback processes; no development service is touched.
/// </summary>
[Collection("S5 end-to-end")]
public sealed class IngestAuthenticationEndToEndTests
{
    private const string OrgA = "f0e10000-0000-4000-8000-0000000000a1";
    private const string OrgB = "f0e20000-0000-4000-8000-0000000000b2";
    private const string AOdoo = "f0e1c000-0000-4000-8000-0000000000a1";
    private const string ABc = "f0e1c000-0000-4000-8000-0000000000a2";
    private const string AOff = "f0e1c000-0000-4000-8000-0000000000a3";
    private const string BOdoo = "f0e2c000-0000-4000-8000-0000000000b1";
    private const string Missing = "f0e9c000-0000-4000-8000-0000000000ff";

    private static string IamUrl => S5EndToEnd.Get("ORQENTRA_S5_E2E_IAM_URL")!;
    private static string IngestUrl => S5EndToEnd.Get("ORQENTRA_S5_E2E_INGEST_URL")!;
    private static string ClientId => S5EndToEnd.Get("ORQENTRA_S5_E2E_CLIENT_ID")!;
    private static string ClientSecret => S5EndToEnd.Get("ORQENTRA_S5_E2E_CLIENT_SECRET")!;
    private static string Issuer => S5EndToEnd.Get("ORQENTRA_S5_E2E_ISSUER")!;
    private static string RecordFile => S5EndToEnd.Get("ORQENTRA_S5_E2E_RECORD_FILE")!;

    // ── Composition, as S5a's DI builds it ────────────────────────────────────────────────────────

    private sealed class NamedClients : IHttpClientFactory
    {
        private readonly HttpMessageHandler _iam = IamServiceTokenHttp.CreatePrimaryHandler();
        private readonly HttpMessageHandler _ingest = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
        };

        public HttpClient CreateClient(string name)
        {
            var client = new HttpClient(name == IamServiceTokenClient.ClientName ? _iam : _ingest, disposeHandler: false);
            client.Timeout = Timeout.InfiniteTimeSpan;
            return client;
        }
    }

    private static readonly NamedClients Clients = new();

    private static CachingIngestServiceTokenProvider Provider(string? secret = null, string? baseUrl = null)
        => new(new IamServiceTokenClient(
            Clients,
            Options.Create(new IamServiceTokenOptions
            {
                BaseUrl = baseUrl ?? IamUrl, ClientId = ClientId, ClientSecret = secret ?? ClientSecret,
            }),
            NullLogger<IamServiceTokenClient>.Instance));

    private static ConnectorRawEventDispatcher Dispatcher(IIngestServiceTokenProvider provider)
        => new(Clients, Options.Create(new ConnectorIngestOptions { IngestBaseUrl = IngestUrl }),
            provider, NullLogger<ConnectorRawEventDispatcher>.Instance);

    private static ConnectorRawEvent Event(string org = OrgA, string connector = AOdoo, string source = "odoo") => new()
    {
        OrganizationId = org,
        ConnectorId = Guid.Parse(connector),
        EventTime = new DateTimeOffset(2026, 9, 28, 10, 0, 0, TimeSpan.Zero),
        SourceCategory = "erp",
        SourceSystem = source,
        SourceRaw = "sale.order",
        Payload = new JsonObject { ["_source_event_type"] = "order_created", ["id"] = Guid.NewGuid().ToString("D") },
    };

    private static string[] Records() => File.Exists(RecordFile)
        ? ReadShared(RecordFile).Split('\n', StringSplitOptions.RemoveEmptyEntries)
        : [];

    /// <summary>A running server holds its redirected output open for WRITING; read with sharing.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static async Task<string> RealServiceToken(string org = OrgA)
    {
        var result = await Provider().GetAsync(org);
        result.Succeeded.Should().BeTrue($"IAM must issue a token (failure: {result.Failure})");
        using var probe = new HttpRequestMessage();
        result.Token!.ApplyTo(probe.Headers);
        return probe.Headers.Authorization!.Parameter!;
    }

    // ── Happy path ────────────────────────────────────────────────────────────────────────────────

    [RequiresS5EndToEndFact]
    public async Task RealTokenRealBindingRealRls_Is202_AcceptedAcknowledged_WithOneRecordedEvent()
    {
        var before = Records().Length;
        var rawEvent = Event();

        var result = await Dispatcher(Provider()).DispatchAsync(rawEvent, TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted);
        result.Certainty.Should().Be(ConnectorDeliveryCertainty.Acknowledged);

        var records = Records();
        records.Should().HaveCount(before + 1, "exactly one Kafka publish");
        using var record = JsonDocument.Parse(records[^1]);
        var value = record.RootElement.GetProperty("value");
        value.GetProperty("organization_id").GetString().Should().Be(OrgA);
        value.GetProperty("connector_id").GetString().Should().Be(AOdoo);
        value.GetProperty("source_system").GetString().Should().Be("odoo");
        value.GetProperty("payload").GetProperty("id").GetString()
            .Should().Be(rawEvent.Payload["id"]!.GetValue<string>(), "the payload arrives unchanged");
        record.RootElement.GetProperty("headers").GetProperty("organization_id").GetString().Should().Be(OrgA);
    }

    [RequiresS5EndToEndFact]
    public async Task ASecondTenant_BindsItsOwnConnector_UnderItsOwnToken()
    {
        var result = await Dispatcher(Provider()).DispatchAsync(Event(OrgB, BOdoo), TestEventTypeFences.One, ConnectorRequestProvenance.System);
        result.Should().Be(ConnectorDispatchResult.Accepted());
    }

    // ── Binding refusals, through the real dispatcher ─────────────────────────────────────────────

    [RequiresS5EndToEndFact]
    public async Task ForeignMissingDisabledAndSourceMismatch_AreRefused_WithNoRecord()
    {
        var before = Records().Length;
        var dispatcher = Dispatcher(Provider());

        foreach (var rawEvent in new[]
                 {
                     Event(OrgA, BOdoo), Event(OrgA, Missing), Event(OrgA, AOff), Event(OrgA, AOdoo, "dynamics365_business_central"),
                     Event(OrgA, ABc, "odoo"),
                 })
        {
            var result = await dispatcher.DispatchAsync(rawEvent, TestEventTypeFences.One, ConnectorRequestProvenance.System);
            result.Outcome.Should().Be(ConnectorDispatchOutcome.ProtocolFailed, "ingest answered 403");
            result.Certainty.Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered, "an HTTP answer stays conservative");
        }

        Records().Should().HaveCount(before);
    }

    // ── Pre-send acquisition failures, through the real provider ──────────────────────────────────

    [RequiresS5EndToEndFact]
    public async Task AWrongClientSecret_IsProtocolFailedBeforeSend_AndNothingReachesIngest()
    {
        var before = Records().Length;

        var result = await Dispatcher(Provider(secret: ClientSecret + "-wrong")).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.ProtocolFailedBeforeSend());
        Records().Should().HaveCount(before);
    }

    [RequiresS5EndToEndFact]
    public async Task AnUnreachableIam_IsTransientFailedDefinitelyNotSent_AndNothingReachesIngest()
    {
        var before = Records().Length;
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var result = await Dispatcher(Provider(baseUrl: $"http://127.0.0.1:{closedPort}")).DispatchAsync(Event(), TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent));
        Records().Should().HaveCount(before);
    }

    // ── The authentication matrix, direct HTTP against the real mounted route ────────────────────

    private static RSA SigningKey()
    {
        var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(S5EndToEnd.Get("ORQENTRA_S5_E2E_PRIVATE_KEY_FILE")!));
        return rsa;
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string B64(string text) => B64(Encoding.UTF8.GetBytes(text));

    private static Dictionary<string, object> Claims(Action<Dictionary<string, object>>? edit = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var claims = new Dictionary<string, object>
        {
            ["sub"] = "orqentra-api-connector-dispatch", ["org"] = OrgA, ["token_use"] = "service",
            ["scope"] = "events:publish", ["jti"] = Guid.NewGuid().ToString("D"),
            ["iat"] = now - 5, ["exp"] = now + 295, ["aud"] = "orqentra-ingest", ["iss"] = Issuer,
        };
        edit?.Invoke(claims);
        return claims;
    }

    private static string Signed(Dictionary<string, object> claims, string alg = "RS256", RSA? key = null)
    {
        var input = $"{B64(JsonSerializer.Serialize(new { alg, typ = "JWT" }))}.{B64(JsonSerializer.Serialize(claims))}";
        if (alg == "none") return input + ".";
        using var rsa = key is null ? SigningKey() : null;
        var signature = (key ?? rsa!).SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{input}.{B64(signature)}";
    }

    private static string Body(string org = OrgA, string connector = AOdoo) => JsonSerializer.Serialize(new
    {
        organization_id = org, connector_id = connector, event_time = "2026-09-28T10:00:00.000Z",
        source_category = "erp", source_system = "odoo", source_raw = "sale.order", payload = new { id = 1 },
    });

    private static async Task<(int Status, string Body)> Post(string? authorization, string body)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{IngestUrl}/v1/events")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (authorization is not null)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<string> HumanToken()
    {
        using var client = new HttpClient();
        using var response = await client.PostAsync($"{IamUrl}/v1/__e2e/human-token",
            new StringContent(JsonSerializer.Serialize(new { organizationId = OrgA }), Encoding.UTF8, "application/json"));
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("accessToken").GetString()!;
    }

    [RequiresS5EndToEndFact]
    public async Task EveryAuthenticationFailure_IsTheSame401_AndPublishesNothing()
    {
        var before = Records().Length;
        using var otherKey = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var cases = new (string Label, string? Header)[]
        {
            ("missing", null),
            ("basic", "Basic dXNlcjpwYXNz"),
            ("empty bearer", "Bearer "),
            ("malformed", "Bearer not.a.token"),
            ("alg none", "Bearer " + Signed(Claims(), "none")),
            ("wrong key", "Bearer " + Signed(Claims(), key: otherKey)),
            ("wrong issuer", "Bearer " + Signed(Claims(c => c["iss"] = "https://evil.example"))),
            ("expired", "Bearer " + Signed(Claims(c => c["exp"] = now - 1))),
            ("not yet valid", "Bearer " + Signed(Claims(c => c["nbf"] = now + 600))),
            ("wrong audience", "Bearer " + Signed(Claims(c => c["aud"] = "orqentra-api"))),
            ("wrong scope", "Bearer " + Signed(Claims(c => c["scope"] = "events:read"))),
            ("malformed org", "Bearer " + Signed(Claims(c => c["org"] = OrgA.ToUpperInvariant()))),
            ("real human IAM token", "Bearer " + await HumanToken()),
        };

        var bodies = new HashSet<string>();
        foreach (var (label, header) in cases)
        {
            var (status, body) = await Post(header, Body());
            status.Should().Be(401, label);
            bodies.Add(body);
        }

        bodies.Should().Equal(["{\"statusCode\":401,\"message\":\"Unauthorized\"}"], "no failure is distinguishable");
        Records().Should().HaveCount(before);
    }

    [RequiresS5EndToEndFact]
    public async Task ARealTokenWithAnotherOrganizationInTheBody_Is403()
    {
        var (status, body) = await Post("Bearer " + await RealServiceToken(OrgA), Body(OrgB, BOdoo));
        status.Should().Be(403);
        body.Should().Be("{\"statusCode\":403,\"message\":\"Forbidden\"}");
    }

    [RequiresS5EndToEndFact]
    public async Task ForeignAndMissing_AreByteIdentical_UnderRealRls()
    {
        var token = "Bearer " + await RealServiceToken(OrgA);
        var foreign = await Post(token, Body(OrgA, BOdoo));
        var missing = await Post(token, Body(OrgA, Missing));

        foreign.Should().Be((403, "{\"statusCode\":403,\"message\":\"Forbidden\"}"));
        missing.Should().Be(foreign);
    }

    [RequiresS5EndToEndFact]
    public async Task AMalformedConnectorId_IsTheGeneric400()
    {
        var (status, body) = await Post("Bearer " + await RealServiceToken(OrgA), Body(OrgA, "not-a-uuid"));
        status.Should().Be(400);
        body.Should().Be("{\"statusCode\":400,\"message\":\"Bad Request\"}");
    }

    // ── Leakage across both services ──────────────────────────────────────────────────────────────

    [RequiresS5EndToEndFact]
    public async Task NoTokenAndNoSecret_ReachEitherServicesLog()
    {
        var token = await RealServiceToken(OrgA);
        (await Post("Bearer " + token, Body(OrgA, Missing))).Status.Should().Be(403);
        (await Post("Bearer " + token + "x", Body())).Status.Should().Be(401);
        await Task.Delay(500); // let both processes flush

        var logs = ReadShared(S5EndToEnd.Get("ORQENTRA_S5_E2E_INGEST_LOG")!)
                   + ReadShared(S5EndToEnd.Get("ORQENTRA_S5_E2E_IAM_LOG")!);

        logs.Should().NotBeEmpty("anti-vacuity: the services did log");
        logs.Should().NotContain(token).And.NotContain(ClientSecret).And.NotContain("PRIVATE KEY");
        logs.Should().NotContain(Missing, "a refused connector id is never logged");
    }
}
