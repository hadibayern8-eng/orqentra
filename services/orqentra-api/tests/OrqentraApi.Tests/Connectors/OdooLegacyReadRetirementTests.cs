using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The C+1 retirement of the source-wide Odoo READ routes, proven over HTTP.
///
///   GET /v1/connectors/odoo/sync-history   authenticated 410 ENDPOINT_RETIRED tombstone
///   GET /v1/connectors/odoo/discovery      authenticated 410 ENDPOINT_RETIRED tombstone
///   GET /v1/connectors/odoo                DELETED — router 404, fallback-policy 401
///   GET /v1/connectors/odoo/sync-plan      DELETED — router 404, fallback-policy 401
///
/// The structural half — that a tombstone references no lookup, service, repository, Vault or
/// network, and cannot await anything — lives in ConnectorContractSafetyTests. This suite proves
/// what a caller actually receives, and that it is the SAME whatever the tenant's connector state.
///
/// No live-RLS counterpart exists on purpose: a tombstone performs no database work, so there is no
/// tenant-scoped query for a real-PostgreSQL proof to exercise. Pretending otherwise would be a
/// proof of nothing.
/// </summary>
public sealed class OdooLegacyReadRetirementTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgId = ApiWebApplicationFactory.DefaultOrgId;

    /// <summary>The id the shared factory's Odoo double reports for its connector.</summary>
    private const string StubConnectorId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890";

    private const string SyncHistoryMessage =
        "GET /v1/connectors/odoo/sync-history has been retired. "
        + "Use GET /v1/connectors/{connectorId}/sync-history.";

    private const string DiscoveryMessage =
        "GET /v1/connectors/odoo/discovery has been retired. "
        + "Use GET /v1/connectors/{connectorId}/discovery and, for Odoo-specific detail, "
        + "GET /v1/connectors/{connectorId}/odoo/discovery-detail.";

    public static TheoryData<string, string> Tombstones() => new()
    {
        { "/v1/connectors/odoo/sync-history", SyncHistoryMessage },
        { "/v1/connectors/odoo/discovery", DiscoveryMessage },
    };

    public static TheoryData<string> TombstonePaths() => new()
    {
        "/v1/connectors/odoo/sync-history",
        "/v1/connectors/odoo/discovery",
    };

    public static TheoryData<string> DeletedRoutes() => new()
    {
        "/v1/connectors/odoo",
        "/v1/connectors/odoo/sync-plan",
    };

    // ── Tombstones: a valid tenant caller ─────────────────────────────────────

    [Theory]
    [MemberData(nameof(Tombstones))]
    public async Task ATombstone_Answers410EndpointRetired_InTheStandardEnvelope(string path, string message)
    {
        var requestId = Guid.NewGuid().ToString();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Request-ID", requestId);

        var response = await factory.CreateClientForOrg(OrgId).SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Gone);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;

        var errors = root.GetProperty("errors");
        errors.GetArrayLength().Should().Be(1);
        errors[0].GetProperty("code").GetString().Should().Be("ENDPOINT_RETIRED");
        errors[0].GetProperty("message").GetString().Should().Be(message,
            "the message is a fixed string naming the replacement by a literal {connectorId} placeholder");

        root.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Null, "a retired route returns no data");
        root.GetProperty("meta").GetProperty("request_id").GetString().Should().Be(requestId,
            "the standard envelope carries the middleware request id");
    }

    /// <summary>
    /// A 410 reveals exactly one thing: that an authenticated endpoint was retired. It carries no
    /// connector id, no source_system and no organization data in its message — the literal
    /// {connectorId} placeholder is the only id-shaped thing in it.
    /// </summary>
    [Theory]
    [MemberData(nameof(TombstonePaths))]
    public async Task ATombstone_DisclosesNoConnectorOrTenantData(string path)
    {
        var response = await factory.CreateClientForOrg(OrgId).GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Gone);
        body.Should().NotContain(StubConnectorId, "a tombstone never names a real connector");
        body.Should().NotContain("source_system");
        body.Should().NotContain("credential_ref");

        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("errors")[0].GetProperty("message").GetString()
            .Should().NotContain(OrgId, "the message never names the caller's organization");
    }

    // ── Tombstones: constant across the tenant's connector state ──────────────

    /// <summary>
    /// ZERO, ONE OR MANY ODOO CONNECTORS — THE SAME 410, AND NOTHING WAS ASKED.
    ///
    /// Each host replaces every Odoo service the legacy controller can reach with a TRIPWIRE that
    /// records any call. The sole-instance resolver answers as a real tenant in that state would:
    /// not found, one id, or AMBIGUOUS_CONNECTOR_INSTANCE. The tombstone must not care — identical
    /// status, identical error, zero calls. Anything else would let a retired read disclose how
    /// many Odoo connectors a tenant owns.
    ///
    /// ANTI-VACUITY: in the same hosts, a still-live legacy route that DOES resolve a sole instance
    /// answers 404 and 409 respectively, and the tripwire records it. So the tripwires are the
    /// services the controller really receives, and a tombstone lookup could not hide.
    /// </summary>
    [Theory]
    [MemberData(nameof(TombstonePaths))]
    public async Task ATombstone_IsConstant_WhetherTheTenantOwnsZeroOneOrManyOdooConnectors(string path)
    {
        var answers = new List<(TenantOdooState State, HttpStatusCode Status, string Errors)>();

        foreach (var state in Enum.GetValues<TenantOdooState>())
        {
            var tripwire = new OdooServiceTripwire(state);
            using var host = HostWith(tripwire);

            // INSTALLED, proven by reference from the real host — not inferred from a status. This is
            // the property that was false before TestOverrides existed.
            using (var scope = host.Services.CreateScope())
            {
                scope.ServiceProvider.GetRequiredService<IOdooConnectorService>().Should().BeSameAs(tripwire);
                scope.ServiceProvider.GetRequiredService<IOdooDiscoveryService>().Should().BeSameAs(tripwire);
                scope.ServiceProvider.GetRequiredService<IOdooBackfillService>().Should().BeSameAs(tripwire);
            }

            var response = await host.CreateClientForOrg(OrgId).GetAsync(path);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            answers.Add((state, response.StatusCode, doc.RootElement.GetProperty("errors").GetRawText()));

            tripwire.Calls.Should().BeEmpty(
                "a tombstone resolves nothing for a tenant with {0} Odoo connector state", state);
        }

        answers.Should().OnlyContain(a => a.Status == HttpStatusCode.Gone);
        answers.Select(a => a.Errors).Distinct().Should().ContainSingle(
            "the tombstone's answer must not vary with the tenant's connector state");
        answers.Should().NotContain(a => a.Errors.Contains("AMBIGUOUS_CONNECTOR_INSTANCE"));
    }

    [Fact]
    public async Task TheTripwireHosts_DoAnswerALiveSoleInstanceRoute_ProvingTheyAreWired()
    {
        var many = new OdooServiceTripwire(TenantOdooState.Many);
        using (var host = HostWith(many))
        {
            var response = await host.CreateClientForOrg(OrgId)
                .PostAsync("/v1/connectors/odoo/sync-now", null);

            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await response.Content.ReadAsStringAsync()).Should().Contain("AMBIGUOUS_CONNECTOR_INSTANCE");
            many.Calls.Should().Contain(nameof(IOdooConnectorService.RequireSoleConnectorIdAsync));
        }

        var none = new OdooServiceTripwire(TenantOdooState.None);
        using (var host = HostWith(none))
        {
            var response = await host.CreateClientForOrg(OrgId)
                .PostAsync("/v1/connectors/odoo/sync-now", null);

            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            none.Calls.Should().Contain(nameof(IOdooConnectorService.RequireSoleConnectorIdAsync));
        }
    }

    // ── Tombstones: authentication and tenant claim still come first ──────────

    [Theory]
    [MemberData(nameof(TombstonePaths))]
    public async Task ATombstone_StillAnswers401_ToAnAnonymousCaller(string path)
    {
        var response = await factory.CreateClient().GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "retirement must not become an anonymous route-existence oracle");
        (await response.Content.ReadAsStringAsync()).Should().NotContain("ENDPOINT_RETIRED");
    }

    [Theory]
    [MemberData(nameof(TombstonePaths))]
    public async Task ATombstone_StillAnswers403_ToACallerHoldingNoOrganizationRole(string path)
    {
        var token = ApiWebApplicationFactory.MintToken(OrgId, includeRole: false);

        var response = await factory.CreateClientWithToken(token).GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "ConnectorRead is still evaluated before the tombstone is reached");
    }

    /// <summary>
    /// A token that passes authorization but carries no organization claim is malformed
    /// credentials, and the live routes answered it 401 UNAUTHORIZED before doing anything else.
    /// The tombstone keeps that answer — proven against a still-live legacy route in the same host,
    /// so "existing semantics" is compared rather than asserted from memory.
    /// </summary>
    [Theory]
    [MemberData(nameof(TombstonePaths))]
    public async Task ATombstone_AnswersAMissingOrganizationClaim_ExactlyAsALiveLegacyRouteDoes(string path)
    {
        var token = ApiWebApplicationFactory.MintToken(role: "admin", includeOrg: false);
        var client = factory.CreateClientWithToken(token);

        var tombstone = await client.GetAsync(path);
        var live = await client.PostAsync("/v1/connectors/odoo/sync-now", null);

        live.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the baseline: a live legacy route");
        tombstone.StatusCode.Should().Be(live.StatusCode);

        using var doc = JsonDocument.Parse(await tombstone.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("UNAUTHORIZED");
    }

    // ── Deleted routes ────────────────────────────────────────────────────────

    /// <summary>
    /// A DELETED route is not a tombstone: no endpoint matches it, so an authenticated caller gets
    /// the router's ordinary 404. No custom envelope is invented for it.
    /// </summary>
    [Theory]
    [MemberData(nameof(DeletedRoutes))]
    public async Task ADeletedRoute_Answers404_ToAnAuthenticatedCaller(string path)
    {
        var response = await factory.CreateClientForOrg(OrgId).GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("ENDPOINT_RETIRED");
    }

    /// <summary>
    /// And still 401 to an anonymous one. No endpoint matched, so this comes from the FALLBACK
    /// authorization policy covering unmatched requests — the property that stops a deletion from
    /// becoming an anonymous oracle for which routes exist.
    /// </summary>
    [Theory]
    [MemberData(nameof(DeletedRoutes))]
    public async Task ADeletedRoute_StillAnswers401_ToAnAnonymousCaller(string path)
    {
        var response = await factory.CreateClient().GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── Replacements still answer ─────────────────────────────────────────────

    /// <summary>
    /// The exact-id replacement of the deleted connector-record read returns the connector the
    /// caller names, and 404 for one that does not exist — the generic behaviour, unchanged.
    /// </summary>
    [Fact]
    public async Task TheExactIdConnectorRecordRead_StillAnswers()
    {
        var client = factory.CreateClientForOrg(OrgId);

        var missing = await client.GetAsync($"/v1/connectors/{Guid.NewGuid()}");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var list = await client.GetAsync("/v1/connectors");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Harness ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A fresh host whose three Odoo services ARE the tripwire. Built through
    /// <see cref="ApiWebApplicationFactory.TestOverrides"/>, not WithWebHostBuilder: the shared
    /// factory swaps these same services in CreateHost, AFTER any ConfigureTestServices callback, so
    /// a WithWebHostBuilder replacement would be silently discarded and every "zero calls" assertion
    /// below would pass for the wrong reason. The live-route test proves the swap actually held.
    /// </summary>
    private static WebApplicationFactory<Program> HostWith(OdooServiceTripwire tripwire)
        => new ApiWebApplicationFactory
        {
            TestOverrides = services =>
            {
                services.RemoveAll<IOdooConnectorService>();
                services.AddSingleton<IOdooConnectorService>(tripwire);
                services.RemoveAll<IOdooDiscoveryService>();
                services.AddSingleton<IOdooDiscoveryService>(tripwire);
                services.RemoveAll<IOdooBackfillService>();
                services.AddSingleton<IOdooBackfillService>(tripwire);
            },
        };

    public enum TenantOdooState { None, One, Many }

    /// <summary>
    /// Every Odoo service the legacy controller holds, in one recording double. Only the
    /// sole-instance resolver answers, and it answers as a tenant in <see cref="State"/> would;
    /// everything else throws, because nothing a tombstone does may reach it.
    /// </summary>
    private sealed class OdooServiceTripwire(TenantOdooState state)
        : IOdooConnectorService, IOdooDiscoveryService, IOdooBackfillService
    {
        public TenantOdooState State { get; } = state;

        public List<string> Calls { get; } = [];

        private static readonly Guid Only = new("0dd00000-0000-4000-8000-000000000001");

        public Task<Guid> RequireSoleConnectorIdAsync(string organizationId, CancellationToken ct = default)
        {
            Calls.Add(nameof(RequireSoleConnectorIdAsync));
            return State switch
            {
                TenantOdooState.None => throw new KeyNotFoundException(
                    $"No Odoo connector registered for organization {organizationId}"),
                TenantOdooState.One => Task.FromResult(Only),
                _ => throw new AmbiguousConnectorInstanceException(
                    organizationId, [Only, new Guid("0dd00000-0000-4000-8000-000000000002")]),
            };
        }

        public Task<ConnectorRecord> GetConnectorAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Trip<ConnectorRecord>(nameof(GetConnectorAsync));

        public Task<OdooTestResult> TestConnectionAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Trip<OdooTestResult>(nameof(TestConnectionAsync));

        public Task<OdooTestResult> RunTestAsync(
            ConnectorRecord connector, string organizationId,
            OdooExecutionResolution resolution, CancellationToken ct = default)
            => Trip<OdooTestResult>(nameof(RunTestAsync));

        public Task<OdooSyncResult> SyncNowAsync(
            ConnectorExecutionContext context, ConnectorSyncRequest request, CancellationToken ct = default)
            => Trip<OdooSyncResult>(nameof(SyncNowAsync));

        public Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
            ConnectorExecutionContext context, CancellationToken ct = default)
            => Trip<OdooDiscoverySnapshot>(nameof(RunDiscoveryAsync));

        public Task<OdooBackfillResult> RunBackfillAsync(
            ConnectorExecutionContext context, ConnectorBackfillRequest request, CancellationToken ct = default)
            => Trip<OdooBackfillResult>(nameof(RunBackfillAsync));

        private Task<T> Trip<T>(string member)
        {
            Calls.Add(member);
            throw new NotSupportedException($"tripwire: {member} must not be reached here");
        }
    }
}
