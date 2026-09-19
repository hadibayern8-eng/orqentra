using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O2a — THE ODOO DESTINATION BOUNDARY, PROVEN WITHOUT A NETWORK.
///
/// Every test drives the REAL <see cref="OdooOutboundGuardHandler"/> over the REAL
/// <see cref="OdooDestinationPolicy"/>, with only DNS and the socket replaced. A refusal is proven the only way
/// that means anything: the recording handler beneath the guard received ZERO requests, so the credential in the
/// body or the Authorization header never left the process.
///
/// NO INTERNET, NO LIVE ODOO, NO MACHINE STATE. The resolver is a dictionary, the "source" is a recorder, and
/// the documentation ranges (203.0.113.0/24, 198.51.100.0/24) stand in for public addresses.
/// </summary>
public sealed class OdooOutboundGuardTests
{
    private const string PublicHost = "odoo.example.com";
    private const string PublicUrl = "https://odoo.example.com";
    private static readonly IPAddress PublicIp = IPAddress.Parse("203.0.113.10");
    private static readonly IPAddress OtherPublicIp = IPAddress.Parse("198.51.100.42");
    private static readonly IPAddress PrivateIp = IPAddress.Parse("10.1.2.3");

    // ══ Public destinations ═══════════════════════════════════════════════════

    [Fact]
    public async Task APublicHttpsDestination_IsReached_AndThePinnedAddressIsTheOneValidated()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp);

        var response = await rig.GetAsync($"{PublicUrl}/xmlrpc/2/common");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        rig.Inner.Requests.Should().ContainSingle();
        OdooOutboundConnection.PinnedFor(rig.Inner.Requests[0])
            .Should().Be(new IPEndPoint(PublicIp, 443), "the socket dials the address the policy classified");
    }

    [Fact]
    public async Task APublicHttpDestination_IsRefused_BecausePlainHttpIsNotPermitted()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp);

        await rig.ShouldRefuse($"http://{PublicHost}/xmlrpc/2/common",
            OdooDestinationRefusal.InsecureHttp, OdooOutboundMessages.InsecureHttp);
    }

    [Fact]
    public async Task APublicHttpDestination_StaysRefused_EvenWithTheInsecureSwitchOn()
    {
        var rig = new GuardRig(insecureHttp: true).Resolving(PublicHost, PublicIp);

        await rig.ShouldRefuse($"http://{PublicHost}", OdooDestinationRefusal.InsecureHttp);
    }

    // ══ Private destinations and the operator allowlist ═══════════════════════

    [Fact]
    public async Task APrivateDestination_IsRefused_WhenNoOperatorAuthorizedIt()
    {
        var rig = new GuardRig().Resolving(PublicHost, PrivateIp);

        await rig.ShouldRefuse($"{PublicUrl}/xmlrpc/2/common",
            OdooDestinationRefusal.PrivateNotAuthorized, OdooOutboundMessages.NotPermitted);
    }

    [Fact]
    public async Task APrivateDestination_IsReached_WhenTheOperatorListedThatExactHost()
    {
        var rig = new GuardRig(allowed: ["odoo.internal.example:443"])
            .Resolving("odoo.internal.example", PrivateIp);

        var response = await rig.GetAsync("https://odoo.internal.example/xmlrpc/2/common");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        rig.Inner.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task AnOperatorEntry_AuthorizesOnlyThatExactHost_NeverALookalikeOrSubdomain()
    {
        var rig = new GuardRig(allowed: ["example.com:443"])
            .Resolving("evil-example.com", PrivateIp)
            .Resolving("sub.example.com", PrivateIp);

        await rig.ShouldRefuse("https://evil-example.com", OdooDestinationRefusal.PrivateNotAuthorized);
        await rig.ShouldRefuse("https://sub.example.com", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AnOperatorEntryNamingAPort_AuthorizesThatPortOnly()
    {
        var rig = new GuardRig(allowed: ["odoo.internal.example:8069"])
            .Resolving("odoo.internal.example", PrivateIp);

        (await rig.GetAsync("https://odoo.internal.example:8069")).StatusCode.Should().Be(HttpStatusCode.OK);
        await rig.ShouldRefuse("https://odoo.internal.example:8443", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AnOperatorEntryNamingTheDefaultHttpsPort_AuthorizesTheUrlThatOmitsIt()
    {
        // https://host HAS a port: 443, the scheme default. The entry must still say so explicitly.
        var rig = new GuardRig(allowed: ["odoo.internal.example:443"])
            .Resolving("odoo.internal.example", PrivateIp);

        (await rig.GetAsync("https://odoo.internal.example")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.GetAsync("https://odoo.internal.example:443")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnOperatorEntryNamingTheDefaultHttpsPort_AuthorizesNoOtherPortOnThatHost()
    {
        var rig = new GuardRig(allowed: ["odoo.internal.example:443"])
            .Resolving("odoo.internal.example", PrivateIp);

        await rig.ShouldRefuse("https://odoo.internal.example:8443", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AuthorizingOneServiceOnAHost_AuthorizesNoOtherServiceOnTheSameMachine()
    {
        // The whole point of the exact-endpoint rule: 8069 is Odoo; 22, 5432, 6379 and 8200 are not.
        var rig = new GuardRig(allowed: ["10.1.2.3:8069"], insecureHttp: true)
            .Resolving("odoo.internal.example", PrivateIp);

        (await rig.GetAsync("https://odoo.internal.example:8069")).StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var port in new[] { 22, 5432, 6379, 8200, 443 })
            await rig.ShouldRefuse($"https://odoo.internal.example:{port}", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AnIPv6OperatorEntry_AuthorizesThatAddressAndPortOnly()
    {
        var rig = new GuardRig(allowed: ["[fd00::1]:8069"])
            .Resolving("odoo.internal.example", IPAddress.Parse("fd00::1"));

        (await rig.GetAsync("https://odoo.internal.example:8069")).StatusCode.Should().Be(HttpStatusCode.OK);
        await rig.ShouldRefuse("https://odoo.internal.example:8070", OdooDestinationRefusal.PrivateNotAuthorized);
        await rig.ShouldRefuse("https://odoo.internal.example", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AnOperatorEntryMayNameAnExactAddress_IncludingItsIPv4MappedForm()
    {
        var rig = new GuardRig(allowed: ["10.1.2.3:443"])
            .Resolving("odoo.internal.example", IPAddress.Parse("::ffff:10.1.2.3"));

        (await rig.GetAsync("https://odoo.internal.example")).StatusCode.Should().Be(HttpStatusCode.OK);
        await rig.ShouldRefuse("https://odoo.internal.example:8069", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AnIPv4MappedPrivateAddress_IsClassifiedPrivate_NotAsAnOrdinaryIPv6PublicAddress()
    {
        // ::ffff:10.1.2.3 IS 10.1.2.3. A policy that classified the mapped form as a plain IPv6 address would
        // call it public and dial straight into the private network.
        var rig = new GuardRig().Resolving("odoo.internal.example", IPAddress.Parse("::ffff:10.1.2.3"));

        await rig.ShouldRefuse("https://odoo.internal.example", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AnIPv6UniqueLocalDestination_IsPrivate_AndNeedsTheOperatorToListIt()
    {
        var ula = IPAddress.Parse("fd00::1");
        var refused = new GuardRig().Resolving("odoo.internal.example", ula);
        await refused.ShouldRefuse("https://odoo.internal.example", OdooDestinationRefusal.PrivateNotAuthorized);

        var allowed = new GuardRig(allowed: ["odoo.internal.example:443"]).Resolving("odoo.internal.example", ula);
        (await allowed.GetAsync("https://odoo.internal.example")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ══ Plain HTTP for an allowlisted private destination ═════════════════════

    [Fact]
    public async Task AnAllowlistedPrivateDestination_OverPlainHttp_IsRefusedUntilTheOperatorSwitchesItOn()
    {
        var closed = new GuardRig(allowed: ["odoo.internal.example:80"]).Resolving("odoo.internal.example", PrivateIp);
        await closed.ShouldRefuse("http://odoo.internal.example", OdooDestinationRefusal.InsecureHttp);

        var open = new GuardRig(allowed: ["odoo.internal.example:80"], insecureHttp: true)
            .Resolving("odoo.internal.example", PrivateIp);
        (await open.GetAsync("http://odoo.internal.example")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task PlainHttpToAnAllowlistedPrivateEndpoint_AuthorizesThatPortOnly_EvenWithTheSwitchOn()
    {
        var rig = new GuardRig(allowed: ["10.20.30.40:8069"], insecureHttp: true)
            .Resolving("odoo.internal.example", IPAddress.Parse("10.20.30.40"));

        (await rig.GetAsync("http://odoo.internal.example:8069")).StatusCode.Should().Be(HttpStatusCode.OK);
        await rig.ShouldRefuse("http://odoo.internal.example:8070", OdooDestinationRefusal.PrivateNotAuthorized);
    }

    // ══ Always denied, whatever the operator lists ════════════════════════════

    [Theory]
    [InlineData("127.0.0.1")]          // IPv4 loopback
    [InlineData("::1")]                // IPv6 loopback
    [InlineData("::ffff:127.0.0.1")]   // IPv4-mapped loopback
    [InlineData("0.0.0.0")]            // unspecified
    [InlineData("::")]                 // unspecified, IPv6
    [InlineData("169.254.1.1")]        // link-local
    [InlineData("169.254.169.254")]    // cloud metadata
    [InlineData("fe80::1")]            // IPv6 link-local
    [InlineData("239.1.2.3")]          // multicast
    [InlineData("255.255.255.255")]    // broadcast
    public async Task AnAlwaysDeniedAddress_IsRefused_EvenWhenTheOperatorListedTheHost(string address)
    {
        var rig = new GuardRig(allowed: ["odoo.internal.example:443", "odoo.internal.example:80"], insecureHttp: true)
            .Resolving("odoo.internal.example", IPAddress.Parse(address));

        await rig.ShouldRefuse("https://odoo.internal.example", OdooDestinationRefusal.DeniedAddress);
        await rig.ShouldRefuse("http://odoo.internal.example", OdooDestinationRefusal.DeniedAddress);
    }

    [Fact]
    public async Task AnIpLiteralDestination_IsClassifiedDirectly_WithNoResolution()
    {
        var rig = new GuardRig();   // the resolver knows nothing: a literal must not need it

        await rig.ShouldRefuse("https://127.0.0.1", OdooDestinationRefusal.DeniedAddress);
        await rig.ShouldRefuse("https://[::1]", OdooDestinationRefusal.DeniedAddress);
        await rig.ShouldRefuse("https://10.1.2.3", OdooDestinationRefusal.PrivateNotAuthorized);
        rig.Resolver.Calls.Should().Be(0, "an address needs no name resolution");
    }

    // ══ DNS ═══════════════════════════════════════════════════════════════════

    [Fact]
    public async Task OneForbiddenAnswer_RefusesTheWholeDestination_NeverThePublicOneOfTheTwo()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp, IPAddress.Loopback);

        await rig.ShouldRefuse(PublicUrl, OdooDestinationRefusal.DeniedAddress);
    }

    [Fact]
    public async Task OnePrivateAnswerAmongPublicOnes_DownGradesTheWholeDestinationToPrivate()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp, PrivateIp);

        await rig.ShouldRefuse(PublicUrl, OdooDestinationRefusal.PrivateNotAuthorized);
    }

    [Fact]
    public async Task AResolutionFailure_IsRefused_WithoutNamingTheHost()
    {
        var rig = new GuardRig();   // no entry for this host → the fake resolver throws

        await rig.ShouldRefuse(PublicUrl, OdooDestinationRefusal.ResolutionFailed, OdooOutboundMessages.Unresolvable);
    }

    [Fact]
    public async Task AnEmptyResolution_IsRefused_RatherThanTreatedAsNothingToCheck()
    {
        var rig = new GuardRig().Resolving(PublicHost);

        await rig.ShouldRefuse(PublicUrl, OdooDestinationRefusal.ResolutionFailed);
    }

    // ══ DNS rebinding: the validated address is the dialled address ═══════════

    [Fact]
    public async Task TheConnectionUsesTheValidatedAddress_SoASecondResolutionCannotRebindIt()
    {
        // The name resolves public first and private afterwards: the classic rebinding sequence.
        var rig = new GuardRig().ResolvingInTurn(PublicHost, [PublicIp], [PrivateIp]);

        await rig.GetAsync(PublicUrl);

        var pinned = OdooOutboundConnection.PinnedFor(rig.Inner.Requests[0]);
        pinned.Should().Be(new IPEndPoint(PublicIp, 443),
            "the transport dials what the guard validated, not whatever DNS says at connect time");
        rig.Resolver.Calls.Should().Be(1, "one request resolves once");
    }

    [Fact]
    public void AnUnpinnedRequest_HasNoEndpointToDial_SoTheConnectCallbackCannotFallBackToDns()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PublicUrl);

        OdooOutboundConnection.PinnedFor(request).Should().BeNull();
    }

    // ══ Declared destination ══════════════════════════════════════════════════

    [Fact]
    public async Task ARequestThatDeclaresNoDestination_IsRefused_BecauseForgettingMustFailClosed()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp);

        using var request = new HttpRequestMessage(HttpMethod.Get, PublicUrl);   // no Declare(...)
        var act = () => rig.Client.SendAsync(request);

        (await act.Should().ThrowAsync<OdooOutboundRefusedException>()).Which.Refusal
            .Should().Be(OdooDestinationRefusal.Undeclared);
        rig.Inner.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ARequestThatWanderedOffItsDeclaredOrigin_IsRefused()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp).Resolving("elsewhere.example.com", OtherPublicIp);

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://elsewhere.example.com/xmlrpc/2/common");
        OdooOutboundDeclaration.Declare(request, PublicUrl);
        var act = () => rig.Client.SendAsync(request);

        (await act.Should().ThrowAsync<OdooOutboundRefusedException>()).Which.Refusal
            .Should().Be(OdooDestinationRefusal.Undeclared);
        rig.Inner.Requests.Should().BeEmpty();
    }

    // ══ URI shape ═════════════════════════════════════════════════════════════

    [Fact]
    public async Task AStoredUrlCarryingCredentials_IsRefusedAtRuntime_AndNeitherIsEverEchoed()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp);

        var refusal = await rig.ShouldRefuse($"https://operator:hunter2@{PublicHost}",
            OdooDestinationRefusal.UserInfoPresent, OdooOutboundMessages.MalformedUrl);

        refusal.Message.Should().NotContain("operator").And.NotContain("hunter2").And.NotContain(PublicHost);
    }

    [Theory]
    [InlineData("ftp://odoo.example.com")]
    [InlineData("file:///etc/passwd")]
    public async Task AnUnsupportedScheme_IsRefused(string url)
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp);

        await rig.ShouldRefuse(url, OdooDestinationRefusal.UnsupportedScheme, OdooOutboundMessages.MalformedUrl);
    }

    // ══ Redirects ═════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task EveryRedirect_IsRefused_AndItsLocationIsNeitherFollowedNorEchoed(int status)
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp);
        rig.Inner.Respond = _ =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status);
            response.Headers.Location = new Uri("http://127.0.0.1:8200/v1/secret");
            return response;
        };

        var refusal = await rig.ShouldRefuse($"{PublicUrl}/xmlrpc/2/common",
            OdooDestinationRefusal.RedirectRefused, OdooOutboundMessages.Redirect, expectedInnerRequests: 1);

        refusal.Message.Should().NotContain("127.0.0.1").And.NotContain("8200").And.NotContain("secret");
    }

    [Fact]
    public async Task ARedirectTarget_ReceivesNoRequest_SoNoCredentialIsEverReplayed()
    {
        var rig = new GuardRig().Resolving(PublicHost, PublicIp).Resolving("attacker.example.com", OtherPublicIp);
        rig.Inner.Respond = request =>
        {
            // Only the first hop is the source; anything addressed elsewhere would be a followed redirect.
            if (request.RequestUri!.Host != PublicHost) return new HttpResponseMessage(HttpStatusCode.OK);
            var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
            response.Headers.Location = new Uri("https://attacker.example.com/xmlrpc/2/object");
            return response;
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{PublicUrl}/xmlrpc/2/object")
        {
            Content = new StringContent("<methodCall><params><value>api-key-material</value></params></methodCall>"),
        };
        request.Headers.Add("Authorization", "Bearer api-key-material");
        OdooOutboundDeclaration.Declare(request, PublicUrl);

        var act = () => rig.Client.SendAsync(request);

        await act.Should().ThrowAsync<OdooOutboundRefusedException>();
        rig.Inner.Requests.Should().ContainSingle().Which.RequestUri!.Host.Should().Be(PublicHost);
        rig.Inner.Requests.Should().NotContain(r => r.RequestUri!.Host == "attacker.example.com");
    }

    // ══ Orqentra's own infrastructure ═════════════════════════════════════════

    [Theory]
    [InlineData("https://vault.internal.example")]            // Vault:Address
    [InlineData("https://db.internal.example")]               // ConnectionStrings:Postgres host
    [InlineData("https://ingest.internal.example")]           // Connectors:IngestBaseUrl
    public async Task OrqentrasOwnDependencies_AreRefused_EvenWhenTheOperatorListedThem(string url)
    {
        var host = new Uri(url).Host;
        var rig = new GuardRig(
                allowed: [$"{host}:443"],
                insecureHttp: true,
                infrastructure: ["https://vault.internal.example:8200", "db.internal.example:5432",
                                 "https://ingest.internal.example:3001"])
            .Resolving(host, PrivateIp);

        await rig.ShouldRefuse(url, OdooDestinationRefusal.OrqentraInfrastructure, OdooOutboundMessages.NotPermitted);
    }

    [Fact]
    public async Task AnInfrastructureAddress_IsRefused_EvenWhenReachedThroughADifferentName()
    {
        var rig = new GuardRig(allowed: ["odoo.internal.example:443"], infrastructure: ["10.9.9.9"])
            .Resolving("odoo.internal.example", IPAddress.Parse("10.9.9.9"));

        await rig.ShouldRefuse("https://odoo.internal.example", OdooDestinationRefusal.OrqentraInfrastructure);
    }

    // ══ Operator configuration validation ═════════════════════════════════════

    [Theory]
    [InlineData("https://odoo.internal.example")]   // scheme
    [InlineData("odoo.internal.example/path")]      // path
    [InlineData("*.internal.example")]              // wildcard
    [InlineData("odoo.internal.example:70000")]     // port out of range
    [InlineData("odoo.internal.example:not-a-port")]
    [InlineData("")]
    [InlineData("odoo.internal.example")]           // portless: would authorize every service on that host
    [InlineData("10.1.2.3")]                        // portless address
    [InlineData("[fd00::1]")]                       // portless IPv6 literal
    [InlineData("fd00::1")]                         // bare IPv6 literal, which cannot carry a port
    public void AMalformedOperatorEntry_StopsTheDeployment(string entry)
    {
        var result = new OdooOutboundOptionsValidator().Validate(
            null, new OdooOutboundOptions { AllowedPrivateDestinations = [entry] });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().NotContain(entry.Length > 0 ? entry : " ",
            "the failure names the shape, never the configured value");
    }

    [Theory]
    [InlineData("odoo.internal.example:8069")]
    [InlineData("odoo.internal.example:443")]
    [InlineData("10.1.2.3:8069")]
    [InlineData("[fd00::1]:8069")]
    public void AWellFormedOperatorEntry_NamesAHostOrAddressAndItsPort(string entry)
    {
        new OdooOutboundOptionsValidator()
            .Validate(null, new OdooOutboundOptions { AllowedPrivateDestinations = [entry] })
            .Succeeded.Should().BeTrue();
    }

    [Fact]
    public void APortlessOperatorEntry_StopsTheDeployment_AndSaysWhatTheShapeMustBe()
    {
        var result = new OdooOutboundOptionsValidator().Validate(
            null, new OdooOutboundOptions { AllowedPrivateDestinations = ["odoo.internal.example"] });

        result.Failed.Should().BeTrue("a portless entry would authorize every service on that machine");
        result.FailureMessage.Should().Contain("explicit port");
        result.FailureMessage.Should().NotContain("odoo.internal.example");
    }

    // ── Rig ───────────────────────────────────────────────────────────────────

    private sealed class GuardRig
    {
        public GuardRig(
            string[]? allowed = null, bool insecureHttp = false, string[]? infrastructure = null)
        {
            var options = Options.Create(new OdooOutboundOptions
            {
                AllowedPrivateDestinations = allowed ?? [],
                AllowInsecureHttpForAllowedPrivateDestinations = insecureHttp,
            });
            var policy = new OdooDestinationPolicy(options, Resolver, OdooProtectedDestinations.FromEndpoints(infrastructure ?? []));
            var guard = new OdooOutboundGuardHandler(policy, NullLogger<OdooOutboundGuardHandler>.Instance)
            {
                InnerHandler = Inner,
            };
            Client = new HttpClient(guard);
        }

        public FakeResolver Resolver { get; } = new();
        public RecordingSource Inner { get; } = new();
        public HttpClient Client { get; }

        public GuardRig Resolving(string host, params IPAddress[] addresses)
        {
            Resolver.Answers[host] = [addresses];
            return this;
        }

        /// <summary>Successive resolutions of one host: the rebinding shape.</summary>
        public GuardRig ResolvingInTurn(string host, params IPAddress[][] answers)
        {
            Resolver.Answers[host] = answers.ToList();
            return this;
        }

        public async Task<HttpResponseMessage> GetAsync(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            OdooOutboundDeclaration.Declare(request, Origin(url));
            return await Client.SendAsync(request);
        }

        public async Task<OdooOutboundRefusedException> ShouldRefuse(
            string url, OdooDestinationRefusal expected, string? expectedMessage = null, int expectedInnerRequests = 0)
        {
            var before = Inner.Requests.Count;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            OdooOutboundDeclaration.Declare(request, Origin(url));
            var act = () => Client.SendAsync(request);

            var refusal = (await act.Should().ThrowAsync<OdooOutboundRefusedException>()).Which;
            refusal.Refusal.Should().Be(expected);
            if (expectedMessage is not null) refusal.Message.Should().Be(expectedMessage);
            (Inner.Requests.Count - before).Should().Be(expectedInnerRequests,
                "a refused destination must never receive the request");
            return refusal;
        }

        /// <summary>The declared origin is the tenant's base URL: scheme, host and port of the request.</summary>
        private static string Origin(string url)
        {
            var uri = new Uri(url, UriKind.RelativeOrAbsolute);
            return uri.IsAbsoluteUri && (uri.Scheme == "http" || uri.Scheme == "https")
                ? uri.GetLeftPart(UriPartial.Authority)
                : url;
        }
    }

    private sealed class FakeResolver : IOdooAddressResolver
    {
        public Dictionary<string, List<IPAddress[]>> Answers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Calls { get; private set; }

        public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken ct)
        {
            Calls++;
            if (!Answers.TryGetValue(host, out var sequence))
                throw new System.Net.Sockets.SocketException(11001);   // host not found

            var index = Math.Min(Calls - 1, sequence.Count - 1);
            return Task.FromResult<IReadOnlyList<IPAddress>>(sequence[index]);
        }
    }

    /// <summary>The "Odoo" beneath the guard. A request reaching here is a request that left the process.</summary>
    private sealed class RecordingSource : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage>? Respond { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(Respond?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
