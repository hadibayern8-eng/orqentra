using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// AC-0 — <c>GET /v1/connector-types</c>: the registration catalog. Authorization, the exact production entries, the
/// truthful per-adapter metadata, the safe shape, the round trip (every catalog entry registers through the real
/// <c>POST /v1/connectors</c>), and zero side effects.
/// </summary>
public sealed class ConnectorTypeCatalogTests(ApiWebApplicationFactory factory) : IClassFixture<ApiWebApplicationFactory>
{
    private const string Route = "/v1/connector-types";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task<List<ConnectorTypeResponse>> CatalogAsync(HttpClient? client = null)
    {
        var response = await (client ?? factory.CreateClientForOrg()).GetAsync(Route);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Deserialize<List<ConnectorTypeResponse>>(Json)!;
    }

    // ── Authorization ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Anonymous_IsUnauthorized()
        => (await factory.CreateClient().GetAsync(Route)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

    [Theory]
    [InlineData("manager")]
    [InlineData("executive")]
    [InlineData("analyst")]
    [InlineData("employee")]
    public async Task NonManageRoles_AreForbidden(string role)
        => (await factory.CreateClientForOrg(role: role).GetAsync(Route)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

    [Fact]
    public async Task ConnectorManage_IsServed()
        => (await factory.CreateClientForOrg(role: "admin").GetAsync(Route)).StatusCode.Should().Be(HttpStatusCode.OK);

    // ── The production entries ────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheCatalog_IsExactlyTheTwoRegisteredAdapters_InOrdinalOrder()
    {
        var catalog = await CatalogAsync();
        catalog.Select(c => c.SourceSystem).Should().Equal("dynamics365_business_central", "odoo");
        catalog.Should().OnlyContain(c => !string.IsNullOrWhiteSpace(c.DisplayName) && c.ConnectorType == "erp");
        (await CatalogAsync()).Select(c => c.SourceSystem).Should().Equal(catalog.Select(c => c.SourceSystem), "stable across calls");
    }

    [Fact]
    public async Task Odoo_IsDescribedTruthfully()
    {
        var odoo = (await CatalogAsync()).Single(c => c.SourceSystem == "odoo");

        odoo.DisplayName.Should().Be("Odoo");
        odoo.AuthMethods.Should().Equal("api_key");
        odoo.TransportModes.Should().Equal("polling");
        odoo.Capabilities.Should().Equal("backfill", "discovery", "incremental_sync", "polling", "sync", "test_connection");
        odoo.DefaultPollingIntervalSec.Should().Be(300);
        odoo.DeclarableEventTypes.Select(d => d.EventType)
            .Should().BeEquivalentTo(OdooEventTypes.All.Select(t => t.EventType)).And.BeInAscendingOrder(StringComparer.Ordinal);
        odoo.RequiredEventTypes.Should().BeEmpty("Odoo imposes no minimum");
        odoo.RegistrationDefaults.BackfillSupported.Should().BeTrue();
        odoo.RegistrationDefaults.IncrementalSyncSupported.Should().BeTrue();
        odoo.RegistrationDefaults.Version.Should().Be("17.0");
    }

    [Fact]
    public async Task OdooInitialDeclaration_IsExactlyWhatItsFirstExecutionCanEmit()
    {
        var odoo = (await CatalogAsync()).Single(c => c.SourceSystem == "odoo");

        // The first normal sync of a new connector freezes the no-snapshot fallback plan; H1 requires its producible set.
        var firstPlan = OdooSyncPlan.FromSnapshot(null);
        var producible = OdooProducibleEventTypes.ForFrozenPlan(firstPlan.TargetModels).Producible;
        producible.IsDetermined.Should().BeTrue();

        odoo.InitialEventTypeDefinitions.Select(d => d.EventType)
            .Should().BeEquivalentTo(producible.EventTypes!, "never under-declared, and nothing the first plan cannot emit");
        odoo.InitialEventTypeDefinitions.Should().NotBeEmpty();
        odoo.InitialEventTypeDefinitions.Should().OnlyContain(d => OdooEventTypes.All.Any(t => t.EventType == d.EventType
            && t.DefaultCategory == d.DefaultCategory && t.DefaultSubcategory == d.DefaultSubcategory && t.DefaultSeverity == d.DefaultSeverity),
            "every entry carries the server catalog's own defaults");
    }

    [Fact]
    public async Task BusinessCentral_IsDescribedTruthfully_WithNoBackfillAndNoScheduledPolling()
    {
        var bc = (await CatalogAsync()).Single(c => c.SourceSystem == "dynamics365_business_central");

        bc.DisplayName.Should().Be("Microsoft Dynamics 365 Business Central");
        bc.AuthMethods.Should().Equal("oauth2");
        bc.TransportModes.Should().Equal(new[] { "polling" }, "pull transport metadata");
        bc.Capabilities.Should().Equal("discovery", "incremental_sync", "sync", "test_connection");
        bc.Capabilities.Should().NotContain("backfill").And.NotContain("polling", "transport is not executable Polling");
        bc.RequiredEventTypes.Should().BeEquivalentTo(BusinessCentralEventTypes.Required).And.BeInAscendingOrder(StringComparer.Ordinal);
        bc.InitialEventTypeDefinitions.Select(d => d.EventType).Should().BeEquivalentTo(BusinessCentralEventTypes.Required);
        bc.DeclarableEventTypes.Select(d => d.EventType).Should().BeEquivalentTo(BusinessCentralEventTypes.Declarable.Select(t => t.EventType));
        bc.RegistrationDefaults.BackfillSupported.Should().BeFalse();
        bc.RegistrationDefaults.IncrementalSyncSupported.Should().BeTrue();
        bc.DefaultPollingIntervalSec.Should().Be(300);
    }

    // ── Safe shape ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheResponse_CarriesNoInstanceTenantCredentialConfigurationSchedulerOrFenceData()
    {
        var raw = await (await factory.CreateClientForOrg().GetAsync(Route)).Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        var names = new HashSet<string>(StringComparer.Ordinal);
        Collect(doc.RootElement.GetProperty("data"), names);

        names.Should().NotContain(n =>
            n.Contains("connector_id") || n.Contains("organization") || n.Contains("credential") || n.Contains("secret")
            || n.Contains("configuration") || n.Contains("vault") || n.Contains("health") || n.Contains("discovery_snapshot")
            || n.Contains("fence") || n.Contains("scheduler") || n.Contains("password") || n.Contains("token") || n.Contains("enabled"));
        // The standard envelope's meta carries the caller's organization on every response; the catalog DATA never does.
        var data = doc.RootElement.GetProperty("data").GetRawText();
        data.Should().NotContain(ApiWebApplicationFactory.DefaultOrgId);
        data.Should().NotContain("vault:");
    }

    private static void Collect(JsonElement e, HashSet<string> names)
    {
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject()) { names.Add(p.Name); Collect(p.Value, names); }
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var i in e.EnumerateArray()) Collect(i, names);
    }

    // ── Round trip: the catalog builds registrations the unchanged POST accepts ───────────────

    [Fact]
    public async Task EveryCatalogEntry_RegistersThroughTheRealPost()
    {
        var client = factory.CreateClientForOrg();
        foreach (var entry in await CatalogAsync(client))
        {
            var body = new RegisterConnectorRequest
            {
                ConnectorType = entry.ConnectorType,
                SourceSystem = entry.SourceSystem,
                AuthMethod = entry.AuthMethods[0],
                TransportMode = entry.TransportModes[0],
                PollingIntervalSec = entry.DefaultPollingIntervalSec,
                EventTypeDefinitions = [.. entry.InitialEventTypeDefinitions],
                UesMapping = entry.RegistrationDefaults.UesMapping,
                RetryPolicy = entry.RegistrationDefaults.RetryPolicy,
                RateLimitPolicy = entry.RegistrationDefaults.RateLimitPolicy,
                Version = entry.RegistrationDefaults.Version,
                BackfillSupported = entry.RegistrationDefaults.BackfillSupported,
                IncrementalSyncSupported = entry.RegistrationDefaults.IncrementalSyncSupported,
            };
            var response = await client.PostAsJsonAsync("/v1/connectors", body);
            response.StatusCode.Should().Be(HttpStatusCode.Created, entry.SourceSystem);
        }
    }

    // ── No side effects, no Vault / source contact ────────────────────────────────────────

    [Fact]
    public async Task Get_MutatesNothing_AndContactsNoVaultOrSource()
    {
        var secrets = new TripwireSecretStore();
        var odoo = new TripwireOdooClients();
        var http = new TripwireHttp();
        using var host = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(secrets);
                services.RemoveAll<IOdooApiClientFactory>();
                services.AddSingleton<IOdooApiClientFactory>(odoo);
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(http);
            },
        };
        var repo = (InMemoryConnectorRepository)host.Services.GetRequiredService<IConnectorRepository>();
        var before = repo.Count;

        var response = await host.CreateClientForOrg().GetAsync(Route);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        repo.Count.Should().Be(before, "no connector is created or removed");
        secrets.Calls.Should().Be(0, "no Vault access");
        odoo.Calls.Should().Be(0, "no Odoo access");
        http.Calls.Should().Be(0, "no outbound HTTP (Business Central, IAM, ingest) at all");
    }

    private sealed class TripwireSecretStore : ISecretStore
    {
        public int Calls;
        private Exception Hit() { Interlocked.Increment(ref Calls); return new InvalidOperationException("catalog touched Vault"); }
        public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default) => throw Hit();
        public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default) => throw Hit();
        public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default) => throw Hit();
        public Task ApplySecretChangesAsync(CredentialReference r, IReadOnlyList<SecretFieldChange> c, CancellationToken ct = default) => throw Hit();
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference r, CancellationToken ct = default) => throw Hit();
    }

    private sealed class TripwireOdooClients : IOdooApiClientFactory
    {
        public int Calls;
        public IOdooApiClient Create(string baseUrl, string apiMode) { Interlocked.Increment(ref Calls); throw new InvalidOperationException("catalog touched Odoo"); }
    }

    private sealed class TripwireHttp : IHttpClientFactory
    {
        public int Calls;
        public HttpClient CreateClient(string name) { Interlocked.Increment(ref Calls); throw new InvalidOperationException("catalog made an outbound call"); }
    }
}
