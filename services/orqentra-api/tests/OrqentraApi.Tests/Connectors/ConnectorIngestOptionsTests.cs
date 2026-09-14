using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The ingest destination is REQUIRED, ENVIRONMENT-BACKED configuration that is validated at STARTUP.
///
/// Why this is worth its own suite: a repository default would have made every misconfigured deployment
/// look healthy while its connector events went somewhere unintended — or nowhere — and the mistake
/// would only surface when somebody audited a pipeline. There is therefore no default, and the shape is
/// proven before the service accepts traffic rather than on the first dispatch.
///
/// The SHAPE is pinned, not one host: loopback locally, a Kubernetes service name in a cluster, and a
/// test harness address are all legitimate, so pinning a hostname here would break the deployments this
/// rule exists to protect.
/// </summary>
public sealed class ConnectorIngestOptionsTests
{
    private static ValidateOptionsResult Validate(string? value)
        => new ConnectorIngestOptionsValidator()
            .Validate(Options.DefaultName, new ConnectorIngestOptions { IngestBaseUrl = value });

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AMissingDestination_IsRefused_AndSaysHowToSupplyIt(string? value)
    {
        var result = Validate(value);

        result.Failed.Should().BeTrue("there is deliberately no repository default");
        result.FailureMessage.Should().Contain("Connectors__IngestBaseUrl",
            "the message must name the environment spelling an operator actually sets");
    }

    [Theory]
    [InlineData("ingest.internal:3001")]          // no scheme
    [InlineData("/v1/events")]                    // relative
    [InlineData("orqentra-ingest")]               // bare host
    public void ARelativeOrSchemelessAddress_IsRefused(string value)
        => Validate(value).Failed.Should().BeTrue();

    [Theory]
    [InlineData("ftp://ingest.internal")]
    [InlineData("file:///tmp/ingest")]
    [InlineData("ws://ingest.internal:3001")]
    public void AnUnsupportedScheme_IsRefused(string value)
        => Validate(value).Failed.Should().BeTrue();

    [Fact]
    public void UserinfoIsRefused_BecauseCredentialsNeverBelongInAServiceAddress()
    {
        var result = Validate("http://user:pass@ingest.internal:3001");

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().NotContain("pass", "a validation message must not echo the value");
    }

    [Fact]
    public void AFragmentIsRefused_BecauseThisIsABaseAddress()
        => Validate("http://ingest.internal:3001#section").Failed.Should().BeTrue();

    [Theory]
    [InlineData("http://ingest.internal:3001/v1/events")]
    [InlineData("https://ingest.internal/V1/Events")]
    public void ABaseThatAlreadyCarriesTheEventsRoute_IsRefused(string value)
    {
        var result = Validate(value);

        result.Failed.Should().BeTrue("appending the route again would post to /v1/events/v1/events");
        result.FailureMessage.Should().Contain("/v1/events");
    }

    [Theory]
    [InlineData("http://localhost:3001")]
    [InlineData("http://127.0.0.1:3001")]
    [InlineData("https://orqentra-ingest.orqentra-prod.svc.cluster.local")]
    [InlineData("https://ingest.internal:8443/gateway")]
    [InlineData("http://ingest.internal:3001/")]
    public void AnAbsoluteHttpOrHttpsBase_IsAccepted(string value)
        => Validate(value).Succeeded.Should().BeTrue(
            "the SHAPE is the contract; loopback, a cluster DNS name and a gateway path are all legitimate");

    // ── Startup behaviour, through the real options pipeline ──────────────────

    private static IServiceProvider Host(string? value)
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Connectors:IngestBaseUrl"] = value })
            .Build();

        services.AddOptions<ConnectorIngestOptions>()
            .Bind(configuration.GetSection(ConnectorIngestOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ConnectorIngestOptions>, ConnectorIngestOptionsValidator>();

        return services.BuildServiceProvider();
    }

    [Fact]
    public void AValidConfiguration_Binds_FromTheDocumentedSectionAndKey()
    {
        var options = Host("http://ingest.internal:3001")
            .GetRequiredService<IOptions<ConnectorIngestOptions>>().Value;

        options.IngestBaseUrl.Should().Be("http://ingest.internal:3001");
        ConnectorIngestOptions.SectionName.Should().Be("Connectors",
            "the environment spelling Connectors__IngestBaseUrl depends on this section name");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-url")]
    [InlineData("ftp://ingest.internal")]
    public void AnInvalidConfiguration_FailsWhenTheOptionsAreResolved(string? value)
    {
        var provider = Host(value);

        var act = () => provider.GetRequiredService<IOptions<ConnectorIngestOptions>>().Value;

        act.Should().Throw<OptionsValidationException>(
            "the service must fail closed rather than dispatch to an unintended destination");
    }
}
