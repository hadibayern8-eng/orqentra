using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>
/// ITEM 12, S5a — THE S4 PROVIDER IS WIRED. This file was <c>IngestServiceTokenUnwiredTests</c> in S4 and is
/// INVERTED, not deleted: every fact it pinned as "absent" is now pinned as "present, exactly as reviewed".
///
/// Asserted against the REAL production container (built by <see cref="ApiWebApplicationFactory"/> with TEST
/// configuration values): the singleton provider and exchange, the validated options, the named IAM client
/// with the reviewed handler and no extra handlers, the dispatcher's dependency on the provider, the
/// dispatcher sending <c>Authorization: Bearer</c>, and startup REFUSING a missing or malformed configuration.
/// </summary>
public sealed class IngestServiceTokenCompositionTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static string ApiSource => Path.Combine(RepoRoot(), "services", "orqentra-api", "src", "OrqentraApi");

    private static string StripComments(string code)
        => Regex.Replace(code, @"//.*?$|/\*.*?\*/", "", RegexOptions.Multiline | RegexOptions.Singleline);

    // ── Registrations and lifetimes ───────────────────────────────────────────────────────────────

    [Fact]
    public void TheProvider_AndTheExchange_AreProcessWideSingletons()
    {
        var services = factory.Services;

        var provider = services.GetRequiredService<IIngestServiceTokenProvider>();
        provider.Should().BeOfType<CachingIngestServiceTokenProvider>();
        services.GetRequiredService<IIngestServiceTokenProvider>().Should().BeSameAs(provider);

        using (var a = services.CreateScope())
        using (var b = services.CreateScope())
        {
            a.ServiceProvider.GetRequiredService<IIngestServiceTokenProvider>()
                .Should().BeSameAs(b.ServiceProvider.GetRequiredService<IIngestServiceTokenProvider>(),
                    "the cache, single flight and credential back-off are process-wide (frozen D1/D2)");
        }

        services.GetRequiredService<IIamServiceTokenExchange>().Should().BeOfType<IamServiceTokenClient>();
        services.GetRequiredService<TimeProvider>().Should().BeSameAs(TimeProvider.System);
    }

    [Fact]
    public void TheDispatcher_StaysScoped_AndDependsOnTheProvider()
    {
        using var first = factory.Services.CreateScope();
        using var second = factory.Services.CreateScope();
        first.ServiceProvider.GetRequiredService<IConnectorRawEventDispatcher>()
            .Should().NotBeSameAs(second.ServiceProvider.GetRequiredService<IConnectorRawEventDispatcher>());

        typeof(ConnectorRawEventDispatcher).GetConstructors().Single().GetParameters()
            .Select(p => p.ParameterType).Should().Contain(typeof(IIngestServiceTokenProvider));
    }

    [Fact]
    public void TheOptions_AreBoundAndValidated_FromTheIamServiceTokenSection()
    {
        var options = factory.Services.GetRequiredService<IOptions<IamServiceTokenOptions>>().Value;

        options.BaseUrl.Should().Be(ApiWebApplicationFactory.UnusedTestIamBaseUrl);
        options.ClientId.Should().Be(ApiWebApplicationFactory.TestServicePrincipalClientId);
        factory.Services.GetServices<IValidateOptions<IamServiceTokenOptions>>()
            .Should().ContainSingle(v => v is IamServiceTokenOptionsValidator);
    }

    [Fact]
    public void TheNamedIamClient_UsesTheReviewedHandler_NoExtraHandlers_NoTimer()
    {
        var clientOptions = factory.Services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(IamServiceTokenClient.ClientName);

        var builder = new TestHandlerBuilder();
        foreach (var configure in clientOptions.HttpMessageHandlerBuilderActions)
            configure(builder);

        var handler = builder.PrimaryHandler.Should().BeOfType<SocketsHttpHandler>().Subject;
        handler.AllowAutoRedirect.Should().BeFalse();
        handler.UseCookies.Should().BeFalse();
        handler.UseProxy.Should().BeFalse();
        handler.AutomaticDecompression.Should().Be(DecompressionMethods.None);
        handler.SslOptions.RemoteCertificateValidationCallback.Should().BeNull();
        builder.AdditionalHandlers.Should().BeEmpty("no retry or resilience handler may re-send a credential");

        factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient(IamServiceTokenClient.ClientName)
            .Timeout.Should().Be(Timeout.InfiniteTimeSpan);
    }

    private sealed class TestHandlerBuilder : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; } = IamServiceTokenClient.ClientName;
        public override HttpMessageHandler PrimaryHandler { get; set; } = new HttpClientHandler();
        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];
        public override HttpMessageHandler Build() => PrimaryHandler;
    }

    // ── Startup refuses a missing or malformed configuration ──────────────────────────────────────

    public static TheoryData<string, string> InvalidSettings => new()
    {
        { "IamServiceToken:BaseUrl", "" },
        { "IamServiceToken:BaseUrl", "http://iam.orqentra.example" },
        { "IamServiceToken:BaseUrl", "http://orqentra-ingest.orqentra-prod.svc.cluster.local" },
        { "IamServiceToken:ClientId", "" },
        { "IamServiceToken:ClientSecret", "" },
        { "IamServiceToken:ClientSecret", "short" },
    };

    [Theory]
    [MemberData(nameof(InvalidSettings))]
    public void Startup_Refuses_AMissingOrMalformedIamConfiguration(string key, string value)
    {
        using var broken = factory.WithWebHostBuilder(b => b.UseSetting(key, value));

        var act = () => broken.Services;

        var thrown = act.Should().Throw<Exception>().Which;
        var text = thrown.ToString();
        text.Should().Contain("IamServiceToken");
        text.Should().NotContain(ApiWebApplicationFactory.TestServicePrincipalClientSecret,
            "a configuration refusal names the requirement, never the secret");
    }

    // ── The dispatcher authenticates, in the ONE generic place ───────────────────────────────────

    [Fact]
    public async Task TheDispatcher_SendsTheProvidersTokenAsBearer_ForTheEventsTrustedOrganization()
    {
        HttpRequestMessage? captured = null;
        var tokens = new TestIngestServiceTokens();
        var handler = new S4ScriptedHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)));
        var dispatcher = new ConnectorRawEventDispatcher(
            new SingleClientFactory(new CapturingHandler(handler, r => captured = r)),
            Options.Create(new ConnectorIngestOptions { IngestBaseUrl = "http://127.0.0.1:3001" }),
            tokens,
            NullLogger<ConnectorRawEventDispatcher>.Instance);

        var result = await dispatcher.DispatchAsync(new ConnectorRawEvent
        {
            OrganizationId = S4.OrgA,
            ConnectorId = Guid.Parse(S4.OrgC),
            EventTime = DateTimeOffset.UnixEpoch,
            SourceCategory = "erp",
            SourceSystem = "odoo",
            SourceRaw = "sale.order",
            Payload = new JsonObject(),
        }, TestEventTypeFences.One, ConnectorRequestProvenance.System);

        result.Should().Be(ConnectorDispatchResult.Accepted());
        tokens.Organizations.Should().Equal(S4.OrgA);
        captured!.Headers.Authorization!.Scheme.Should().Be("Bearer");
        captured.Headers.Authorization.Parameter.Should().Be(TestIngestServiceTokens.Token);
    }

    [Fact]
    public void NoConnectorSpecificFile_HoldsATokenAClientOrAnIamAddress()
    {
        var dispatch = Path.Combine(ApiSource, "Connectors", "Framework", "Dispatch");
        var markers = new[] { "IngestAuthentication", "IngestServiceToken", "IamServiceToken", "ApplyTo(" };

        var offenders = Directory.EnumerateFiles(ApiSource, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(dispatch, StringComparison.OrdinalIgnoreCase))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(p => markers.Any(m => StripComments(File.ReadAllText(p)).Contains(m, StringComparison.Ordinal)))
            .Select(p => Path.GetRelativePath(ApiSource, p))
            .ToList();

        offenders.Should().BeEmpty("authentication lives in the ONE generic dispatcher, never in a connector");
        Directory.EnumerateFiles(Path.Combine(ApiSource, "Connectors", "Odoo"), "*.cs").Should().NotBeEmpty();
        Directory.EnumerateFiles(Path.Combine(ApiSource, "Connectors", "Dynamics365BusinessCentral"), "*.cs")
            .Should().NotBeEmpty("the scan must actually cover both connectors");
    }

    // ── The published contract ────────────────────────────────────────────────────────────────────

    [Fact]
    public void ThePublishedContract_IsTheOneThisClientSpeaks()
    {
        var yaml = File.ReadAllText(Path.Combine(RepoRoot(), "contracts", "openapi.yaml"));
        var start = yaml.IndexOf("  /auth/service-token:", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var next = Regex.Match(yaml[(start + 5)..], @"^  /", RegexOptions.Multiline);
        var op = next.Success ? yaml.Substring(start, next.Index + 5) : yaml[start..];

        op.Should().Contain("post:");
        op.Should().Contain("required: [clientId, clientSecret, organizationId]");
        op.Should().Contain("required: [accessToken, expiresIn]");
        op.Should().Contain("minimum: 120").And.Contain("maximum: 900");
        op.Should().Contain("\"200\":");
        Regex.Matches(op, "additionalProperties: false").Count.Should().Be(2);

        IamServiceTokenDestination.EndpointPath.Should().Be("/v1" + "/auth/service-token");
        IamServiceTokenClient.MinExpiresInSeconds.Should().Be(120);
        IamServiceTokenClient.MaxExpiresInSeconds.Should().Be(900);
    }

    private sealed class CapturingHandler(HttpMessageHandler inner, Action<HttpRequestMessage> capture) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            capture(request);
            return base.SendAsync(request, ct);
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
