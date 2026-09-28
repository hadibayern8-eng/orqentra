using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.Dispatch.IngestAuthentication;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>
/// ITEM 12, S4 IS BUILT AND UNWIRED. These pin the fence S5 will cross, each fact separately:
/// the production container registers none of the S4 types and configures no IAM client; the composition
/// source names none of them; the live dispatcher takes no provider and still sends NO Authorization header;
/// and the published OpenAPI contract is the one this client speaks.
///
/// The dispatcher header test is written for S5 to INVERT, not delete.
/// </summary>
public sealed class IngestServiceTokenUnwiredTests(ApiWebApplicationFactory factory)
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

    [Fact]
    public void TheProductionContainer_RegistersNoS4Type()
    {
        var services = factory.Services;

        services.GetService<IIngestServiceTokenProvider>().Should().BeNull();
        services.GetService<CachingIngestServiceTokenProvider>().Should().BeNull();
        services.GetService<IIamServiceTokenExchange>().Should().BeNull();
        services.GetService<IamServiceTokenClient>().Should().BeNull();
        services.GetService<IValidateOptions<IamServiceTokenOptions>>().Should().BeNull();
    }

    [Fact]
    public void TheProductionContainer_ConfiguresNoIamClient_AndBindsNoIamConfiguration()
    {
        var clientOptions = factory.Services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(IamServiceTokenClient.ClientName);
        clientOptions.HttpMessageHandlerBuilderActions.Should().BeEmpty();
        clientOptions.HttpClientActions.Should().BeEmpty();

        // The test host starts with no IamServiceToken section at all — nothing requires one yet.
        factory.Services.GetRequiredService<IConfiguration>()
            .GetSection(IamServiceTokenOptions.SectionName).Exists().Should().BeFalse();
    }

    [Fact]
    public void NoProductionFile_OutsideTheS4Folder_ReachesTheS4Types()
    {
        var s4Folder = Path.Combine(ApiSource, "Connectors", "Framework", "Dispatch", "IngestAuthentication");
        var markers = new[] { "IngestAuthentication", "IngestServiceToken", "IamServiceToken" };

        var offenders = Directory.EnumerateFiles(ApiSource, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.StartsWith(s4Folder, StringComparison.OrdinalIgnoreCase))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(p => markers.Any(m => StripComments(File.ReadAllText(p)).Contains(m, StringComparison.Ordinal)))
            .Select(p => Path.GetRelativePath(ApiSource, p))
            .ToList();

        offenders.Should().BeEmpty("S5, not S4, wires the provider into the dispatcher and the composition root");
        Directory.EnumerateFiles(ApiSource, "OrqentraApiServiceRegistration.cs", SearchOption.AllDirectories)
            .Should().ContainSingle("the scan must actually cover the composition root");
    }

    [Fact]
    public void TheLiveDispatcher_TakesNoTokenProvider()
    {
        var parameters = typeof(ConnectorRawEventDispatcher).GetConstructors()
            .SelectMany(c => c.GetParameters()).Select(p => p.ParameterType).ToList();

        parameters.Should().NotContain(t => t.Namespace == typeof(IIngestServiceTokenProvider).Namespace);
    }

    [Fact]
    public async Task TheLiveDispatcher_StillSendsNoAuthorizationHeader()
    {
        HttpRequestMessage? captured = null;
        var handler = new S4ScriptedHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted)));
        var recording = new CapturingHandler(handler, r => captured = r);
        var dispatcher = new ConnectorRawEventDispatcher(
            new SingleClientFactory(recording),
            Options.Create(new ConnectorIngestOptions { IngestBaseUrl = "http://127.0.0.1:3001" }),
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
        });

        result.IsAccepted.Should().BeTrue();
        captured.Should().NotBeNull();
        captured!.Headers.Authorization.Should().BeNull("S4 is unwired: the dispatcher stays anonymous until S5");
        captured.Headers.Should().NotContain(h => h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase));
    }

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
        Regex.Matches(op, "additionalProperties: false").Count.Should().Be(2,
            "both the request and the 200 body are closed shapes, which is what the client's strict parse relies on");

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
