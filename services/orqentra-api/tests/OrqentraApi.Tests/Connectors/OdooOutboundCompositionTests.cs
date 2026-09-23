using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Dispatch;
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
    public void TheOdooClient_DecompressesNothing_SoTheCeilingsCountWhatArrives()
    {
        var (primary, _) = BuildPipeline();

        primary.Should().BeOfType<SocketsHttpHandler>()
            .Which.AutomaticDecompression.Should().Be(DecompressionMethods.None,
                "a ceiling measured against compressed bytes is not a ceiling");
    }

    // ── ITEM 11, O2b — ODOO'S OWN INGEST CLIENT ───────────────────────────────

    [Fact]
    public void TheOdooIngestClient_IsRegistered_WithTheSameAmbientBehavioursOff()
    {
        var (primary, additional) = BuildPipeline(OdooIngestClient.Name);

        var handler = primary.Should().BeOfType<SocketsHttpHandler>(
            "an unregistered name silently yields HttpClient's defaults").Subject;
        handler.AllowAutoRedirect.Should().BeFalse("a 3xx must never replay a raw-event POST elsewhere");
        handler.UseCookies.Should().BeFalse();
        handler.UseProxy.Should().BeFalse();
        handler.AutomaticDecompression.Should().Be(DecompressionMethods.None);

        additional.Should().BeEmpty(
            "the destination guard governs the TENANT's Odoo, not Orqentra's own internal ingest");
    }

    [Fact]
    public void TheOdooIngestClient_CarriesNoTimeoutOfItsOwn()
    {
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();

        // Every dispatch carries ONE linked deadline covering headers AND body; a second timer here would
        // race it to classify the same stall, and under ResponseHeadersRead it would not bound the body.
        clients.CreateClient(OdooIngestClient.Name).Timeout.Should().Be(Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public void TheSharedConnectorIngestClient_NowCarriesTheSameBoundAsOdoos()
    {
        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();

        // ITEM 11, O3a. This assertion used to read 15 seconds, and the reason was sound at the time: Odoo
        // took its own client precisely so that Business Central's bound did not have to move. O3a moved the
        // bound rather than the client — the generic dispatcher now owns ONE linked 15-second deadline of its
        // own, so the client must carry none, exactly as Odoo's does. Business Central's EFFECTIVE bound is
        // unchanged; what changed is which component enforces it.
        clients.CreateClient(ConnectorRawEventDispatcher.ClientName).Timeout
            .Should().Be(Timeout.InfiniteTimeSpan);

        ConnectorRawEventDispatcher.DispatchDeadline.Should().Be(TimeSpan.FromSeconds(15),
            "the bound moved to the dispatcher; it did not disappear");
    }

    [Fact]
    public void TheTransportBounds_AreResolvable_AndAreTheProductionValues()
    {
        using var scope = factory.Services.CreateScope();

        scope.ServiceProvider.GetRequiredService<OdooHttpDeadlines>().Should().Be(OdooHttpDeadlines.Default);
        scope.ServiceProvider.GetRequiredService<OdooResponseLimits>().Should().Be(OdooResponseLimits.Default);
    }

    /// <summary>
    /// ITEM 11, O3c — THE ASSERTION THIS SLICE INVERTS.
    ///
    /// Before O3c this test proved the REACHABLE sync dispatch resolved Odoo's own <c>odoo-ingest</c> client.
    /// That is now exactly what must NOT happen: modern Sync hands the event to the generic dispatcher, which
    /// resolves its own <c>connector-ingest</c> client. The Odoo name survives in the container only for the
    /// O4-owned dead legacy path, which is asserted separately — so this test is kept, and reversed, rather
    /// than deleted. A deleted test would have left "Sync no longer uses odoo-ingest" as a claim in a commit
    /// message instead of a property of the build.
    /// </summary>
    [Fact]
    public async Task TheSyncDispatch_ResolvesTheGenericIngestClient_AndNeverOdoosOwn()
    {
        var names = new NameRecordingClientFactory();

        // ONE RECORD IS REQUIRED NOW, AND THAT IS ITSELF THE POINT. Before O3c the orchestrator resolved an
        // ingest client EAGERLY at the top of RunAsync, so this assertion held even for an empty source. The
        // dispatcher resolves its client inside DispatchAsync instead, so a run that dispatches nothing opens
        // no ingest client at all - a strictly better posture, and one that makes seeding a record the only
        // honest way to observe which client a DISPATCH resolves.
        var source = new StatefulOdooSource();
        source.Put("sale.order", 1, StatefulOdooSource.Utc("2030-01-01 09:00:00"));

        await new OdooModelSyncOrchestrator(
                new InMemoryOdooSyncHistoryRepository(), new FixedDiscovery(null),
                OdooSyncDispatchHarness.Real(names),
                NullLogger<OdooModelSyncOrchestrator>.Instance)
            .RunAsync(Guid.NewGuid(), Guid.NewGuid(), "0f2c0000-0000-4000-8000-00000000000c",
                source, 7, "fixture-key", "db", null, null,
                CancellationToken.None);

        names.Names.Should().Equal([ConnectorRawEventDispatcher.ClientName],
            "modern Sync dispatches through the generic boundary, which owns the destination, the deadline "
            + "and the exact-202 rule");
        names.Names.Should().NotContain(OdooIngestClient.Name,
            "the reachable sync path no longer resolves Odoo's own ingest client; only the O4-owned dead "
            + "legacy RunMockSyncAsync still names it");
    }

    /// <summary>
    /// NO ODOO PATH MAY NAME AN INGEST CLIENT IN A STRING. The dispatch bound is part of the O1 lease
    /// arithmetic, and a call site that types its own name — or reaches the unregistered "ingest" name this
    /// slice removed, whose silent 100-second default the lease used to be sized against — puts that
    /// arithmetic back at the mercy of a literal.
    /// </summary>
    [Fact]
    public void NoOdooSourceFile_ResolvesAnHttpClientByLiteralName()
    {
        var odoo = Path.Combine(RepositoryRoot(), "services/orqentra-api/src/OrqentraApi/Connectors/Odoo");

        var offenders = Directory.EnumerateFiles(odoo, "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadLines(f)
                .Select((line, i) => (File: Path.GetFileName(f), Number: i + 1, Text: line))
                .Where(l => l.Text.Contains("CreateClient(\"")))
            .ToList();

        offenders.Should().BeEmpty(
            "every Odoo client is resolved through a named constant: {0}",
            string.Join(", ", offenders.Select(o => $"{o.File}:{o.Number}")));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the test must be able to locate the repository root");
        return dir!.FullName;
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
    private (HttpMessageHandler Primary, IList<DelegatingHandler> Additional) BuildPipeline(
        string? name = null)
    {
        name ??= OdooOutboundClient.Name;
        using var scope = factory.Services.CreateScope();
        var options = scope.ServiceProvider
            .GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
            .Get(name);

        options.HttpMessageHandlerBuilderActions.Should().NotBeEmpty(
            "an unregistered name silently yields a default client");

        var builder = new CapturingHandlerBuilder(scope.ServiceProvider) { Name = name };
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

    /// <summary>Records which named client each caller asked for, and answers with a client that never dials.</summary>
    private sealed class NameRecordingClientFactory : IHttpClientFactory
    {
        public List<string> Names { get; } = [];

        public HttpClient CreateClient(string name)
        {
            Names.Add(name);
            return new HttpClient(new RefusingHandler());
        }

        private sealed class RefusingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
                => throw new InvalidOperationException("this fixture dispatches nothing");
        }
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
