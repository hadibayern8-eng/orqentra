using System.Net;
using System.Net.Http;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O3a — THE GENERIC DISPATCH BOUNDARY, AS PRODUCTION ACTUALLY COMPOSES IT.
///
/// WHY A COMPOSITION GATE AND NOT ONLY UNIT TESTS. Every behavioural rule in
/// <see cref="ConnectorDispatchHardeningTests"/> is proven against a hand-constructed dispatcher, which
/// proves the CODE is right and says nothing about what the application wires up. A hardened handler that
/// production never registers protects nothing, and the failure mode is silent: an unregistered or
/// mis-registered named client simply yields HttpClient's permissive defaults — redirects on, cookies on,
/// proxy on, and a 100-second timeout — with no error anywhere.
///
/// THESE ASSERT THE REAL CONTAINER, built from the real registration.
/// </summary>
public sealed class ConnectorDispatchCompositionTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private static (HttpMessageHandler Primary, IReadOnlyList<DelegatingHandler> Additional) Pipeline(
        IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(ConnectorRawEventDispatcher.ClientName);

        var builder = new TestHandlerBuilder { Name = ConnectorRawEventDispatcher.ClientName };
        foreach (var configure in options.HttpMessageHandlerBuilderActions)
            configure(builder);

        return (builder.PrimaryHandler, builder.AdditionalHandlers.ToList());
    }

    private sealed class TestHandlerBuilder : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; }
        public override HttpMessageHandler PrimaryHandler { get; set; } = new HttpClientHandler();
        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];
        public override HttpMessageHandler Build() => PrimaryHandler;
    }

    [Fact]
    public void TheDispatcher_IsResolvable_AndIsTheProductionImplementation()
    {
        using var scope = factory.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<IConnectorRawEventDispatcher>()
            .Should().BeOfType<ConnectorRawEventDispatcher>();
    }

    /// <summary>
    /// SCOPED, LIKE EVERY EXECUTOR THAT WILL CONSUME IT. A singleton dispatcher would be a captive
    /// dependency waiting to happen once a scoped collaborator is added to it.
    /// </summary>
    [Fact]
    public void TheDispatcher_IsScoped_AndTwoScopesDoNotShareOne()
    {
        using var first = factory.Services.CreateScope();
        using var second = factory.Services.CreateScope();

        first.ServiceProvider.GetRequiredService<IConnectorRawEventDispatcher>()
            .Should().NotBeSameAs(second.ServiceProvider.GetRequiredService<IConnectorRawEventDispatcher>());
    }

    /// <summary>
    /// ONE TIMER. The client carries none, so the dispatcher's single linked deadline is the only bound —
    /// and the bound itself did not change, only its owner.
    /// </summary>
    [Fact]
    public void TheIngestClient_CarriesNoTimeoutOfItsOwn()
    {
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();

        clients.CreateClient(ConnectorRawEventDispatcher.ClientName).Timeout
            .Should().Be(Timeout.InfiniteTimeSpan);

        ConnectorRawEventDispatcher.DispatchDeadline.Should().Be(TimeSpan.FromSeconds(15));
    }

    /// <summary>
    /// THE AMBIENT BEHAVIOURS ARE OFF, and redirects matter most: a 307 or 308 REPLAYS a POST body at a new
    /// location, so an internal service answering a redirect could re-send a raw event to a destination the
    /// operator never configured — a second delivery the connector would never learn about.
    /// </summary>
    [Fact]
    public void TheIngestClient_IsComposedDeliberately_WithTheAmbientBehavioursOff()
    {
        var (primary, _) = Pipeline(factory.Services);

        var handler = primary.Should().BeOfType<SocketsHttpHandler>(
            "an unregistered primary handler silently yields HttpClient's permissive defaults").Subject;

        handler.AllowAutoRedirect.Should().BeFalse("a 3xx must never replay a raw-event POST elsewhere");
        handler.UseCookies.Should().BeFalse();
        handler.UseProxy.Should().BeFalse("an ambient proxy is an unvalidated second hop to an internal address");
        handler.AutomaticDecompression.Should().Be(DecompressionMethods.None);

        handler.SslOptions.RemoteCertificateValidationCallback.Should().BeNull(
            "certificate validation stays at platform defaults");
    }

    /// <summary>
    /// NO RETRY OR RESILIENCE HANDLER. One DispatchAsync is exactly one HTTP attempt; a generic retry or
    /// rate policy is Item 12 work and must not arrive by accident through a delegating handler.
    /// </summary>
    [Fact]
    public void TheIngestClient_HasNoRetryOrResilienceHandler()
    {
        var (_, additional) = Pipeline(factory.Services);

        additional.Should().BeEmpty(
            "the ingest destination is internal and unguarded, and nothing may re-send a raw event");
    }

    /// <summary>
    /// THE DESTINATION IS REQUIRED CONFIGURATION AND STAYS FAIL-CLOSED. There is no repository default and
    /// no localhost fallback: a deployment that forgets the address must stop, not quietly publish nowhere.
    /// </summary>
    [Fact]
    public void TheIngestDestination_IsValidatedConfiguration_WithNoFallback()
    {
        var options = factory.Services.GetRequiredService<IOptions<ConnectorIngestOptions>>().Value;

        options.IngestBaseUrl.Should().NotBeNullOrWhiteSpace();
        options.IngestBaseUrl.Should().NotContain("localhost:3001",
            "a tracked default would select an ingest destination for every deployment that forgot one");

        new ConnectorIngestOptionsValidator()
            .Validate(null, new ConnectorIngestOptions { IngestBaseUrl = null })
            .Failed.Should().BeTrue();
    }

    /// <summary>
    /// ITEM 11, O3c — "odoo-ingest" AND ITS TRANSPORT SURVIVE, AND THAT IS DELIBERATE.
    ///
    /// Odoo's own ingest client is no longer reached by ANY modern path: Sync converged in O3c, Backfill in
    /// O3b. Its one remaining production reference is the unreachable legacy <c>RunMockSyncAsync</c>, whose
    /// retirement is O4's — so the registration stays, and this test records WHY rather than asserting an
    /// absence that would be wrong today. The two client names remain distinct, which is what keeps the
    /// legacy path from silently inheriting the generic posture.
    /// </summary>
    [Fact]
    public void OdoosOwnIngestClient_RemainsRegisteredForTheO4OwnedLegacyPathOnly()
    {
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();

        clients.CreateClient(OrqentraApi.Connectors.Odoo.Outbound.OdooIngestClient.Name).Timeout
            .Should().Be(Timeout.InfiniteTimeSpan, "O2b moved that bound onto the dispatch itself");

        OrqentraApi.Connectors.Odoo.Outbound.OdooIngestClient.Name
            .Should().NotBe(ConnectorRawEventDispatcher.ClientName,
                "the legacy client is a separate registration and must not inherit the generic one");
    }
}
