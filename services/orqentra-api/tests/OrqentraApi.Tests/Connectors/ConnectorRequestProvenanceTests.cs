using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Controllers;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// HTTP-ORIGINATED EXECUTION MUST NOT DESCRIBE ITSELF AS SYSTEM EXECUTION.
///
/// Both connector HTTP entry points build a <see cref="ConnectorExecutionContext"/>: the generic
/// connector-id routes and the legacy Odoo sole-instance routes. Both are real authenticated
/// requests whose trusted metadata is available at the controller boundary, so both must describe
/// their request the same way through ONE helper —
/// <c>HttpContext.GetConnectorRequestProvenance()</c>.
///
/// <see cref="ConnectorRequestProvenance.System"/> stays correct for ACTUAL non-HTTP callers. What is
/// wrong is an HTTP request settling for it while its own request id and socket peer are right there.
///
/// These tests exercise the controller boundary directly with a <see cref="DefaultHttpContext"/>
/// rather than through TestServer, because provenance IS the HttpContext reading and that is the
/// level where it can be asserted deterministically — without distorting TestServer or production
/// code to manufacture a socket peer.
///
/// Provenance remains DESCRIPTIVE ONLY. Nothing here makes it an authorization, tenant, connector,
/// source or eligibility input; a separate structural guard proves neither field reaches any
/// decision.
/// </summary>
public sealed class ConnectorRequestProvenanceTests
{
    private const string OrgId = "0f900000-0000-4000-8000-00000000000a";
    private const string ActorId = "8f900000-0000-4000-8000-0000000000ff";

    // ── The shared helper ─────────────────────────────────────────────────────

    [Fact]
    public void TheHelper_TakesTheMiddlewareRequestId_NotTheTraceIdentifier()
    {
        var http = new DefaultHttpContext
        {
            TraceIdentifier = "trace-the-caller-never-sees",
        };
        http.Items[RequestIdMiddlewareKeys.RequestId] = "req-from-middleware";

        var provenance = http.GetConnectorRequestProvenance();

        provenance.RequestId.Should().Be("req-from-middleware",
            "the middleware id is what the response envelope and X-Request-ID return, so an audit " +
            "row correlates with what the client actually saw");
        provenance.RequestId.Should().NotBe("trace-the-caller-never-sees");
    }

    [Fact]
    public void TheHelper_NormalisesAnIPv4MappedIPv6PeerToIPv4()
    {
        // A dual-stack socket reports IPv4 peers as ::ffff:10.0.0.1. One address must have one form.
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1").MapToIPv6();

        http.Connection.RemoteIpAddress!.IsIPv4MappedToIPv6.Should().BeTrue(
            "the fixture must actually produce a mapped address, or this proves nothing");

        http.GetConnectorRequestProvenance().IpAddress.Should().Be("10.0.0.1");
    }

    [Fact]
    public void TheHelper_LeavesAPlainIPv4PeerAlone()
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");

        http.GetConnectorRequestProvenance().IpAddress.Should().Be("203.0.113.7");
    }

    [Fact]
    public void TheHelper_LeavesAGenuineIPv6PeerAlone()
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8::1");

        http.GetConnectorRequestProvenance().IpAddress.Should().Be("2001:db8::1");
    }

    [Fact]
    public void TheHelper_PreservesNullForAPeerlessRequest()
    {
        // audit_log.ip_address is nullable and a sentinel would be unqueryable as an address. An
        // in-process or TestServer request has no socket peer, and null is the truthful record.
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = null;

        var provenance = http.GetConnectorRequestProvenance();

        provenance.IpAddress.Should().BeNull();
        provenance.RequestId.Should().BeNull("no middleware ran in this fixture");
    }

    [Fact]
    public void TheHelper_ReadsNoForwardedHeader()
    {
        // No trusted ForwardedHeaders configuration exists in this service, so honouring these would
        // let any caller assert its own address into a permanent trail.
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        http.Request.Headers["X-Forwarded-For"] = "198.51.100.9";
        http.Request.Headers["Forwarded"] = "for=198.51.100.9";
        http.Request.Headers["X-Real-IP"] = "198.51.100.9";

        http.GetConnectorRequestProvenance().IpAddress.Should().Be("203.0.113.7",
            "the socket peer is the only trusted source");
    }

    // ── The legacy HTTP route ─────────────────────────────────────────────────

    /// <summary>
    /// THE CORRECTION, PROVEN END TO END AT THE BOUNDARY. The legacy sole-instance discovery route
    /// previously left provenance at System even though it is an authenticated HTTP request.
    /// </summary>
    [Fact]
    public async Task TheLegacyDiscoveryRoute_PreservesTheFullTrustedContext()
    {
        var connectorId = Guid.Parse("0f911111-0000-4000-8000-000000000011");
        var discovery = new CapturingDiscoveryService();
        var controller = BuildLegacyController(
            connectorId, discovery,
            requestId: "req-legacy-1",
            remote: IPAddress.Parse("10.0.0.1").MapToIPv6());

        await controller.RunDiscovery();

        discovery.Seen.Should().NotBeNull("the route must reach the shared discovery service");

        discovery.Seen!.OrganizationId.Should().Be(OrgId, "the validated JWT org claim");
        discovery.Seen.ConnectorId.Should().Be(connectorId,
            "the exact sole instance the controller resolved — never inferred below the controller");
        discovery.Seen.ActorUserId.Should().Be(ActorId, "the authenticated sub claim");
        discovery.Seen.Provenance.RequestId.Should().Be("req-legacy-1",
            "the RequestIdMiddleware id, not System");
        discovery.Seen.Provenance.IpAddress.Should().Be("10.0.0.1",
            "the socket peer, normalised out of its IPv4-mapped IPv6 form");
    }

    [Fact]
    public async Task TheLegacyDiscoveryRoute_NoLongerReportsSystemProvenance()
    {
        var discovery = new CapturingDiscoveryService();
        var controller = BuildLegacyController(
            Guid.Parse("0f922222-0000-4000-8000-000000000022"), discovery,
            requestId: "req-legacy-2",
            remote: IPAddress.Parse("203.0.113.7"));

        await controller.RunDiscovery();

        discovery.Seen!.Provenance.Should().NotBe(ConnectorRequestProvenance.System,
            "an HTTP request must not describe itself as internal system execution");
    }

    /// <summary>
    /// A peerless request still records a truthful absence rather than inventing an address — and
    /// the request id still travels, so the row is correlatable even without a peer.
    /// </summary>
    [Fact]
    public async Task TheLegacyDiscoveryRoute_RecordsNullIpWhenThereIsNoSocketPeer()
    {
        var discovery = new CapturingDiscoveryService();
        var controller = BuildLegacyController(
            Guid.Parse("0f933333-0000-4000-8000-000000000033"), discovery,
            requestId: "req-legacy-3",
            remote: null);

        await controller.RunDiscovery();

        discovery.Seen!.Provenance.IpAddress.Should().BeNull();
        discovery.Seen.Provenance.RequestId.Should().Be("req-legacy-3");
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private sealed class CapturingDiscoveryService : IOdooDiscoveryService
    {
        public ConnectorExecutionContext? Seen { get; private set; }

        public Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
            ConnectorExecutionContext context, CancellationToken ct = default)
        {
            Seen = context;
            return Task.FromResult(new OdooDiscoverySnapshot
            {
                SnapshotId = Guid.NewGuid(),
                OrganizationId = context.OrganizationId,
                ConnectorId = (context.ConnectorId ?? Guid.Empty).ToString(),
                Status = "success",
                DiscoveredAt = DateTimeOffset.UtcNow,
                SyncPlan = new OdooSyncPlanResponse
                {
                    OrganizationId = context.OrganizationId,
                    ConnectorId = (context.ConnectorId ?? Guid.Empty).ToString(),
                },
            });
        }

        public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult<OdooDiscoverySnapshot?>(null);

        public Task<OdooSyncPlanResponse?> GetSyncPlanAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult<OdooSyncPlanResponse?>(null);
    }

    /// <summary>
    /// The REAL <see cref="OdooConnectorController"/> over a <see cref="DefaultHttpContext"/> that
    /// carries exactly what a validated request carries: an authenticated principal with org and sub
    /// claims, the middleware request id, and a socket peer.
    /// </summary>
    private static OdooConnectorController BuildLegacyController(
        Guid connectorId,
        IOdooDiscoveryService discovery,
        string? requestId,
        IPAddress? remote)
    {
        var connectors = new RecordingOdooConnectorService
        {
            Connector = new ConnectorRecord
            {
                ConnectorId = connectorId,
                OrganizationId = OrgId,
                ConnectorType = "erp",
                SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
                AuthMethod = "api_key",
                TransportMode = "polling",
                PollingIntervalSec = 300,
                CredentialRef =
                    $"vault:secret/orqentra/development/organizations/{OrgId}/connectors/{connectorId}",
                Version = "17.0",
                Enabled = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            },
        };

        var controller = new OdooConnectorController(
            connectors, discovery, new RecordingOdooBackfillService(),
            NullLogger<OdooConnectorController>.Instance);

        var services = new ServiceCollection();
        services.AddSingleton<TenantOrganizationResolver>();

        var http = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            // Authenticated, with the two claims the controller reads. The authentication type is
            // what makes Identity.IsAuthenticated true, which TenantOrganizationResolver requires.
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("org", OrgId), new Claim("sub", ActorId)],
                authenticationType: "TestBearer")),
        };

        if (requestId is not null)
            http.Items[RequestIdMiddlewareKeys.RequestId] = requestId;
        http.Connection.RemoteIpAddress = remote;

        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext
        {
            HttpContext = http,
        };

        return controller;
    }
}
