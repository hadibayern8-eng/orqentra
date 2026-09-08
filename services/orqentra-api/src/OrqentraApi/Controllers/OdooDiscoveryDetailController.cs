using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Controllers;

/// <summary>
/// The Odoo-specific discovery-DETAIL route (Phase C+1-C2):
/// <c>GET /v1/connectors/{connectorId}/odoo/discovery-detail</c>.
///
/// DELIBERATELY A SEPARATE CONTROLLER FROM <see cref="ConnectorReadController"/>. The "odoo" path
/// segment selects the SOURCE-SPECIFIC CONTRACT — not the connector instance, which
/// <c>{connectorId}</c> alone still does — and the C+1 architecture review explicitly rejected a
/// generic "detail provider" abstraction: there is no <c>IConnectorDiscoveryDetailProvider</c> and
/// none is approved. A future second adapter that needs its own source-specific discovery detail
/// gets its own strongly typed route under its own namespace, reviewed on its own; it never shares
/// this type or this controller. Keeping this one Odoo-only action on its own controller means
/// <see cref="ConnectorReadController"/> stays permanently source-agnostic — no Odoo compile-time
/// dependency ever enters that class — rather than a generic controller carrying one action that is
/// always, by design, Odoo-specific.
///
/// RESOLUTION ORDER:
///     validated JWT → organization
///       → connector loaded by (connectorId, organization)         ← tenant scope FIRST
///       → not found → 404 NOT_FOUND
///       → persisted source_system verified EXACTLY "odoo" (ordinal, no normalization, no
///         fallback) → anything else → 404 NOT_FOUND (this Odoo-shaped resource does not exist
///         for this connector — not 409 UNSUPPORTED_CONNECTOR_SOURCE, which answers a different
///         question: "does ANY adapter recognize this source_system at all", not "is this
///         specifically an Odoo connector")
///       → latest persisted Odoo snapshot read for that exact connector
///       → no snapshot → 404 NOT_FOUND
///       → map to the four approved fields
///
/// Never resolves a sole Odoo instance, never calls Odoo, never contacts Vault. A pure PostgreSQL
/// read via <see cref="IOdooDiscoveryRepository"/> directly — the same smallest-reuse-boundary
/// reasoning <c>OdooDiscoveryReadProvider</c> uses, not <see cref="IOdooDiscoveryService"/>, since
/// tenant ownership is already proven by the connector lookup above.
/// </summary>
[ApiController]
[Route("v1/connectors")]
[Authorize(Policy = ConnectorAuthorization.ReadPolicyName)]
public sealed class OdooDiscoveryDetailController(
    IConnectorService connectors,
    IOdooDiscoveryRepository discoveryRepository) : ControllerBase
{
    [HttpGet("{connectorId:guid}/odoo/discovery-detail")]
    public async Task<IActionResult> OdooDiscoveryDetail(Guid connectorId)
    {
        var organizationId = HttpContext.RequireOrganizationId();

        var connector = await connectors.GetByIdAsync(
            connectorId, organizationId, HttpContext.RequestAborted);

        if (connector is null)
        {
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {connectorId} not found")));
        }

        // The "odoo" path segment selects the Odoo-specific contract; a same-tenant connector whose
        // persisted source_system is anything else does not have this resource in this shape. Same
        // message as "connector not found" — a same-tenant, wrong-source connector must not be
        // distinguishable from a nonexistent one any more than a cross-tenant connector is.
        if (!string.Equals(
                connector.SourceSystem, OdooConnectorAdapter.OdooSourceSystem, StringComparison.Ordinal))
        {
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {connectorId} not found")));
        }

        var snapshot = await discoveryRepository.GetLatestSnapshotAsync(
            organizationId, connectorId, HttpContext.RequestAborted);

        if (snapshot is null)
        {
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No discovery snapshot found for this connector.")));
        }

        return Ok(ResponseHelper.Ok(
            new OdooDiscoveryDetailResponse(
                snapshot.OdooVersion, snapshot.ApiMode, snapshot.Timezone, snapshot.DateFormat),
            HttpContext));
    }
}
