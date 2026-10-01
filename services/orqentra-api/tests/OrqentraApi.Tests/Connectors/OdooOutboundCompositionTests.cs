using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors.Framework;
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

    // ── ITEM 11, O4 — ODOO'S OWN INGEST CLIENT IS GONE ───────────────────────────────

    /// <summary>
    /// ITEM 11, O4 — THE <c>odoo-ingest</c> REGISTRATION IS RETIRED, NOT MERELY UNUSED.
    ///
    /// O2b gave Odoo its own internal ingest client because Odoo owned a per-dispatch deadline and Business
    /// Central depended on the shared client's timeout. O3b and O3c moved Backfill and Sync onto the generic
    /// dispatcher, leaving the dead <c>RunMockSyncAsync</c> as its only consumer — and O4 deleted that. A
    /// registered client nothing resolves is the silent-default hazard O3a warned about, so the registration
    /// went with it.
    ///
    /// AN ABSENCE IS ONLY MEANINGFUL BESIDE A PRESENCE. The positive controls below prove this test reads a
    /// REAL, fully composed container: an empty one would report every name unregistered and pass.
    /// </summary>
    [Fact]
    public void TheOdooIngestClient_IsNoLongerRegistered_WhileTheDeliberateClientsRemain()
    {
        // Queried directly: BuildPipeline deliberately ASSERTS the name is registered, so it is the wrong
        // instrument for an absence. The registration is what was deleted, so that is what is inspected.
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>()
                .Get("odoo-ingest").HttpMessageHandlerBuilderActions
                .Should().BeEmpty("the odoo-ingest client is no longer composed by any registration");
        }

        // POSITIVE CONTROL 1 — source-side Odoo transport is untouched by O4.
        var (odooPrimary, odooAdditional) = BuildPipeline(OdooOutboundClient.Name);
        odooPrimary.Should().BeOfType<SocketsHttpHandler>();
        odooAdditional.Should().NotBeEmpty("the destination guard handler is still attached");

        // POSITIVE CONTROL 2 — the generic client dispatch actually resolves is still composed.
        var (genericPrimary, _) = BuildPipeline(ConnectorRawEventDispatcher.ClientName);
        genericPrimary.Should().BeOfType<SocketsHttpHandler>();
        factory.Services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(ConnectorRawEventDispatcher.ClientName).Timeout
            .Should().Be(Timeout.InfiniteTimeSpan, "the dispatcher owns the only dispatch deadline");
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
    /// resolves its own <c>connector-ingest</c> client.
    ///
    /// BETWEEN O3c AND O4 the Odoo name still survived in the container, for the then-dead legacy path only.
    /// O4 retired that path and its registration, so the name is now ABSENT altogether and exactly two clients
    /// remain deliberately composed: <c>OdooOutboundClient</c> for source-side Odoo transport, and
    /// <c>connector-ingest</c> for generic event dispatch. This test is kept and reversed rather than deleted:
    /// a deleted test would have left "Sync no longer uses odoo-ingest" as a claim in a commit message instead
    /// of a property of the build.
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
                source, 7, "fixture-key", "db", null, null, ConnectorRequestProvenance.System, TestEventTypeFences.One,
                CancellationToken.None);

        names.Names.Should().Equal([ConnectorRawEventDispatcher.ClientName],
            "modern Sync dispatches through the generic boundary, which owns the destination, the deadline "
            + "and the exact-202 rule");
        names.Names.Should().NotContain("odoo-ingest",
            "O4 retired that client entirely; the literal is asserted because the constant is gone");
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

    /// <summary>
    /// ITEM 11, O4 — <c>Odoo:IngestUrl</c> HAS EXACTLY ONE PRODUCTION READER, AND IT IS THE SECURITY ONE.
    ///
    /// The key used to do two jobs: it named the legacy dispatch destination AND seeded the protected set.
    /// O4 deleted the dispatch resolver and kept the seed, so this scan pins BOTH halves at once. Restoring
    /// the dead resolver makes the count two; deleting the live reader makes it zero. Comments are stripped
    /// first, because prose confers no capability and this is about code.
    /// </summary>
    [Fact]
    public void OdooIngestUrl_HasExactlyOneProductionReader_AndItIsTheProtectedDestinationSet()
    {
        // The literal a reader must spell to reach the key at all, quotes included.
        const string keyLiteral = @"""Odoo:IngestUrl""";

        var readers = Directory
            .EnumerateFiles(ProductionOdooDirectory(), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllLines(f)
                .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal))
                .Any(l => l.Contains(keyLiteral, StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        readers.Should().Equal(["OdooProtectedDestinations.cs"],
            "the legacy dispatch resolver is retired, but the O2a protected-destination seed MUST survive: "
            + "removing it would shrink the protected set for any deployment still setting the key");
    }

    /// <summary>
    /// ITEM 11, O4 — BOTH INGEST DESTINATIONS STAY PROTECTED, AND THEY ARE NOT THE SAME DESTINATION.
    ///
    /// <c>Connectors:IngestBaseUrl</c> is the authoritative reachable ingest endpoint after O3; it is
    /// required and <c>ValidateOnStart</c>-enforced, so it always has a value at runtime.
    /// <c>Odoo:IngestUrl</c> no longer drives any dispatch, but its host token can DIFFER from the generic
    /// one — in the shipped configuration one is a name and the other an address — so dropping it would be
    /// a strict reduction of the protected set, not a cleanup. Both are asserted with DISTINCT hosts so the
    /// proof cannot pass by the two values aliasing each other.
    /// </summary>
    [Fact]
    public void OdooIngestUrl_IsStillConfigured_BecauseItIsNowASecurityOnlyProtectedDestinationInput()
    {
        const string legacyHost  = "legacy-ingest.o4.invalid";
        const string genericHost = "generic-ingest.o4.invalid";
        const string vaultHost   = "vault.o4.invalid";

        var protectedDestinations = OdooProtectedDestinations.FromEndpoints(
        [
            $"http://{legacyHost}:3001",
            $"http://{genericHost}:3001",
            $"https://{vaultHost}:8200",
        ]);

        protectedDestinations.Contains(legacyHost, []).Should().BeTrue(
            "Odoo:IngestUrl remains a protected-destination seed even though it drives no dispatch");
        protectedDestinations.Contains(genericHost, []).Should().BeTrue(
            "Connectors:IngestBaseUrl is the authoritative endpoint and is protected independently");
        legacyHost.Should().NotBe(genericHost,
            "distinct hosts, so neither assertion can pass because the two values alias one destination");

        // POSITIVE CONTROL: another known dependency class is processed by the same real instance.
        protectedDestinations.Contains(vaultHost, []).Should().BeTrue();

        // And the SHIPPED configuration still carries the legacy key, which is what keeps the seed real.
        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        configuration["Odoo:IngestUrl"].Should().NotBeNullOrWhiteSpace(
            "O4 keeps the configured value deliberately: it is now a security input only");
        factory.Services.GetRequiredService<OdooProtectedDestinations>()
            .Contains(new Uri(configuration["Odoo:IngestUrl"]!).Host, [])
            .Should().BeTrue("and the configured host actually reaches the composed protected set");

        // EACH TRACKED FILE, NOT JUST THE COMPOSED VIEW. A probe deleted the key from appsettings.json and
        // this test stayed green, because the test host runs Development and appsettings.Development.json
        // still supplied it — masking a deletion from the file a PRODUCTION deployment actually reads. So
        // both shipped files are asserted on disk, independently.
        foreach (var settingsFile in new[] { "appsettings.json", "appsettings.Development.json" })
        {
            var path = Path.Combine(ProductionApiDirectory(), settingsFile);
            File.Exists(path).Should().BeTrue($"{settingsFile} must exist at {path}");

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            document.RootElement.TryGetProperty("Odoo", out var odoo)
                .Should().BeTrue($"{settingsFile} must still carry an Odoo section");
            odoo.TryGetProperty("IngestUrl", out var ingestUrl)
                .Should().BeTrue(
                    $"{settingsFile} must still carry Odoo:IngestUrl — it drives no dispatch after O4, but "
                    + "its host seeds the protected-destination set and deleting it shrinks that set");
            ingestUrl.GetString().Should().NotBeNullOrWhiteSpace();
        }
    }

    /// <summary>The production <c>src/OrqentraApi</c> directory, where the shipped appsettings live.</summary>
    private static string ProductionApiDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the test must be able to find the production tree");
        return Path.Combine(dir!.FullName, "src", "OrqentraApi");
    }

    /// <summary>The production <c>Connectors/Odoo</c> tree, located from the test output directory.</summary>
    private static string ProductionOdooDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the test must be able to find the production tree");
        var path = Path.Combine(dir!.FullName, "src", "OrqentraApi", "Connectors", "Odoo");
        Directory.Exists(path).Should().BeTrue();
        return path;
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
