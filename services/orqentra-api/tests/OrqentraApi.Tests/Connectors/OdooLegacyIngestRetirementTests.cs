using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O4 — THE DEAD ODOO-SPECIFIC INGEST MACHINERY IS GONE, AND ITS ABSENCE IS THE TEST.
///
/// WHAT O4 RETIRED, AND WHY ONLY NOW. Odoo used to dispatch raw events through its own named HTTP client
/// and its own transport method. O3b moved Backfill onto <see cref="IConnectorRawEventDispatcher"/> and
/// O3c moved Sync, after which the ONLY remaining consumer was <c>OdooConnectorService.RunMockSyncAsync</c>
/// — a private method with zero callers anywhere in the repository. O4 deletes that method and everything
/// it alone kept alive: the legacy ingest URL resolver, the <c>odoo-ingest</c> named client and its
/// registration, <c>OdooTransport.SendIngestAsync</c>, and <c>OdooHttpDeadlines.Ingest</c>.
///
/// EVERY TEST HERE CARRIES A POSITIVE CONTROL. An absence proof that inspects the wrong type, an empty
/// container or a renamed file reports everything missing and passes while proving nothing. Each fact
/// below therefore asserts something that MUST still be present in the same place it looked.
///
/// WHAT O4 DELIBERATELY DID NOT TOUCH. Odoo's SOURCE-SIDE transport is untouched: the tenant's own Odoo
/// instance is reached over HTTP, through <see cref="OdooTransport.SendAsync"/> and the
/// <c>OdooOutboundClient</c> whose destination guard, DNS pinning, redirect refusal and deadlines are
/// O2a/O2b work. Nothing here bans HTTP from the Odoo source path, and a test that did would be wrong.
/// </summary>
public sealed class OdooLegacyIngestRetirementTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    /// <summary>
    /// A1 — THE DEAD ISLAND AND THE DEPENDENCIES IT ALONE JUSTIFIED.
    ///
    /// <c>RunMockSyncAsync</c> reached ingest by resolving an HTTP client and reading its own ingest URL
    /// out of configuration. Both dependencies existed for that one dead method, so the retirement is
    /// only complete when the CONSTRUCTOR no longer carries them: a service that holds no HTTP client and
    /// no configuration cannot resolve an ingest address or open a connection, which makes the guarantee
    /// a property of the type rather than of its current flow.
    /// </summary>
    [Fact]
    public void RunMockSyncAsync_IsGone_AndOdooConnectorServiceHoldsNoTransportOrConfiguration()
    {
        var source = CodeOf("OdooConnectorService.cs");

        source.Should().NotContain("RunMockSyncAsync", "the dead mock dispatch island is retired");
        source.Should().NotContain("IngestBaseUrl", "its private ingest URL resolver went with it");
        source.Should().NotContain("Odoo:IngestUrl",
            "this service no longer reads that key; only OdooProtectedDestinations does");

        var parameters = typeof(OdooConnectorService).GetConstructors().Single().GetParameters();
        parameters.Should().NotContain(p => p.ParameterType == typeof(IHttpClientFactory),
            "it cannot open a connection it has no factory for");
        parameters.Should().NotContain(
            p => p.ParameterType == typeof(Microsoft.Extensions.Configuration.IConfiguration),
            "it cannot resolve an ingest address it cannot read");

        // POSITIVE CONTROL: the right type and the right file were inspected, and the live funnel survives.
        source.Should().Contain("SyncNowAsync", "the one live sync funnel is untouched");
        parameters.Should().NotBeEmpty();
    }

    /// <summary>
    /// A2 — THE NAMED CLIENT AND ITS REGISTRATION.
    ///
    /// A named client that nothing resolves is the silent-default hazard O3a recorded: the name simply
    /// yields <see cref="HttpClient"/>'s permissive defaults with no error anywhere. So the registration
    /// did not outlive its last caller.
    /// </summary>
    [Fact]
    public void OdooIngestClient_AndItsNamedRegistration_AreGone()
    {
        typeof(OdooTransport).Assembly
            .GetType("OrqentraApi.Connectors.Odoo.Outbound.OdooIngestClient", throwOnError: false)
            .Should().BeNull("the type that carried the odoo-ingest name is retired");

        CodeOf("Outbound/OdooOutboundRegistration.cs").Should().NotContain("odoo-ingest",
            "the registration went with the type");

        var clients = factory.Services.GetRequiredService<IHttpClientFactory>();
        clients.CreateClient("odoo-ingest").Timeout.Should().NotBe(Timeout.InfiniteTimeSpan,
            "an unregistered name yields HttpClient's default, not the retired O2b posture");

        // POSITIVE CONTROLS: both surviving clients are still deliberately registered in this same graph.
        clients.CreateClient(ConnectorRawEventDispatcher.ClientName).Timeout
            .Should().Be(Timeout.InfiniteTimeSpan, "the generic dispatcher owns the only dispatch deadline");
        CodeOf("Outbound/OdooOutboundRegistration.cs").Should().Contain("OdooOutboundClient.Name",
            "source-side Odoo transport is untouched by O4");
    }

    /// <summary>
    /// A3 — THE INGEST DEADLINE MEMBER.
    ///
    /// Since O3c the only deadline a claim's lifetime depends on is
    /// <see cref="ConnectorRawEventDispatcher.DispatchDeadline"/>. Keeping an Odoo <c>Ingest</c> member
    /// alive beside it would leave two constants that read 15 seconds and mean different things — exactly
    /// the coincidence that let an earlier lease probe pass undetected.
    /// </summary>
    [Fact]
    public void OdooHttpDeadlines_NoLongerDeclaresAnIngestMember()
    {
        var names = typeof(OdooHttpDeadlines)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToList();

        names.Should().NotContain("Ingest", "no Odoo deadline bounds a dispatch any more");

        // POSITIVE CONTROL: every SOURCE-SIDE deadline survives, so this is a removal and not a gutting.
        names.Should().Contain(["Auth", "Metadata", "DataPage", "DiscoveryOperation"]);
        var defaults = OdooHttpDeadlines.Default;
        defaults.Auth.Should().Be(TimeSpan.FromSeconds(15));
        defaults.Metadata.Should().Be(TimeSpan.FromSeconds(30));
        defaults.DataPage.Should().Be(TimeSpan.FromSeconds(60));
        defaults.DiscoveryOperation.Should().Be(TimeSpan.FromMinutes(5));
    }

    /// <summary>
    /// A4 — THE TRANSPORT METHOD, AND THE ONE BESIDE IT THAT MUST SURVIVE.
    ///
    /// Only the ingest variant was dead. <see cref="OdooTransport.SendAsync"/> is how every Odoo API
    /// client actually reaches the tenant's instance, so deleting <c>OdooTransport</c> itself would have
    /// broken the connector. This is the difference between retiring a dead path and removing transport.
    /// </summary>
    [Fact]
    public void SendIngestAsync_IsGone_WhileTheSourceSideExchangeSurvives()
    {
        var methods = typeof(OdooTransport)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(m => m.Name)
            .ToList();

        methods.Should().NotContain("SendIngestAsync", "its only caller was the dead mock island");

        // POSITIVE CONTROL: the source-side exchange survives and a real API client still uses it.
        methods.Should().Contain("SendAsync");
        CodeOf("OdooApiClient/OdooXmlRpcClient.cs").Should().Contain("OdooTransport.SendAsync",
            "a live source API client still reaches Odoo through the surviving exchange");
    }

    /// <summary>
    /// Production source for a file under <c>Connectors/Odoo</c>, with full-line comments stripped: a
    /// comment confers no capability, and these assertions are about code.
    /// </summary>
    private static string CodeOf(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the test must be able to find the production tree");
        var path = Path.Combine(
            dir!.FullName, "src", "OrqentraApi", "Connectors", "Odoo",
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        File.Exists(path).Should().BeTrue($"{relativePath} must exist at {path}");

        return string.Join('\n', File.ReadAllLines(path)
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
    }
}
