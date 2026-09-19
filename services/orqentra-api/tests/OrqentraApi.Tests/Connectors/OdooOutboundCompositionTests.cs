using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O2a — THE REGISTRATION ITSELF IS THE CONTROL.
///
/// The guard can only fence what it sits in front of, and a handler setting is only true if the composition root
/// actually sets it. Before O2a the name "odoo" matched no registration at all, so every Odoo call silently took
/// HttpClient's defaults: redirects followed, cookies shared across tenants, ambient proxy inherited. These tests
/// assert the composed pipeline, not a copy of it.
/// </summary>
public sealed class OdooOutboundCompositionTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    [Fact]
    public void TheOdooClient_IsRegistered_WithRedirectsCookiesAndProxyOff_AndAPinnedConnection()
    {
        var (primary, _) = BuildPipeline();

        var handler = primary.Should().BeOfType<SocketsHttpHandler>(
            "the Odoo client must be composed deliberately, not left to the default factory").Subject;
        handler.AllowAutoRedirect.Should().BeFalse("a redirect moves a request off the approved destination");
        handler.UseCookies.Should().BeFalse("a shared cookie container replays one tenant's session for another");
        handler.UseProxy.Should().BeFalse("an ambient proxy is an unvalidated second network path");
        handler.ConnectCallback.Should().NotBeNull("the socket must dial the address the policy validated");
        handler.SslOptions.RemoteCertificateValidationCallback.Should().BeNull(
            "certificate validation stays at platform defaults");
    }

    [Fact]
    public void TheOdooClient_PutsTheOutboundGuardInFrontOfTheTransport()
    {
        var (_, additional) = BuildPipeline();

        additional.Should().ContainSingle().Which.Should().BeOfType<OdooOutboundGuardHandler>();
    }

    [Fact]
    public void TheOdooOutboundPolicy_IsResolvable_AndTheDefaultDeploymentAuthorizesNoPrivateDestination()
    {
        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<OdooOutboundOptions>>().Value;

        scope.ServiceProvider.GetRequiredService<OdooDestinationPolicy>().Should().NotBeNull();
        options.AllowedPrivateDestinations.Should().BeEmpty("the allowlist is empty until an operator fills it");
        options.AllowInsecureHttpForAllowedPrivateDestinations.Should().BeFalse("insecure HTTP is off by default");
    }

    [Fact]
    public void TheProtectedDestinations_AreDerivedFromTheServicesOwnConfiguration()
    {
        using var scope = factory.Services.CreateScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var protectedDestinations = scope.ServiceProvider.GetRequiredService<OdooProtectedDestinations>();

        // Whatever THIS deployment configured is what is protected — no hard-coded development host names.
        var configured = new[]
            {
                configuration["Vault:Address"], configuration["ClickHouse:Url"],
                configuration["Connectors:IngestBaseUrl"], configuration["Odoo:IngestUrl"],
            }
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => new Uri(v!).Host)
            .ToList();

        configured.Should().NotBeEmpty("the fixture configures at least one dependency endpoint");
        foreach (var host in configured)
            protectedDestinations.Contains(host, []).Should().BeTrue(
                "a configured dependency host is never an Odoo destination: {0}", host);
    }

    /// <summary>Runs the registered configuration actions against a builder and returns the composed pipeline.</summary>
    private (HttpMessageHandler Primary, IList<DelegatingHandler> Additional) BuildPipeline()
    {
        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(OdooOutboundClient.Name);

        options.HttpMessageHandlerBuilderActions.Should().NotBeEmpty(
            "an unregistered name silently yields a default client");

        var builder = new CapturingHandlerBuilder(scope.ServiceProvider) { Name = OdooOutboundClient.Name };
        foreach (var action in options.HttpMessageHandlerBuilderActions) action(builder);
        return (builder.PrimaryHandler, builder.AdditionalHandlers);
    }

    private sealed class CapturingHandlerBuilder(IServiceProvider services) : HttpMessageHandlerBuilder
    {
        public override string Name { get; set; } = "";
        public override HttpMessageHandler PrimaryHandler { get; set; } = new HttpClientHandler();
        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];
        public override IServiceProvider Services { get; } = services;
        public override HttpMessageHandler Build() => PrimaryHandler;
    }
}

/// <summary>
/// ITEM 11, O2a — THE SAVE-TIME HALF: a URL carrying credentials is refused, never repaired.
/// Runtime refuses it again (see <see cref="OdooOutboundGuardTests"/>), because a row stored before this rule
/// existed must not execute merely because it is already stored.
/// </summary>
public sealed class OdooOutboundConfigurationValidationTests
{
    [Theory]
    [InlineData("https://operator:hunter2@odoo.example.com")]
    [InlineData("https://operator@odoo.example.com")]
    public void AUrlCarryingCredentials_IsRefusedAtSaveTime_WithoutEchoingThem(string url)
    {
        var errors = Validate(url);

        errors.Should().NotBeEmpty();
        var message = string.Join(" ", errors.Select(e => e.Message));
        message.Should().Contain("without embedded credentials");
        message.Should().NotContain("operator").And.NotContain("hunter2").And.NotContain("odoo.example.com");
    }

    [Fact]
    public void AnOrdinaryBaseUrl_IsStillAccepted()
    {
        Validate("https://odoo.example.com").Should().BeEmpty();
    }

    private static IReadOnlyList<ConnectorConfigurationError> Validate(string url)
    {
        var document = ConnectorConfigurationDocument.Create(
        [
            new(OdooConfigurationProvider.Keys.Url, ConnectorConfigurationValue.FromString(url)),
        ]);

        return new OdooConfigurationProvider()
            .ValidateSemantics(document, [], ConnectorConfigurationValidationMode.Create);
    }
}
