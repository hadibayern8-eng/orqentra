using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C2 — generic instance-addressed execution routes.
///
/// Fixture (the canonical multi-instance shape):
///   Organization A : C1 "Odoo Main", C2 "Odoo Subsidiary", C4 (an unregistered source system)
///   Organization B : C3 "Odoo Other Tenant"
///
/// Three identities, three different sources, and only one of them chosen by the client:
///   organization_id ← validated JWT      (never the request)
///   connector_id    ← the ROUTE          (the only client choice)
///   source_system   ← the persisted row  (never the request)
///
/// The suite proves the resolution ORDER as much as the outcomes: a rejected request must be
/// rejected BEFORE any adapter runs, so it reads no credential and writes no state.
/// </summary>
public sealed class ConnectorExecutionEndpointTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;
    private const string OrgB = "00000000-0000-0000-0000-000000000002";

    private static readonly string[] AllOperations =
        ["test-connection", "discovery", "sync", "backfill"];

    private IConnectorRepository Repo()
        => factory.Services.GetRequiredService<IConnectorRepository>();

    private ConnectorRecord Seed(string orgId, string label, string sourceSystem = "odoo")
    {
        var record = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = orgId,
            ConnectorType = "erp",
            SourceSystem = sourceSystem,
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{orgId}/connectors/{label}",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Enabled = true,
        };
        Repo().CreateAsync(record).GetAwaiter().GetResult();
        return record;
    }

    private static async Task<JsonElement> DataOf(HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
    }

    // ── Authentication ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("test-connection")]
    [InlineData("discovery")]
    [InlineData("sync")]
    [InlineData("backfill")]
    public async Task AnonymousExecution_IsRejected(string operation)
    {
        var connector = Seed(OrgA, $"anon-{operation}");

        var resp = await factory.CreateClient()
            .PostAsync($"/v1/connectors/{connector.ConnectorId}/{operation}", null);

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "there is no anonymous execution against tenant data in any environment");
    }

    // ── Own connector executes ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TestConnection_ExecutesTheAddressedInstance_AndReturnsAGenericResult()
    {
        var connector = Seed(OrgA, "exec-test");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsync(
            $"/v1/connectors/{connector.ConnectorId}/test-connection", null);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(resp);

        data.GetProperty("connector_id").GetGuid().Should().Be(connector.ConnectorId);
        data.GetProperty("source_system").GetString().Should().Be("odoo");
        data.GetProperty("operation").GetString().Should().Be("test_connection");
        data.TryGetProperty("status", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Discovery_ExecutesTheAddressedInstance()
    {
        var connector = Seed(OrgA, "exec-discovery");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsync(
            $"/v1/connectors/{connector.ConnectorId}/discovery", null);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(resp);
        data.GetProperty("connector_id").GetGuid().Should().Be(connector.ConnectorId);
        data.GetProperty("operation").GetString().Should().Be("discovery");
        data.TryGetProperty("entities", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Sync_ExecutesTheAddressedInstance()
    {
        var connector = Seed(OrgA, "exec-sync");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsync($"/v1/connectors/{connector.ConnectorId}/sync", null);

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(resp);
        data.GetProperty("connector_id").GetGuid().Should().Be(connector.ConnectorId);
        data.GetProperty("operation").GetString().Should().Be("sync");
        data.TryGetProperty("events_published", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Backfill_ExecutesTheAddressedInstance_AndCarriesItsControls()
    {
        var connector = Seed(OrgA, "exec-backfill");
        var client = factory.CreateClientForOrg(OrgA);
        // The backfill double is a shared singleton on the class fixture, so calls accumulate
        // across tests in this class — take the offset rather than assuming this is the only one.
        var before = factory.BackfillService.Calls.Count;

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/backfill",
            new { mode = "rebuild_missing", dry_run = true, entities = new[] { "sale.order" } });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = await DataOf(resp);
        data.GetProperty("operation").GetString().Should().Be("backfill");
        data.GetProperty("mode").GetString().Should().Be("rebuild_missing");
        data.GetProperty("dry_run").GetBoolean().Should().BeTrue();

        var call = factory.BackfillService.Calls.Skip(before).Should().ContainSingle().Subject;
        call.ConnectorId.Should().Be(connector.ConnectorId);
        call.OrgId.Should().Be(OrgA);
        call.Request.DryRun.Should().BeTrue();
    }

    [Fact]
    public async Task Backfill_RejectsAnUnknownMode_RatherThanDefaulting()
    {
        var connector = Seed(OrgA, "exec-badmode");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync(
            $"/v1/connectors/{connector.ConnectorId}/backfill", new { mode = "delete_everything" });

        // Silently defaulting a typo to the "safe" mode would run something nobody asked for.
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── Instance isolation: C1 vs C2 in ONE organization ──────────────────────────────────────

    [Fact]
    public async Task TwoInstancesInOneOrganization_EachExecuteThemselves_WithNoCrossover()
    {
        var main = Seed(OrgA, "odoo-main");
        var subsidiary = Seed(OrgA, "odoo-subsidiary");
        var client = factory.CreateClientForOrg(OrgA);

        var mainResp = await client.PostAsync($"/v1/connectors/{main.ConnectorId}/test-connection", null);
        var subResp = await client.PostAsync($"/v1/connectors/{subsidiary.ConnectorId}/test-connection", null);

        (await DataOf(mainResp)).GetProperty("connector_id").GetGuid().Should().Be(main.ConnectorId);
        (await DataOf(subResp)).GetProperty("connector_id").GetGuid().Should().Be(subsidiary.ConnectorId);

        // The historical defect was that both would resolve to whichever Odoo row came first.
        main.ConnectorId.Should().NotBe(subsidiary.ConnectorId);
    }

    [Fact]
    public async Task BackfillOnOneInstance_NeverTargetsTheOther()
    {
        var main = Seed(OrgA, "bf-main");
        var subsidiary = Seed(OrgA, "bf-subsidiary");
        var client = factory.CreateClientForOrg(OrgA);
        var before = factory.BackfillService.Calls.Count;

        await client.PostAsJsonAsync(
            $"/v1/connectors/{subsidiary.ConnectorId}/backfill", new { mode = "rebuild_missing" });

        var call = factory.BackfillService.Calls.Skip(before).Should().ContainSingle().Subject;
        call.ConnectorId.Should().Be(subsidiary.ConnectorId);
        call.ConnectorId.Should().NotBe(main.ConnectorId);
    }

    // ── Cross-tenant ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("test-connection")]
    [InlineData("discovery")]
    [InlineData("sync")]
    [InlineData("backfill")]
    public async Task OrganizationA_CannotExecuteAnotherTenantsConnector(string operation)
    {
        var otherTenant = Seed(OrgB, $"orgb-{operation}");
        var clientA = factory.CreateClientForOrg(OrgA);

        var resp = await clientA.PostAsync(
            $"/v1/connectors/{otherTenant.ConnectorId}/{operation}", null);

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var body = await resp.Content.ReadAsStringAsync();
        body.Should().NotContain("odoo", "source_system must not leak for a cross-tenant id");
        body.Should().NotContain("vault:");
    }

    [Theory]
    [InlineData("test-connection")]
    [InlineData("discovery")]
    [InlineData("sync")]
    [InlineData("backfill")]
    public async Task CrossTenantAndNonExistent_AreIndistinguishable(string operation)
    {
        var otherTenant = Seed(OrgB, $"indist-{operation}");
        var clientA = factory.CreateClientForOrg(OrgA);

        var crossTenant = await clientA.PostAsync(
            $"/v1/connectors/{otherTenant.ConnectorId}/{operation}", null);
        var nonExistent = await clientA.PostAsync(
            $"/v1/connectors/{Guid.NewGuid()}/{operation}", null);

        crossTenant.StatusCode.Should().Be(nonExistent.StatusCode).And.Be(HttpStatusCode.NotFound);
        (await ErrorCodeOf(crossTenant)).Should().Be(await ErrorCodeOf(nonExistent)).And.Be("NOT_FOUND");
    }

    // ── Request integrity: the client chooses the INSTANCE and nothing else ───────────────────

    [Fact]
    public async Task OrganizationIdQueryParameter_CannotSelectAnotherTenant()
    {
        var otherTenant = Seed(OrgB, "query-override");
        var clientA = factory.CreateClientForOrg(OrgA);

        var resp = await clientA.PostAsync(
            $"/v1/connectors/{otherTenant.ConnectorId}/sync?organization_id={OrgB}", null);

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "the organization comes from the validated token and nowhere else");
    }

    [Fact]
    public async Task BodyFields_CannotOverrideTenantInstanceOrAdapter()
    {
        var otherTenant = Seed(OrgB, "body-override");
        var mine = Seed(OrgA, "body-mine");
        var clientA = factory.CreateClientForOrg(OrgA);

        // Attempt to smuggle every identity through the backfill body.
        var resp = await clientA.PostAsJsonAsync(
            $"/v1/connectors/{mine.ConnectorId}/backfill",
            new
            {
                mode = "rebuild_missing",
                organization_id = OrgB,
                connector_id = otherTenant.ConnectorId,
                source_system = "some_other_adapter",
                actor_user_id = "attacker",
            });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        // Every identity came from the trusted side: route connector, JWT org.
        var call = factory.BackfillService.Calls.Last();
        call.ConnectorId.Should().Be(mine.ConnectorId, "the route decides the instance");
        call.OrgId.Should().Be(OrgA, "the token decides the tenant");
        call.ActorUserId.Should().NotBe("attacker", "the actor comes from the authenticated principal");
    }

    // ── Adapter resolution ────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("test-connection")]
    [InlineData("discovery")]
    [InlineData("sync")]
    [InlineData("backfill")]
    public async Task ConnectorWithUnregisteredSource_FailsExplicitly(string operation)
    {
        // A row whose source_system no adapter serves — seeded through the repository, which is how
        // such a row exists in reality (legacy data, or an adapter that was removed).
        var orphan = Seed(OrgA, $"orphan-{operation}", sourceSystem: "unregistered_erp");
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsync($"/v1/connectors/{orphan.ConnectorId}/{operation}", null);

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(resp)).Should().Be("UNSUPPORTED_CONNECTOR_SOURCE");
    }

    [Fact]
    public async Task UnregisteredSourceConnector_RemainsReadableAndUnmodified()
    {
        var orphan = Seed(OrgA, "orphan-readable", sourceSystem: "unregistered_erp2");
        var client = factory.CreateClientForOrg(OrgA);

        await client.PostAsync($"/v1/connectors/{orphan.ConnectorId}/sync", null);

        // Refusing to execute must not hide or rewrite the row.
        var read = await client.GetAsync($"/v1/connectors/{orphan.ConnectorId}");
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataOf(read)).GetProperty("source_system").GetString().Should().Be("unregistered_erp2");
    }

    // ── Rejected requests have NO side effects ────────────────────────────────────────────────

    [Fact]
    public async Task RejectedRequests_ExecuteNothing_AndReadNoCredential()
    {
        // An ISecretStore that throws on every member: if any rejected path reached credentials,
        // the response would be a 500 instead of the expected rejection.
        //
        // INSTALLED THROUGH TestOverrides, NOT WithWebHostBuilder. This test used
        // factory.WithWebHostBuilder(b => b.ConfigureTestServices(...)), but ApiWebApplicationFactory
        // swaps ISecretStore itself AFTER that callback — so the throwing store was never installed
        // and a credential read on a rejected path went unnoticed (proven by probe before this fix).
        //
        // AND IT RECORDS EVERY CALL, asserted empty at the end. A status assertion alone was not
        // enough even once installed: the store used to throw InvalidOperationException, which
        // GlobalExceptionFilter maps to 409 — the very status the orphan-connector leg expects — so a
        // credential read there still looked like a correct rejection (also proven by probe).
        var secrets = new ThrowingSecretStore();
        using var strict = new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<ISecretStore>();
                services.AddSingleton<ISecretStore>(secrets);
            },
        };
        strict.Services.GetRequiredService<ISecretStore>().Should().BeSameAs(secrets,
            "the throwing store must be the one this host resolves, or the test proves nothing");

        var repo = strict.Services.GetRequiredService<IConnectorRepository>();
        var otherTenant = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(), OrganizationId = OrgB, ConnectorType = "erp",
            SourceSystem = "odoo", AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{OrgB}/connectors/x",
            TransportMode = "polling", PollingIntervalSec = 300, Enabled = true,
        };
        await repo.CreateAsync(otherTenant);

        var orphan = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(), OrganizationId = OrgA, ConnectorType = "erp",
            SourceSystem = "no_such_adapter", AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{OrgA}/connectors/y",
            TransportMode = "polling", PollingIntervalSec = 300, Enabled = true,
        };
        await repo.CreateAsync(orphan);

        var clientA = strict.CreateClientForOrg(OrgA);

        foreach (var operation in AllOperations)
        {
            (await clientA.PostAsync($"/v1/connectors/{otherTenant.ConnectorId}/{operation}", null))
                .StatusCode.Should().Be(HttpStatusCode.NotFound, "cross-tenant, rejected before execution");

            (await clientA.PostAsync($"/v1/connectors/{Guid.NewGuid()}/{operation}", null))
                .StatusCode.Should().Be(HttpStatusCode.NotFound, "unknown id, rejected before execution");

            (await clientA.PostAsync($"/v1/connectors/{orphan.ConnectorId}/{operation}", null))
                .StatusCode.Should().Be(HttpStatusCode.Conflict, "no adapter, rejected before execution");
        }

        secrets.Calls.Should().BeEmpty(
            "no rejected request may reach the credential store, whatever status it answered with");
    }

    [Fact]
    public async Task RejectedRequests_CauseNoBackfillAndNoSyncRun()
    {
        var otherTenant = Seed(OrgB, "no-sideeffect");
        var clientA = factory.CreateClientForOrg(OrgA);

        var backfillsBefore = factory.BackfillService.Calls.Count;

        foreach (var operation in AllOperations)
        {
            await clientA.PostAsync($"/v1/connectors/{otherTenant.ConnectorId}/{operation}", null);
            await clientA.PostAsync($"/v1/connectors/{Guid.NewGuid()}/{operation}", null);
        }

        factory.BackfillService.Calls.Count.Should().Be(backfillsBefore,
            "a rejected request must never reach an adapter operation");
    }

    // ── Legacy Odoo routes still work alongside the generic ones ──────────────────────────────

    [Fact]
    public async Task LegacyOdooRoutes_StillRespond_AlongsideGenericExecution()
    {
        // A tenant with exactly one Odoo connector keeps using the id-less legacy route.
        var org = Guid.NewGuid().ToString();
        var sole = Seed(org, "legacy-sole");
        var client = factory.CreateClientForOrg(org);

        var legacy = await client.PostAsync("/v1/connectors/odoo/test-connection", null);
        var generic = await client.PostAsync(
            $"/v1/connectors/{sole.ConnectorId}/test-connection", null);

        legacy.StatusCode.Should().Be(HttpStatusCode.OK, "legacy compatibility is preserved");
        generic.StatusCode.Should().Be(HttpStatusCode.OK, "and the generic route works too");
    }

    private sealed class ThrowingSecretStore : ISecretStore
    {
        /// <summary>Every attempted call, recorded BEFORE throwing, so no HTTP mapping can hide one.</summary>
        public List<string> Calls { get; } = [];

        private SecretStoreTouchedException Boom(
            [System.Runtime.CompilerServices.CallerMemberName] string member = "")
        {
            lock (Calls) Calls.Add(member);
            return new($"ISecretStore.{member} must not be called for a request that is rejected " +
                       "before execution.");
        }

        public Task StoreSecretAsync(CredentialReference r, string k, string v, CancellationToken ct = default) => throw Boom();
        public Task<string?> GetSecretAsync(CredentialReference r, string k, CancellationToken ct = default) => throw Boom();
        public Task ApplySecretChangesAsync(CredentialReference r, IReadOnlyList<SecretFieldChange> c, CancellationToken ct = default) => throw Boom();
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference r, CancellationToken ct = default) => throw Boom();
        public Task<bool> HasSecretAsync(CredentialReference r, string k, CancellationToken ct = default) => throw Boom();
    }

    /// <summary>
    /// Deliberately NOT InvalidOperationException, which GlobalExceptionFilter maps to 409 — the status
    /// the orphan-connector leg expects. An exception the filter does not map answers 500, so a
    /// credential read is visible in the status as well as in <see cref="ThrowingSecretStore.Calls"/>.
    /// </summary>
    private sealed class SecretStoreTouchedException(string message) : Exception(message);
}
