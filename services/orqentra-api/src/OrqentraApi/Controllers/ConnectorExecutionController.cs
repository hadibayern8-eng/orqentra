using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Controllers;

/// <summary>
/// Generic, SOURCE-AGNOSTIC connector execution — the first API surface that actually runs adapter
/// operations.
///
/// Separate from ConnectorsController on purpose: that controller is the connector control plane
/// (list, register, update, enable/disable, health, capabilities). Four mutating execution
/// operations belong to a different responsibility, and keeping them apart means neither file
/// becomes the place everything connector-shaped is added. The HTTP surface is unchanged by the
/// split — every route still lives under /v1/connectors/{connectorId}/.
///
/// THE THREE IDENTITIES, AND WHO CHOOSES THEM
///   organization_id  TENANT       — from the validated JWT. The client never supplies it.
///   connector_id     INSTANCE     — from the ROUTE. This is the only thing the client chooses.
///   source_system    ADAPTER      — read from the persisted connector row. Never from the request.
///
/// RESOLUTION ORDER IS THE SECURITY PROPERTY
///     validated JWT → organization
///       → connector loaded by (connectorId, organization)      ← tenant scope FIRST
///       → that connector's persisted source_system
///       → adapter from the resolver
///       → ConnectorExecutionContext(org, connectorId, actor)
///       → adapter operation
///
/// The inverse — resolve an adapter, or look a connector up globally, before proving ownership —
/// would leak the existence, source system and capabilities of another tenant's connector. A
/// connector owned by another organization is indistinguishable from one that does not exist: both
/// are 404 NOT_FOUND, and NOTHING runs afterwards. No adapter is constructed, no credential is
/// read, no state is touched.
///
/// There is deliberately no `if (source_system == "odoo")` anywhere here. Dispatch belongs to
/// IConnectorAdapterResolver, which is what makes these routes work unchanged for a second
/// connector.
///
/// NOT IN THIS PHASE: a generic configure route (connector configuration schemas differ too much
/// between source systems to force into one DTO yet), and any frontend wiring.
/// </summary>
[ApiController]
[Route("v1/connectors")]
// DEFAULT = OPERATE. Every action here causes external activity with the organization's stored
// credential, so none of them was ever a read. Backfill overrides to ConnectorManage.
//
// ATTRIBUTES ARE ADDITIVE and the role sets are NESTED (Manage subset of Operate subset of Read),
// so an override is always the stricter of the two and the effective policy is exactly the one
// named on the action.
[Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
public sealed class ConnectorExecutionController(
    IConnectorService connectors,
    IConnectorAdapterResolver adapters) : ControllerBase
{
    /// <summary>
    /// Validates the connector's configured credentials and reachability. Produces no events.
    /// Credentials are NOT accepted here — this tests what that instance already has stored, so
    /// two Odoo instances test their own credential references and never each other's.
    /// </summary>
    [HttpPost("{connectorId:guid}/test-connection")]
    public async Task<IActionResult> TestConnection(Guid connectorId)
    {
        var resolved = await ResolveAsync(connectorId);
        if (resolved.Failure is not null) return resolved.Failure;

        var outcome = await resolved.Adapter!.TestConnectionAsync(
            BuildContext(connectorId), HttpContext.RequestAborted);

        return Ok(ResponseHelper.Ok(
            ConnectorTestConnectionResponse.From(
                connectorId, resolved.Connector!.SourceSystem, outcome),
            HttpContext));
    }

    /// <summary>
    /// Enumerates what exists on this instance's source system and persists the result against
    /// THIS connector. Discovery for one instance never alters another's discovery state.
    /// </summary>
    [HttpPost("{connectorId:guid}/discovery")]
    public async Task<IActionResult> Discovery(Guid connectorId)
    {
        var resolved = await ResolveAsync(connectorId);
        if (resolved.Failure is not null) return resolved.Failure;

        var outcome = await resolved.Adapter!.DiscoverAsync(
            BuildContext(connectorId), HttpContext.RequestAborted);

        return Ok(ResponseHelper.Ok(
            ConnectorDiscoveryResponse.From(
                connectorId, resolved.Connector!.SourceSystem, outcome),
            HttpContext));
    }

    /// <summary>
    /// Runs a sync for this instance, publishing raw events through the ingest boundary.
    ///
    /// Takes no body. The generic sync contract's only field is the trigger, and an API-invoked
    /// sync is by definition Manual — "scheduled" belongs to the background poller and must not be
    /// something a client can claim, since sync history uses it to distinguish automated runs from
    /// user-initiated ones.
    ///
    /// The adapter delegates to the existing service, so that service's per-connector overlap guard
    /// and atomic idempotency claim still apply — this route adds no path around them.
    /// </summary>
    [HttpPost("{connectorId:guid}/sync")]
    public async Task<IActionResult> Sync(Guid connectorId)
    {
        var resolved = await ResolveAsync(connectorId);
        if (resolved.Failure is not null) return resolved.Failure;

        var outcome = await resolved.Adapter!.SyncAsync(
            BuildContext(connectorId),
            new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual },
            HttpContext.RequestAborted);

        return Ok(ResponseHelper.Ok(
            ConnectorSyncResponse.From(connectorId, resolved.Connector!.SourceSystem, outcome),
            HttpContext));
    }

    /// <summary>
    /// Re-derives or repairs previously ingested history for this instance.
    ///
    /// Expensive and audit-sensitive, so: the actor is taken from the authenticated principal and
    /// never from the request, force_republish still requires its explicit confirmation flag, and
    /// the connector is the one named in the route.
    /// </summary>
    // MANAGE, not Operate. force_republish re-fetches and republishes every record regardless of
    // dedup state, and reset_sync_state clears the dedup tables so the next sync re-ingests
    // everything. Both are unbounded-volume, cost-bearing and downstream-visible. The
    // confirm_force_republish flag is caller-supplied and is not an authorization control.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("{connectorId:guid}/backfill")]
    public async Task<IActionResult> Backfill(
        Guid connectorId, [FromBody] ConnectorBackfillRequestDto? request)
    {
        var resolved = await ResolveAsync(connectorId);
        if (resolved.Failure is not null) return resolved.Failure;

        // An unknown mode throws ArgumentException -> 400 BAD_REQUEST rather than defaulting.
        var contract = (request ?? new ConnectorBackfillRequestDto()).ToContract();

        var outcome = await resolved.Adapter!.BackfillAsync(
            BuildContext(connectorId), contract, HttpContext.RequestAborted);

        return Ok(ResponseHelper.Ok(
            ConnectorBackfillResponse.From(connectorId, resolved.Connector!.SourceSystem, outcome),
            HttpContext));
    }

    // ── resolution ────────────────────────────────────────────────────────────

    private readonly record struct Resolution(
        ConnectorRecord? Connector, IConnectorAdapter? Adapter, IActionResult? Failure);

    /// <summary>
    /// Tenant lookup FIRST, then adapter resolution — never the other way round. Returns a failure
    /// result instead of throwing for the two expected control-plane conditions, so neither becomes
    /// an unhandled exception with a misleading status.
    ///
    /// Every rejection path here returns BEFORE any adapter is obtained, so a refused request
    /// performs no execution, reads no credential, and writes no state.
    /// </summary>
    private async Task<Resolution> ResolveAsync(Guid connectorId)
    {
        var organizationId = HttpContext.RequireOrganizationId();

        // 1. (connectorId, organizationId) together. Never a global lookup + ownership check.
        var connector = await connectors.GetByIdAsync(
            connectorId, organizationId, HttpContext.RequestAborted);

        if (connector is null)
        {
            // Cross-tenant and non-existent are the same answer, matching GET /v1/connectors/{id}.
            return new Resolution(null, null, NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {connectorId} not found"))));
        }

        // 2. Adapter comes from the PERSISTED source system of a connector we now know this
        //    organization owns.
        if (!adapters.TryResolve(connector.SourceSystem, out var adapter) || adapter is null)
        {
            return new Resolution(connector, null, Conflict(ResponseHelper.Error(HttpContext,
                new ApiError("UNSUPPORTED_CONNECTOR_SOURCE",
                    $"No connector adapter is registered for source_system " +
                    $"'{connector.SourceSystem}'. The connector record is unchanged and remains " +
                    "readable; it cannot be executed until a matching adapter is registered."))));
        }

        return new Resolution(connector, adapter, null);
    }

    /// <summary>
    /// Built entirely from trusted server-side state. Every field has exactly one source and none
    /// of them is the request body:
    ///   OrganizationId — validated JWT 'org' claim (see TenantOrganizationResolver)
    ///   ConnectorId    — the route
    ///   ActorUserId    — the authenticated principal's 'sub' claim, for backfill audit attribution
    ///
    /// A client-supplied actor id is never accepted; attribution that a caller can choose is not
    /// attribution.
    /// </summary>
    private ConnectorExecutionContext BuildContext(Guid connectorId)
        => ConnectorExecutionContext.ForOrganization(
            HttpContext.RequireOrganizationId(),
            connectorId: connectorId,
            actorUserId: HttpContext.User.FindFirst("sub")?.Value,
            provenance: BuildProvenance());

    /// <summary>
    /// WHERE HttpContext ENDS. Descriptive audit metadata is turned into a plain value here and
    /// nothing below this controller sees a request object.
    ///
    /// REQUEST ID is the middleware's, which is also what the response envelope and the
    /// <c>X-Request-ID</c> response header return — so an audit row correlates with what the client
    /// actually saw. <c>HttpContext.TraceIdentifier</c> is deliberately NOT used: it is a different
    /// value the caller never receives.
    ///
    /// IP ADDRESS is the immediate socket peer. <c>X-Forwarded-For</c>, <c>Forwarded</c> and
    /// <c>X-Real-IP</c> are deliberately NOT read: no trusted ForwardedHeaders configuration exists
    /// in this service, so honouring them would let any caller assert its own address into the
    /// permanent audit trail. LIMITATION, recorded rather than hidden: behind an unconfigured
    /// gateway this records the gateway, not an asserted end client.
    ///
    /// A dual-stack socket reports IPv4 peers as IPv4-mapped IPv6 (::ffff:10.0.0.1); mapping those
    /// back keeps one address in one form. Null stays null — audit_log.ip_address is nullable and a
    /// sentinel would be unqueryable as an address.
    /// </summary>
    private ConnectorRequestProvenance BuildProvenance()
    {
        var remote = HttpContext.Connection.RemoteIpAddress;
        if (remote is not null && remote.IsIPv4MappedToIPv6)
            remote = remote.MapToIPv4();

        return new ConnectorRequestProvenance(
            HttpContext.Items[RequestIdMiddlewareKeys.RequestId] as string,
            remote?.ToString());
    }
}
