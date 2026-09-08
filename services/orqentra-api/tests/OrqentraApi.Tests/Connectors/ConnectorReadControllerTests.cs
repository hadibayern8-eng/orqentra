using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-C1 — full HTTP-level proof for <c>GET /v1/connectors/{connectorId}/sync-history</c>.
///
/// Runs through the REAL DI graph (real <see cref="ConnectorReadController"/>,
/// <see cref="OdooConnectorHistoryProvider"/>, <see cref="ConnectorHistoryProviderResolver"/> via
/// <c>OrqentraApiServiceRegistration</c> — nothing here is a hand-built controller instance),
/// against the test host's in-memory Odoo history repository
/// (<see cref="ApiWebApplicationFactory.SyncHistoryRepository"/>), so the pagination/error/envelope
/// behavior under test is the actual production wiring, not a stand-in for it. Real-SQL keyset
/// ordering and real-RLS tenant isolation are proven separately against real PostgreSQL (see
/// RealRlsHarnessTests) — this suite proves the HTTP surface above that repository.
/// </summary>
public sealed class ConnectorReadControllerTests
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;
    private const string OrgB = "00000000-0000-0000-0000-000000000002";
    private static readonly DateTimeOffset Epoch = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    /// <summary>A second adapter TYPE that declares no history-read surface at all — proves the
    /// 422 CONNECTOR_OPERATION_NOT_SUPPORTED path without touching Odoo.</summary>
    private sealed class StubNoHistoryAdapter : ConnectorAdapterBase
    {
        public const string Source = "stub-no-history";
        public override ConnectorAdapterDescriptor Descriptor { get; } = new()
        {
            SourceSystem = Source,
            ConnectorType = "generic",
            Capabilities = ConnectorCapabilities.TestConnection,
        };
    }

    private static ConnectorRecord SeedConnector(
        ApiWebApplicationFactory factory, string org, string sourceSystem, Guid? id = null)
        => SeedConnectorInFactory(factory, org, sourceSystem, id);

    /// <summary>
    /// Accepts the base <see cref="WebApplicationFactory{Program}"/> type because
    /// <c>WithWebHostBuilder</c> rebuilds the host — its singleton <see cref="IConnectorRepository"/>
    /// is a NEW instance, distinct from the factory it was derived from, so a connector must always
    /// be seeded through the exact factory instance a test's HTTP client was created from.
    /// </summary>
    private static ConnectorRecord SeedConnectorInFactory(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory,
        string org, string sourceSystem, Guid? id = null)
    {
        var record = new ConnectorRecord
        {
            ConnectorId = id ?? Guid.NewGuid(),
            OrganizationId = org,
            ConnectorType = "erp",
            SourceSystem = sourceSystem,
            AuthMethod = "api_key",
            CredentialRef = $"vault:secret/orqentra/{org}/connectors/{Guid.NewGuid()}",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Version = "17.0",
            Enabled = true,
        };
        factory.Services.GetRequiredService<IConnectorRepository>()
            .CreateAsync(record).GetAwaiter().GetResult();
        return record;
    }

    private static OdooSyncRun Run(Guid connectorId, string org, int minutesBeforeEpoch, Guid? runId = null) => new(
        SyncRunId: runId ?? Guid.NewGuid(),
        ConnectorId: connectorId,
        OrganizationId: org,
        Mode: "incremental",
        Trigger: "manual",
        StartedAt: Epoch.AddMinutes(-minutesBeforeEpoch),
        FinishedAt: Epoch.AddMinutes(-minutesBeforeEpoch).AddSeconds(30),
        Status: "success",
        RecordsFetched: 1,
        EventsDispatched: 1,
        DuplicatesSkipped: 0,
        FailedRecords: 0,
        ErrorMessage: null);

    // ── 404: nonexistent / cross-tenant ────────────────────────────────────────

    [Fact]
    public async Task NonexistentConnector_Returns404NotFound()
    {
        using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClientForOrg(OrgA, "admin");

        var response = await client.GetAsync($"/v1/connectors/{Guid.NewGuid()}/sync-history");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCodeOf(response)).Should().Be("NOT_FOUND");
    }

    [Fact]
    public async Task CrossTenantConnector_Returns404_IndistinguishableFromNonexistent()
    {
        using var factory = new ApiWebApplicationFactory();
        var ownedByOrgB = SeedConnector(factory, OrgB, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var crossTenant = await client.GetAsync($"/v1/connectors/{ownedByOrgB.ConnectorId}/sync-history");
        var nonexistent = await client.GetAsync($"/v1/connectors/{Guid.NewGuid()}/sync-history");

        crossTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nonexistent.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Same status, same error code, same envelope shape — the only difference allowed is the
        // echoed connector id itself (which the caller already supplied) and per-request metadata
        // (request_id/timestamp), neither of which discloses anything about the target's existence.
        (await ErrorCodeOf(crossTenant)).Should().Be("NOT_FOUND");
        (await ErrorCodeOf(nonexistent)).Should().Be("NOT_FOUND");
    }

    // ── 409: source_system has no adapter at all ──────────────────────────────

    [Fact]
    public async Task UnregisteredSourceSystem_Returns409UnsupportedConnectorSource()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, "no-such-source");

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/sync-history");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(response)).Should().Be("UNSUPPORTED_CONNECTOR_SOURCE");
    }

    // ── 422: adapter exists, no history provider registered for it ───────────

    [Fact]
    public async Task AdapterWithNoHistoryProvider_Returns422ConnectorOperationNotSupported()
    {
        using var baseFactory = new ApiWebApplicationFactory();
        using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
                services.AddScoped<IConnectorAdapter, StubNoHistoryAdapter>()));

        // WithWebHostBuilder rebuilds the host, so its singleton IConnectorRepository is a fresh
        // instance — the connector must be seeded through the CUSTOMIZED factory, not the base one.
        var connector = SeedConnectorInFactory(factory, OrgA, StubNoHistoryAdapter.Source);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/sync-history");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(response)).Should().Be("CONNECTOR_OPERATION_NOT_SUPPORTED");
    }

    // ── 200 empty, not 404 ─────────────────────────────────────────────────────

    [Fact]
    public async Task OdooConnectorWithNoHistory_Returns200WithEmptyList()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/sync-history");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("data").GetArrayLength().Should().Be(0);
        var pagination = doc.RootElement.GetProperty("pagination");
        pagination.GetProperty("has_more").GetBoolean().Should().BeFalse();
        pagination.GetProperty("cursor").ValueKind.Should().Be(JsonValueKind.Null);
        pagination.GetProperty("total").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // ── Multi-instance isolation, same org ────────────────────────────────────

    [Fact]
    public async Task SameOrganization_TwoConnectors_EachSeesOnlyItsOwnHistory()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector1 = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);
        var connector2 = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var run1 = Guid.NewGuid();
        var run2 = Guid.NewGuid();
        factory.SyncHistoryRepository.SeedRun(Run(connector1.ConnectorId, OrgA, 0, run1));
        factory.SyncHistoryRepository.SeedRun(Run(connector2.ConnectorId, OrgA, 0, run2));

        var client = factory.CreateClientForOrg(OrgA, "admin");

        var page1 = await GetSyncHistory(client, connector1.ConnectorId);
        var page2 = await GetSyncHistory(client, connector2.ConnectorId);

        SyncRunIds(page1).Should().BeEquivalentTo([run1]);
        SyncRunIds(page2).Should().BeEquivalentTo([run2]);
    }

    // ── Pagination correctness over a real HTTP round trip ────────────────────

    [Fact]
    public async Task Pagination_SecondPageContinuesAfterFirst_NoOverlapNoGap_ThenTerminates()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < 5; i++)
            factory.SyncHistoryRepository.SeedRun(Run(connector.ConnectorId, OrgA, i, ids[i]));

        var client = factory.CreateClientForOrg(OrgA, "admin");

        var page1Response = await client.GetAsync(
            $"/v1/connectors/{connector.ConnectorId}/sync-history?limit=2");
        page1Response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var page1 = JsonDocument.Parse(await page1Response.Content.ReadAsStringAsync());
        SyncRunIds(page1).Should().Equal(ids[0], ids[1]);
        page1.RootElement.GetProperty("pagination").GetProperty("has_more").GetBoolean().Should().BeTrue();
        var cursor1 = page1.RootElement.GetProperty("pagination").GetProperty("cursor").GetString();
        cursor1.Should().NotBeNullOrEmpty();

        var page2Response = await client.GetAsync(
            $"/v1/connectors/{connector.ConnectorId}/sync-history?limit=2&cursor={Uri.EscapeDataString(cursor1!)}");
        using var page2 = JsonDocument.Parse(await page2Response.Content.ReadAsStringAsync());
        SyncRunIds(page2).Should().Equal(ids[2], ids[3]);
        page2.RootElement.GetProperty("pagination").GetProperty("has_more").GetBoolean().Should().BeTrue();
        var cursor2 = page2.RootElement.GetProperty("pagination").GetProperty("cursor").GetString();

        var page3Response = await client.GetAsync(
            $"/v1/connectors/{connector.ConnectorId}/sync-history?limit=2&cursor={Uri.EscapeDataString(cursor2!)}");
        using var page3 = JsonDocument.Parse(await page3Response.Content.ReadAsStringAsync());
        SyncRunIds(page3).Should().Equal(ids[4]);
        page3.RootElement.GetProperty("pagination").GetProperty("has_more").GetBoolean().Should().BeFalse();
        page3.RootElement.GetProperty("pagination").GetProperty("cursor").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // ── limit validation ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("101")]
    [InlineData("not-a-number")]
    [InlineData("5.5")]
    public async Task InvalidLimit_Returns422ValidationError(string limit)
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync(
            $"/v1/connectors/{connector.ConnectorId}/sync-history?limit={Uri.EscapeDataString(limit)}");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity,
            $"limit={limit} must be rejected as 422, never an ASP.NET 400 model-binding failure");
        (await ErrorCodeOf(response)).Should().Be("VALIDATION_ERROR");
    }

    [Fact]
    public async Task Limit100_IsAccepted()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync(
            $"/v1/connectors/{connector.ConnectorId}/sync-history?limit=100");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task MissingLimit_DefaultsTo20()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/sync-history");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("pagination").GetProperty("limit").GetInt32().Should().Be(20);
    }

    // ── cursor validation ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("not-valid-base64url!!!")]
    [InlineData("a")]
    public async Task MalformedCursor_Returns422ValidationError(string cursor)
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync(
            $"/v1/connectors/{connector.ConnectorId}/sync-history?cursor={Uri.EscapeDataString(cursor)}");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(response)).Should().Be("VALIDATION_ERROR");
    }

    /// <summary>
    /// An EMPTY cursor query value (<c>?cursor=</c>) is treated as absent, not malformed — the same
    /// convention <c>limit</c> uses. This is a deliberate boundary choice, not an oversight: an
    /// empty string never reaches <see cref="ConnectorHistoryCursorCodec.Decode"/> at all.
    /// </summary>
    [Fact]
    public async Task EmptyCursor_IsTreatedAsAbsent_NotMalformed()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/sync-history?cursor=");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UnsupportedCursorVersion_Returns422ValidationError()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);

        // {"v":99,"s":"2026-01-01T00:00:00Z","i":"11111111-0000-4000-8000-000000000001"}
        var future = new OrqentraApi.Connectors.Framework.Reads.ConnectorHistoryCursor
        {
            Version = 99,
            StartedAt = Epoch,
            SyncRunId = Guid.NewGuid(),
        };
        // Encode manually since the codec itself only ever writes CurrentVersion — construct the
        // wire form by hand to simulate a future/unknown version reaching this host.
        var json = $"{{\"v\":99,\"s\":\"{Epoch:O}\",\"i\":\"{Guid.NewGuid()}\"}}";
        var cursor = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync(
            $"/v1/connectors/{connector.ConnectorId}/sync-history?cursor={cursor}");

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(response)).Should().Be("VALIDATION_ERROR");
    }

    // ── Envelope shape ─────────────────────────────────────────────────────────

    [Fact]
    public async Task ResponseEnvelope_HasTheStandardShape()
    {
        using var factory = new ApiWebApplicationFactory();
        var connector = SeedConnector(factory, OrgA, OdooConnectorAdapter.OdooSourceSystem);
        factory.SyncHistoryRepository.SeedRun(Run(connector.ConnectorId, OrgA, 0));

        var client = factory.CreateClientForOrg(OrgA, "admin");
        var response = await client.GetAsync($"/v1/connectors/{connector.ConnectorId}/sync-history");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;

        root.TryGetProperty("data", out _).Should().BeTrue();
        root.TryGetProperty("meta", out var meta).Should().BeTrue();
        root.TryGetProperty("pagination", out _).Should().BeTrue();
        root.TryGetProperty("errors", out var errors).Should().BeTrue();
        errors.GetArrayLength().Should().Be(0);

        meta.TryGetProperty("request_id", out _).Should().BeTrue();
        meta.TryGetProperty("timestamp", out _).Should().BeTrue();
        meta.TryGetProperty("api_version", out _).Should().BeTrue();
        meta.TryGetProperty("organization_id", out _).Should().BeTrue();

        var item = root.GetProperty("data")[0];
        item.TryGetProperty("sync_run_id", out _).Should().BeTrue();
        item.TryGetProperty("connector_id", out _).Should().BeTrue();
        item.TryGetProperty("organization_id", out _).Should().BeTrue();
        item.TryGetProperty("mode", out _).Should().BeTrue();
        item.TryGetProperty("trigger", out _).Should().BeTrue();
        item.TryGetProperty("started_at", out _).Should().BeTrue();
        item.TryGetProperty("finished_at", out _).Should().BeTrue();
        item.TryGetProperty("status", out _).Should().BeTrue();
        item.TryGetProperty("records_fetched", out _).Should().BeTrue();
        item.TryGetProperty("events_dispatched", out _).Should().BeTrue();
        item.TryGetProperty("duplicates_skipped", out _).Should().BeTrue();
        item.TryGetProperty("failed_records", out _).Should().BeTrue();
        item.TryGetProperty("error_message", out _).Should().BeTrue();
    }

    // ── No Odoo branching: the generic controller has no source-specific code path ─────
    // (structural — see ConnectorContractSafetyTests-style reflection convention; the behavioral
    // proof is UnregisteredSourceSystem_Returns409UnsupportedConnectorSource and
    // AdapterWithNoHistoryProvider_Returns422ConnectorOperationNotSupported above, which show the
    // route dispatches purely by resolver lookup for a source with NO Odoo-specific handling at all.)

    // ── helpers ────────────────────────────────────────────────────────────────

    private static async Task<JsonDocument> GetSyncHistory(HttpClient client, Guid connectorId)
    {
        var response = await client.GetAsync($"/v1/connectors/{connectorId}/sync-history");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static Guid[] SyncRunIds(JsonDocument doc)
        => doc.RootElement.GetProperty("data").EnumerateArray()
            .Select(e => e.GetProperty("sync_run_id").GetGuid())
            .ToArray();

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
    }
}
