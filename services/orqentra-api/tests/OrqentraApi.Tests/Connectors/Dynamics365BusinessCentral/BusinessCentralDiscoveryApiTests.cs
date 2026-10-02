using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryFixtures;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S4 — Discovery over HTTP, through the PRODUCTION controllers, the production Business
/// Central adapter, the production operational orchestrator, the production eligibility gate, the
/// production executor and the production read provider.
///
/// ONLY THE EDGES ARE DOUBLED, AND EVERY DOUBLE IS INSTALLED THROUGH <c>TestOverrides</c> AND ASSERTED BY
/// REFERENCE: Microsoft (the HTTP client factory, beneath the real guard), Vault, the configuration store,
/// the discovery snapshot store, and a health writer that must never be called.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralDiscoveryApiTests
{
    private const string OrgA = "0bcb0000-0000-4000-8000-0000000000a1";
    private const string OrgB = "0bcb0000-0000-4000-8000-0000000000b2";

    private sealed class Host : IDisposable
    {
        public required ApiWebApplicationFactory Factory { get; init; }
        public required RecordingHttpHandler Http { get; init; }
        public required DiscoveryCountingSecretStore Secrets { get; init; }
        public required InMemorySecretStore Vault { get; init; }
        public required StubConfigurationRepository Configuration { get; init; }
        public required RecordingDiscoverySnapshotRepository Snapshots { get; init; }
        public required DiscoveryHealthSentinel Health { get; init; }
        public required InMemoryConnectorRepository Connectors { get; init; }

        public int TokenRequests => Http.Requests.Count(r => r.Method == HttpMethod.Post);
        public int BusinessCentralGets => Http.Requests.Count(r => r.Method == HttpMethod.Get);

        public void Dispose() => Factory.Dispose();
    }

    private static Host StartHost()
    {
        var http = new RecordingHttpHandler();
        var clientFactory = new BusinessCentralClientFactory(http);
        var vault = new InMemorySecretStore();
        var secrets = new DiscoveryCountingSecretStore(vault);
        var configuration = new StubConfigurationRepository();
        var snapshots = new RecordingDiscoverySnapshotRepository();
        var health = new DiscoveryHealthSentinel();

        var factory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(clientFactory);
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(secrets);
                services.RemoveAll<IConnectorConfigurationRepository>();
                services.AddSingleton<IConnectorConfigurationRepository>(configuration);
                services.RemoveAll<IConnectorDiscoverySnapshotRepository>();
                services.AddSingleton<IConnectorDiscoverySnapshotRepository>(snapshots);
                services.RemoveAll<IConnectorHealthWriter>();
                services.AddSingleton<IConnectorHealthWriter>(health);
            },
        };

        // EVERY LOAD-BEARING REPLACEMENT IS THE ONE THIS HOST RESOLVES, or the test would prove nothing.
        factory.Services.GetRequiredService<IHttpClientFactory>().Should().BeSameAs(clientFactory);
        factory.Services.GetRequiredService<ISecretStore>().Should().BeSameAs(secrets);
        factory.Services.GetRequiredService<IConnectorConfigurationRepository>().Should().BeSameAs(configuration);
        factory.Services.GetRequiredService<IConnectorDiscoverySnapshotRepository>().Should().BeSameAs(snapshots);
        factory.Services.GetRequiredService<IConnectorHealthWriter>().Should().BeSameAs(health);

        // The PRODUCTION Business Central composition is still in place underneath the doubles.
        using (var scope = factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<OrqentraApi.Connectors.Framework.IConnectorAdapterResolver>()
                .Resolve(BusinessCentralSourceIdentity.SourceSystem)
                .Should().BeOfType<BusinessCentralConnectorAdapter>();
            scope.ServiceProvider.GetRequiredService<OrqentraApi.Connectors.Framework.Execution.IConnectorOperationExecutor<
                    BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest,
                    OrqentraApi.Connectors.Framework.ConnectorDiscoveryOutcome>>()
                .Should().BeOfType<BusinessCentralDiscoveryExecutor>();
        }

        var connectors = (InMemoryConnectorRepository)factory.Services.GetRequiredService<IConnectorRepository>();
        configuration.Connectors = connectors;

        return new Host
        {
            Factory = factory, Http = http, Secrets = secrets, Vault = vault, Configuration = configuration,
            Snapshots = snapshots, Health = health, Connectors = connectors,
        };
    }

    private static async Task<Guid> SeedConnectorAsync(
        Host host, string organizationId, long revision = 1, long? verified = 1)
    {
        var connectorId = Guid.NewGuid();
        await host.Connectors.CreateAsync(BusinessCentralTestData.Record(organizationId, connectorId));

        host.Configuration.Rows.Add(new StubConfigurationRepository.Row
        {
            ConnectorId = connectorId,
            OrganizationId = organizationId,
            SourceSystem = BusinessCentralSourceIdentity.SourceSystem,
            CredentialRef = BusinessCentralTestData.CanonicalReference(organizationId, connectorId),
            Revision = revision,
            SchemaVersion = BusinessCentralConfigurationProvider.CurrentSchemaVersion,
            VerifiedRevision = verified,
            Document = BusinessCentralTestData.StoredDocument(),
        });

        await host.Vault.StoreSecretAsync(
            CredentialReference.Create("development", Guid.Parse(organizationId), connectorId),
            BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret);

        return connectorId;
    }

    private static void ScriptDiscovery(Host host, HttpStatusCode ledgerStatus = HttpStatusCode.OK)
        => host.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                    .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                    .Respond(HttpStatusCode.OK, OneRowBody())
                    .Respond(ledgerStatus, ledgerStatus == HttpStatusCode.OK ? EmptyCollectionBody() : ErrorBody());

    private static async Task<JsonElement> DataOf(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("data").Clone();
    }

    private static async Task<string?> FirstErrorCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
    }

    // ── POST then GET: the whole S4 surface ───────────────────────────────────

    [Fact]
    public async Task PostDiscovery_Succeeds_OnTheFrozenWireShape_AndGetReturnsTheProjectedSnapshot()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        ScriptDiscovery(host, HttpStatusCode.Forbidden);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var post = await client.PostAsync($"/v1/connectors/{id}/discovery", null);

        post.StatusCode.Should().Be(HttpStatusCode.OK);
        var executed = await DataOf(post);
        executed.GetProperty("source_system").GetString().Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        executed.GetProperty("operation").GetString().Should().Be("discovery");
        executed.GetProperty("status").GetString().Should().Be("succeeded");
        executed.GetProperty("entities_discovered").GetInt32().Should().Be(2);
        executed.GetProperty("entities_recommended_for_sync").GetInt32().Should().Be(1);
        executed.GetProperty("source_version").ValueKind.Should().Be(JsonValueKind.Null);
        executed.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().Equal(
            $"itemLedgerEntries: {BusinessCentralSourceMessages.EntityAccessDenied}");

        var postEntities = executed.GetProperty("entities").EnumerateArray().ToList();
        postEntities.Should().HaveCount(2);
        foreach (var entity in postEntities)
        {
            entity.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
                ["name", "available", "accessible", "recommended_for_sync", "group", "field_count"],
                "the POST entity wire shape is frozen; access_error is not added to it");
        }

        postEntities[0].GetProperty("name").GetString().Should().Be("salesOrders");
        postEntities[0].GetProperty("field_count").GetInt32().Should().Be(1);
        postEntities[1].GetProperty("name").GetString().Should().Be("itemLedgerEntries");
        postEntities[1].GetProperty("accessible").GetBoolean().Should().BeFalse();
        postEntities[1].GetProperty("field_count").GetInt32().Should().Be(0);

        var get = await client.GetAsync($"/v1/connectors/{id}/discovery");

        get.StatusCode.Should().Be(HttpStatusCode.OK);
        var read = await DataOf(get);
        read.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["connector_id", "organization_id", "status", "error", "discovered_at", "entities"],
            "the read contract has no configuration_revision, source_version or Business Central field");
        read.GetProperty("connector_id").GetGuid().Should().Be(id);
        read.GetProperty("organization_id").GetString().Should().Be(OrgA);
        read.GetProperty("status").GetString().Should().Be("success");
        read.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);

        var readEntities = read.GetProperty("entities").EnumerateArray().ToList();
        readEntities[1].GetProperty("access_error").GetString().Should().Be(BusinessCentralSourceMessages.EntityAccessDenied);
        readEntities[0].GetProperty("access_error").ValueKind.Should().Be(JsonValueKind.Null);

        host.Secrets.Reads.Should().Be(1);
        host.TokenRequests.Should().Be(1);
        host.BusinessCentralGets.Should().Be(3);
        host.Snapshots.Appends.Should().ContainSingle().Which.ConfigurationRevision.Should().Be(1);
        host.Health.Calls.Should().Be(0, "discovery writes no connector health");

        var raw = await get.Content.ReadAsStringAsync() + await post.Content.ReadAsStringAsync();
        foreach (var canary in Canaries) raw.Should().NotContain(canary);
        raw.Should().NotContain(ReturnedRowId.ToString("D")).And.NotContain(AccessToken).And.NotContain(ClientSecret);
    }

    [Fact]
    public async Task GetBeforeAnySuccessfulDiscovery_Is404NotFound_WithTheGenericMessage()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var get = await client.GetAsync($"/v1/connectors/{id}/discovery");

        get.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await FirstErrorCodeAsync(get)).Should().Be("NOT_FOUND");
        (await get.Content.ReadAsStringAsync()).Should().Contain("No discovery snapshot found for this connector.");
        host.Snapshots.Reads.Should().Equal((OrgA, id));
    }

    [Fact]
    public async Task ASecondSuccessfulDiscovery_AppendsASecondRow_AndGetReturnsTheLatest()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var client = host.Factory.CreateClientForOrg(OrgA);

        ScriptDiscovery(host, HttpStatusCode.Forbidden);
        (await client.PostAsync($"/v1/connectors/{id}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await Task.Delay(5);
        ScriptDiscovery(host, HttpStatusCode.OK);
        (await client.PostAsync($"/v1/connectors/{id}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        host.Snapshots.Appends.Should().HaveCount(2);
        host.Secrets.Reads.Should().Be(2);
        host.TokenRequests.Should().Be(2);

        var read = await DataOf(await client.GetAsync($"/v1/connectors/{id}/discovery"));
        read.GetProperty("entities").EnumerateArray()
            .Should().OnlyContain(e => e.GetProperty("accessible").GetBoolean(), "the latest snapshot wins");
    }

    // ── Cross-tenant: 404 before a credential, a packet or a snapshot lookup ──

    [Fact]
    public async Task AnotherTenant_Gets404OnPostAndGet_BeforeVaultMicrosoftOrTheSnapshotStore()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        ScriptDiscovery(host);
        var intruder = host.Factory.CreateClientForOrg(OrgB);

        var post = await intruder.PostAsync($"/v1/connectors/{id}/discovery", null);
        var get = await intruder.GetAsync($"/v1/connectors/{id}/discovery");

        post.StatusCode.Should().Be(HttpStatusCode.NotFound);
        get.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await FirstErrorCodeAsync(get)).Should().Be("NOT_FOUND");

        host.Secrets.Reads.Should().Be(0);
        host.Http.CallCount.Should().Be(0);
        host.Snapshots.Appends.Should().BeEmpty();
        host.Snapshots.Reads.Should().BeEmpty("the cross-tenant GET is refused before the provider is reached");
        host.Health.Calls.Should().Be(0);
    }

    [Fact]
    public async Task TwoBusinessCentralConnectorsInOneOrganization_EachReadOnlyTheirOwnSnapshot()
    {
        using var host = StartHost();
        var first = await SeedConnectorAsync(host, OrgA);
        var second = await SeedConnectorAsync(host, OrgA);
        var client = host.Factory.CreateClientForOrg(OrgA);

        ScriptDiscovery(host, HttpStatusCode.Forbidden);
        (await client.PostAsync($"/v1/connectors/{first}/discovery", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.GetAsync($"/v1/connectors/{first}/discovery")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"/v1/connectors/{second}/discovery")).StatusCode.Should().Be(HttpStatusCode.NotFound,
            "the second instance never discovered, and the first instance's snapshot is not its own");
    }

    // ── Refused, failed and infrastructure paths ──────────────────────────────

    [Fact]
    public async Task AnUnverifiedConnector_IsAFailedDiscovery_WithNoVaultMicrosoftOrSnapshot()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA, revision: 1, verified: null);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var post = await client.PostAsync($"/v1/connectors/{id}/discovery", null);

        post.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(post);
        data.GetProperty("status").GetString().Should().Be("failed");
        data.GetProperty("entities").GetArrayLength().Should().Be(0);

        host.Secrets.Reads.Should().Be(0);
        host.Http.CallCount.Should().Be(0);
        host.Snapshots.Appends.Should().BeEmpty();
        host.Health.Calls.Should().Be(0);
    }

    [Fact]
    public async Task AGlobalSourceFailure_IsAFailedDiscovery_AndGetStill404s()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        host.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                 .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                 .Respond(HttpStatusCode.ServiceUnavailable, ErrorBody());
        var client = host.Factory.CreateClientForOrg(OrgA);

        var post = await client.PostAsync($"/v1/connectors/{id}/discovery", null);

        var data = await DataOf(post);
        data.GetProperty("status").GetString().Should().Be("failed");
        data.GetProperty("message").GetString().Should().Be(BusinessCentralSourceMessages.BusinessCentralUnavailable);
        host.BusinessCentralGets.Should().Be(2, "the second entity is never probed");
        host.Snapshots.Appends.Should().BeEmpty();
        host.Health.Calls.Should().Be(0);

        (await client.GetAsync($"/v1/connectors/{id}/discovery")).StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a failed discovery persists nothing to read");
    }

    /// <summary>
    /// A database failure after the source answered is INFRASTRUCTURE: the Npgsql exception the real store
    /// throws reaches the global filter's default arm as a fixed 500, never a discovery outcome, a source
    /// failure or a health write.
    /// </summary>
    [Fact]
    public async Task ASnapshotStoreFailure_Is500InternalError_WithAFixedMessage_AndNoHealthWrite()
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        ScriptDiscovery(host);
        host.Snapshots.FailAppendWith = new Npgsql.NpgsqlException("connection to 10.0.0.9 refused: detail that must not leak");
        var client = host.Factory.CreateClientForOrg(OrgA);

        var post = await client.PostAsync($"/v1/connectors/{id}/discovery", null);

        post.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await FirstErrorCodeAsync(post)).Should().Be("INTERNAL_ERROR");
        (await post.Content.ReadAsStringAsync()).Should().NotContain("10.0.0.9").And.NotContain("must not leak");
        host.Health.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("backfill")]
    public async Task BackfillRemains422_ForADiscoverableConnector(string route)
    {
        using var host = StartHost();
        var id = await SeedConnectorAsync(host, OrgA);
        var client = host.Factory.CreateClientForOrg(OrgA);

        var response = await client.PostAsync($"/v1/connectors/{id}/{route}",
            new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await FirstErrorCodeAsync(response)).Should().Be("CONNECTOR_OPERATION_NOT_SUPPORTED");
        host.Http.CallCount.Should().Be(0);
        host.Secrets.Reads.Should().Be(0);
    }
}
