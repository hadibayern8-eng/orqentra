using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Scheduling;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase B — GET /v1/connectors/{id}/capabilities, the first API consumer of
/// IConnectorAdapterResolver.
///
/// The security property under test is RESOLUTION ORDER. The connector is loaded by
/// (id, organization) from the validated JWT first, and only a connector that lookup returned is
/// resolved to an adapter. The inverse — resolve globally by id, then check ownership — would leak
/// the existence and source system of another tenant's connector. A connector owned by another
/// organization must be indistinguishable from one that does not exist.
///
/// This route is metadata-only: it executes nothing and reads no credential.
/// </summary>
public sealed class ConnectorCapabilitiesEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;
    private const string OrgB = "00000000-0000-0000-0000-000000000002";

    /// <summary>
    /// The singleton in-memory connector repository the test host uses. Resolved rather than
    /// exposed on the factory so this suite can seed rows the PUBLIC API would now reject — an
    /// unsupported source_system — which is exactly how a legacy/corrupt row exists in reality.
    /// </summary>
    private IConnectorRepository Repo()
        => factory.Services.GetRequiredService<IConnectorRepository>();

    private ConnectorRecord SeedConnector(string orgId, string sourceSystem = "odoo")
    {
        var record = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = orgId,
            ConnectorType = "erp",
            SourceSystem = sourceSystem,
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{orgId}/connectors/{sourceSystem}",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Version = "17.0",
            Enabled = true,
        };
        Repo().CreateAsync(record).GetAwaiter().GetResult();
        return record;
    }

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").Clone();
    }

    // ── 1. Own connector ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OwnConnector_ReturnsExactlyThePhaseACapabilities()
    {
        var connector = SeedConnector(OrgA);
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/capabilities");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var data = await ReadDataAsync(resp);
        data.GetProperty("connector_id").GetGuid().Should().Be(connector.ConnectorId);
        data.GetProperty("source_system").GetString().Should().Be("odoo");
        data.GetProperty("connector_type").GetString().Should().Be("erp");

        var capabilities = data.GetProperty("capabilities")
            .EnumerateArray().Select(e => e.GetString()).ToList();

        // Exactly what Odoo implements — and nothing it does not. SI-3: NO `polling`, because the test host runs with
        // Odoo:PollingEnabled = false, so no scheduled run can happen in this process (truthful Polling).
        capabilities.Should().BeEquivalentTo(
            "test_connection", "discovery", "sync", "incremental_sync", "backfill");
        capabilities.Should().NotContain("webhook");
        capabilities.Should().NotContain("grpc_streaming");
    }

    /// <summary>
    /// SI-3 TRUTHFUL POLLING: `polling` appears only while the scheduler's dedicated identity is VERIFIED in this process,
    /// and disappears again when it is not — never for Business Central, which has no scheduler.
    /// </summary>
    [Fact]
    public async Task Polling_IsListed_OnlyWhileTheSchedulerIsVerified_AndNeverForBusinessCentral()
    {
        var odoo = SeedConnector(OrgA);
        var bc = SeedConnector(OrgA, "dynamics365_business_central");
        var client = factory.CreateClientForOrg(OrgA);
        var status = factory.Services.GetRequiredService<SchedulerRuntimeStatus>();

        async Task<List<string?>> Caps(Guid id)
        {
            var data = await ReadDataAsync(await client.GetAsync($"/v1/connectors/{id}/capabilities"));
            return data.GetProperty("capabilities").EnumerateArray().Select(e => e.GetString()).ToList();
        }

        OdooSchedulerService Scheduler(bool enabled, SchedulerVerification verification) => new(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new OdooPollingOptions { PollingEnabled = enabled }),
            status, NullLogger<OdooSchedulerService>.Instance,
            () => new SchedulerAuthorityCreation(new FakeSchedulerAuthority { VerifyResult = verification }, null));

        try
        {
            (await Scheduler(true, SchedulerVerification.Ok()).InitializeAsync(CancellationToken.None)).Should().BeTrue();
            (await Caps(odoo.ConnectorId)).Should().Contain("polling");
            (await Caps(bc.ConnectorId)).Should().NotContain("polling");

            (await Scheduler(true, SchedulerVerification.Refused(SchedulerReasons.PostureMismatch))
                .InitializeAsync(CancellationToken.None)).Should().BeFalse();
            (await Caps(odoo.ConnectorId)).Should().NotContain("polling", "a refused scheduler identity cannot run anything");
        }
        finally
        {
            await Scheduler(false, SchedulerVerification.Ok()).InitializeAsync(CancellationToken.None);
        }
        (await Caps(odoo.ConnectorId)).Should().NotContain("polling");
    }

    [Fact]
    public async Task Response_ExposesNoImplementationClassName_AndNoCredential()
    {
        var connector = SeedConnector(OrgA);
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/capabilities");
        var body = await resp.Content.ReadAsStringAsync();

        body.Should().NotContain("OdooConnectorAdapter");
        body.Should().NotContain("Adapter");
        body.Should().NotContain("vault:");
        body.Should().NotContain("credential");
    }

    // ── 2/4. Cross-tenant ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OtherOrgsConnector_Returns404_AndDisclosesNothing()
    {
        var connectorA = SeedConnector(OrgA);
        var clientB = factory.CreateClientForOrg(OrgB);

        var resp = await clientB.GetAsync($"/v1/connectors/{connectorA.ConnectorId}/capabilities");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain("odoo", "source_system must not leak across tenants");
        body.Should().NotContain("capabilities");
        body.Should().NotContain("erp");
    }

    [Fact]
    public async Task UnknownConnector_And_OtherOrgsConnector_AreIndistinguishable()
    {
        var connectorA = SeedConnector(OrgA);
        var clientB = factory.CreateClientForOrg(OrgB);

        var crossTenant = await clientB.GetAsync($"/v1/connectors/{connectorA.ConnectorId}/capabilities");
        var nonExistent = await clientB.GetAsync($"/v1/connectors/{Guid.NewGuid()}/capabilities");

        // Same status AND same error code: existence must not be inferable.
        crossTenant.StatusCode.Should().Be(nonExistent.StatusCode);

        static async Task<string?> CodeOf(HttpResponseMessage r)
        {
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
        }

        (await CodeOf(crossTenant)).Should().Be(await CodeOf(nonExistent)).And.Be("NOT_FOUND");
    }

    // ── 3. Unknown id / auth ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UnknownConnectorId_Returns404_MatchingExistingConvention()
    {
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.GetAsync($"/v1/connectors/{Guid.NewGuid()}/capabilities");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Unauthenticated_Returns401()
    {
        var connector = SeedConnector(OrgA);
        var anon = factory.CreateClient();

        var resp = await anon.GetAsync($"/v1/connectors/{connector.ConnectorId}/capabilities");

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── 6. Caller cannot influence the lookup organization ────────────────────────────────────

    [Fact]
    public async Task QueryParameterCannotSelectAnotherOrganization()
    {
        var connectorA = SeedConnector(OrgA);
        var clientB = factory.CreateClientForOrg(OrgB);

        // The ?organization_id= fallback was removed in IAM Batch C2. Supplying it must change
        // nothing: the organization comes from the validated token and nowhere else.
        var resp = await clientB.GetAsync(
            $"/v1/connectors/{connectorA.ConnectorId}/capabilities?organization_id={OrgA}");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── 7. Unsupported persisted source system ────────────────────────────────────────────────

    [Fact]
    public async Task ConnectorWithUnsupportedSource_FailsExplicitly_ButRemainsReadable()
    {
        // A legacy/corrupt row whose source_system no adapter serves. Seeded directly through the
        // repository, bypassing registration validation — exactly how such a row would exist in
        // reality (it predates the validation, or was written before its adapter was removed).
        var legacy = SeedConnector(OrgA, sourceSystem: "legacy_erp");
        var client = factory.CreateClientForOrg(OrgA);

        var caps = await client.GetAsync($"/v1/connectors/{legacy.ConnectorId}/capabilities");

        // Explicit, distinct failure — not a 404, not a 500, not a silent empty capability list.
        caps.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using (var doc = JsonDocument.Parse(await caps.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString()
                .Should().Be("UNSUPPORTED_CONNECTOR_SOURCE");
        }

        // The control plane must still be able to SEE the misconfigured connector.
        var read = await client.GetAsync($"/v1/connectors/{legacy.ConnectorId}");
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await ReadDataAsync(read);
        data.GetProperty("source_system").GetString().Should().Be("legacy_erp",
            "the row must not be hidden, and must not be silently reinterpreted");
    }

    [Fact]
    public async Task UnsupportedSourceRow_IsStillListed()
    {
        SeedConnector(OrgA, sourceSystem: "legacy_erp2");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.GetAsync("/v1/connectors");
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("legacy_erp2",
            "list must surface corrupted/legacy configuration rather than hiding it");
    }

    // ── 18/19. No Vault access, no side effects ───────────────────────────────────────────────

    [Fact]
    public async Task CapabilitiesRequest_NeverTouchesTheSecretStore()
    {
        // An ISecretStore that throws on ANY member. If the capabilities path made a single call,
        // this test fails loudly instead of quietly passing.
        //
        // INSTALLED THROUGH TestOverrides, NOT WithWebHostBuilder. This test used
        // WithWebHostBuilder(b => b.ConfigureTestServices(...)), but ApiWebApplicationFactory swaps
        // ISecretStore itself AFTER that callback — so the throwing store was never installed and a
        // credential read on the capabilities path went unnoticed (proven by probe before this fix).
        using var strictFactory = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore, ThrowingSecretStore>();
            },
        };
        strictFactory.Services.GetRequiredService<ISecretStore>().Should().BeOfType<ThrowingSecretStore>(
            "the throwing store must be the one this host resolves, or the test proves nothing");

        // A separate host has its own singleton repository, so the fixture must be seeded into THAT
        // host — seeding the shared fixture would leave this request looking up a connector that does
        // not exist there and passing for the wrong reason.
        var connector = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = "odoo",
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{OrgA}/connectors/odoo",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Version = "17.0",
            Enabled = true,
        };
        await strictFactory.Services.GetRequiredService<IConnectorRepository>()
            .CreateAsync(connector);

        var client = strictFactory.CreateClientForOrg(OrgA);

        var resp = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/capabilities");

        resp.StatusCode.Should().Be(HttpStatusCode.OK,
            "answering what an adapter supports needs descriptor metadata only — never a credential");
    }

    [Fact]
    public async Task CapabilitiesRequest_CausesNoSyncRunAndNoEvent()
    {
        var connector = SeedConnector(OrgA);
        var client = factory.CreateClientForOrg(OrgA);

        var backfillsBefore = factory.BackfillService.Calls.Count;
        var syncRunsBefore =
            (await factory.SyncHistoryRepository.GetHistoryPageAsync(
                OrgA, connector.ConnectorId, 50, null, null)).Count;

        await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/capabilities");

        // Metadata-only: no sync run recorded, no backfill invoked, no event dispatched.
        factory.BackfillService.Calls.Count.Should().Be(backfillsBefore);
        (await factory.SyncHistoryRepository.GetHistoryPageAsync(
                OrgA, connector.ConnectorId, 50, null, null)).Count
            .Should().Be(syncRunsBefore);
    }

    [Fact]
    public async Task CapabilitiesRequest_DoesNotMutateTheConnector()
    {
        var connector = SeedConnector(OrgA);
        var client = factory.CreateClientForOrg(OrgA);

        var before = await Repo().FindAsync(connector.ConnectorId, OrgA);
        var updatedAtBefore = before!.UpdatedAt;

        await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/capabilities");

        var after = await Repo().FindAsync(connector.ConnectorId, OrgA);
        after!.UpdatedAt.Should().Be(updatedAtBefore);
        after.SourceSystem.Should().Be(before.SourceSystem);
        after.Enabled.Should().Be(before.Enabled);
    }

    /// <summary>Fails the test if the capabilities path touches a credential in any way.</summary>
    private sealed class ThrowingSecretStore : ISecretStore
    {
        private static InvalidOperationException Boom([System.Runtime.CompilerServices.CallerMemberName] string member = "")
            => new($"ISecretStore.{member} must never be called while answering connector capabilities.");

        public Task StoreSecretAsync(CredentialReference reference, string key, string value, CancellationToken ct = default)
            => throw Boom();

        public Task<string?> GetSecretAsync(CredentialReference reference, string key, CancellationToken ct = default)
            => throw Boom();

        public Task ApplySecretChangesAsync(CredentialReference reference, IReadOnlyList<SecretFieldChange> changes, CancellationToken ct = default)
            => throw Boom();
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference reference, CancellationToken ct = default)
            => throw Boom();

        public Task<bool> HasSecretAsync(CredentialReference reference, string key, CancellationToken ct = default)
            => throw Boom();
    }
}
