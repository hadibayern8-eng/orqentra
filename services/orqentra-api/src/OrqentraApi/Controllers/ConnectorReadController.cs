using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Controllers;

/// <summary>
/// Generic, SOURCE-AGNOSTIC connector READS — connector-ID-addressed, so an organization with more
/// than one instance of a source system is never forced through source-wide "sole instance"
/// resolution the way the legacy <c>/v1/connectors/odoo/*</c> reads are.
///
/// Separate from <see cref="ConnectorExecutionController"/> (mutating) and
/// <see cref="ConnectorsController"/> (control plane) for the same reason those two are already
/// separate: a read surface is its own responsibility, and folding it into either would make that
/// file the place everything connector-shaped accumulates.
///
/// THE THREE IDENTITIES, AND WHO CHOOSES THEM — identical rule to
/// <see cref="ConnectorExecutionController"/>:
///   organization_id  TENANT       — from the validated JWT. The client never supplies it.
///   connector_id     INSTANCE     — from the ROUTE. This is the only thing the client chooses.
///   source_system    ADAPTER      — read from the persisted connector row. Never from the request.
///
/// RESOLUTION ORDER IS THE SECURITY PROPERTY, with one extra step reads alone need:
///     validated JWT → organization
///       → connector loaded by (connectorId, organization)           ← tenant scope FIRST
///       → that connector's persisted source_system
///       → does ANY adapter exist for that source_system at all?     ← 409 if not (source support)
///       → does a HISTORY-READ provider exist for that source_system?← 422 if not (read support)
///       → provider.GetHistoryAsync(...)
///
/// The ADAPTER registry — never the history-provider registry — is the authority for whether a
/// source_system is supported at all. A source_system no adapter recognizes is a configuration
/// problem (409 UNSUPPORTED_CONNECTOR_SOURCE); a source_system whose adapter simply has no
/// history-read surface yet is a capability gap on an otherwise valid connector (422
/// CONNECTOR_OPERATION_NOT_SUPPORTED). Conflating the two registries would make a missing history
/// provider look like a missing connector.
///
/// A cross-tenant connector id is indistinguishable from a nonexistent one — both 404 NOT_FOUND —
/// and NOTHING below that check runs: no adapter lookup, no history-provider lookup, no read.
///
/// C+1-C2 adds a second read: <c>GET /v1/connectors/{connectorId}/discovery</c>, a READ of the
/// latest PERSISTED discovery snapshot — it never runs discovery. That stays
/// <c>POST /v1/connectors/{connectorId}/discovery</c> on <see cref="ConnectorExecutionController"/>,
/// unchanged; the two coexist on the same path because HTTP method and controller both differ.
/// Neither read here replaces <c>GET /v1/connectors/odoo/sync-history</c> or
/// <c>GET /v1/connectors/odoo/discovery</c>, which remain live, unchanged, and sole-instance
/// addressed until the frontend cutover (C+1-D) and a separately approved retirement.
///
/// The Odoo-specific discovery-DETAIL route (<c>GET /v1/connectors/{connectorId}/odoo/discovery-detail</c>)
/// deliberately does NOT live here — see <see cref="OdooDiscoveryDetailController"/>. That route is
/// Odoo-only by design (its own path names "odoo"), so keeping it on a separate, Odoo-aware
/// controller keeps this controller's shared resolution logic permanently source-agnostic rather
/// than adding a compile-time Odoo dependency to a generic class.
/// </summary>
[ApiController]
[Route("v1/connectors")]
[Authorize(Policy = ConnectorAuthorization.ReadPolicyName)]
public sealed class ConnectorReadController(
    IConnectorService connectors,
    IConnectorAdapterResolver adapters,
    IConnectorHistoryProviderResolver historyProviders,
    IConnectorDiscoveryReadProviderResolver discoveryProviders) : ControllerBase
{
    /// <summary>
    /// Cursor-paginated synchronization history for exactly this connector instance.
    ///
    /// <paramref name="limit"/> and <paramref name="cursor"/> are bound as plain strings —
    /// deliberately NOT <c>int?</c> — so a non-numeric <c>limit</c> reaches this method's own
    /// validation instead of ASP.NET's automatic model-state 400. The public contract for every
    /// malformed input, numeric or not, is 422 VALIDATION_ERROR.
    /// </summary>
    [HttpGet("{connectorId:guid}/sync-history")]
    public async Task<IActionResult> SyncHistory(
        Guid connectorId, [FromQuery] string? limit, [FromQuery] string? cursor)
    {
        if (!TryParseLimit(limit, out var effectiveLimit, out var limitError))
        {
            return UnprocessableEntity(ResponseHelper.Error(HttpContext,
                new ApiError("VALIDATION_ERROR", limitError!)));
        }

        ConnectorHistoryCursor? decodedCursor = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            try
            {
                decodedCursor = ConnectorHistoryCursorCodec.Decode(cursor);
            }
            catch (ConnectorHistoryCursorException)
            {
                // Never leak codec internals (version, raw payload, which check failed) — the
                // cursor is opaque to the caller by design.
                return UnprocessableEntity(ResponseHelper.Error(HttpContext,
                    new ApiError("VALIDATION_ERROR", "The pagination cursor is invalid or expired.")));
            }
        }

        var organizationId = HttpContext.RequireOrganizationId();

        // 1. (connectorId, organizationId) together. Never a global lookup + ownership check.
        var connector = await connectors.GetByIdAsync(
            connectorId, organizationId, HttpContext.RequestAborted);

        if (connector is null)
        {
            // Cross-tenant and non-existent are the same answer, matching every other connector route.
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {connectorId} not found")));
        }

        // 2. Source support comes from the ADAPTER registry, never the history-provider registry —
        //    see the class-level doc comment for why the two must not be conflated.
        if (!adapters.Supports(connector.SourceSystem))
        {
            return Conflict(ResponseHelper.Error(HttpContext,
                new ApiError("UNSUPPORTED_CONNECTOR_SOURCE",
                    $"No connector adapter is registered for source_system " +
                    $"'{connector.SourceSystem}'.")));
        }

        // 3. The adapter exists; does it expose a history-read surface? Absence is a legitimate
        //    capability gap on an otherwise valid, supported connector — not a missing connector.
        if (!historyProviders.TryResolve(connector.SourceSystem, out var provider) || provider is null)
        {
            return UnprocessableEntity(ResponseHelper.Error(HttpContext,
                new ApiError("CONNECTOR_OPERATION_NOT_SUPPORTED",
                    $"Connector '{connector.SourceSystem}' does not support sync-history reads.")));
        }

        var context = ConnectorExecutionContext.ForOrganization(organizationId, connectorId: connectorId);
        var query = new ConnectorHistoryQuery { Limit = effectiveLimit, Cursor = decodedCursor };

        var page = await provider.GetHistoryAsync(context, query, HttpContext.RequestAborted);

        var pagination = new ApiPagination(
            Total: null,
            Limit: effectiveLimit,
            Cursor: page.NextCursor is { } next ? ConnectorHistoryCursorCodec.Encode(next) : null,
            HasMore: page.HasMore);

        return Ok(ResponseHelper.Paginated(page.Items, HttpContext, pagination));
    }

    /// <summary>
    /// A READ of the most recently PERSISTED discovery snapshot for exactly this connector
    /// instance. Does not run discovery — <c>POST /v1/connectors/{connectorId}/discovery</c> on
    /// <see cref="ConnectorExecutionController"/> remains the execution operation, unchanged.
    ///
    /// No snapshot has ever been persisted for this connector → 404 <c>NOT_FOUND</c>. There is no
    /// synthetic "never run" status — a response body exists only when a snapshot actually exists,
    /// per <see cref="IConnectorDiscoveryReadProvider"/>'s contract.
    /// </summary>
    [HttpGet("{connectorId:guid}/discovery")]
    public async Task<IActionResult> Discovery(Guid connectorId)
    {
        var organizationId = HttpContext.RequireOrganizationId();

        // 1. (connectorId, organizationId) together. Never a global lookup + ownership check.
        var connector = await connectors.GetByIdAsync(
            connectorId, organizationId, HttpContext.RequestAborted);

        if (connector is null)
        {
            // Cross-tenant and non-existent are the same answer, matching every other connector route.
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {connectorId} not found")));
        }

        // 2. Source support comes from the ADAPTER registry, never the discovery-read-provider
        //    registry — same reasoning as SyncHistory above.
        if (!adapters.Supports(connector.SourceSystem))
        {
            return Conflict(ResponseHelper.Error(HttpContext,
                new ApiError("UNSUPPORTED_CONNECTOR_SOURCE",
                    $"No connector adapter is registered for source_system " +
                    $"'{connector.SourceSystem}'.")));
        }

        // 3. The adapter exists; does it expose a discovery-read surface? Absence is a legitimate
        //    capability gap on an otherwise valid, supported connector — not a missing connector.
        if (!discoveryProviders.TryResolve(connector.SourceSystem, out var provider) || provider is null)
        {
            return UnprocessableEntity(ResponseHelper.Error(HttpContext,
                new ApiError("CONNECTOR_OPERATION_NOT_SUPPORTED",
                    $"Connector '{connector.SourceSystem}' does not support discovery reads.")));
        }

        var context = ConnectorExecutionContext.ForOrganization(organizationId, connectorId: connectorId);
        var snapshot = await provider.GetLatestSnapshotAsync(context, HttpContext.RequestAborted);

        if (snapshot is null)
        {
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No discovery snapshot found for this connector.")));
        }

        return Ok(ResponseHelper.Ok(snapshot, HttpContext));
    }

    /// <summary>
    /// Absent → the frozen default (20). Present → must parse as a plain base-10 integer in
    /// [1, <see cref="ConnectorHistoryQuery.MaxLimit"/>]; anything else (non-numeric, zero, negative,
    /// over the maximum) is 422 VALIDATION_ERROR, never a silently clamped value.
    /// </summary>
    private static bool TryParseLimit(string? raw, out int limit, out string? error)
    {
        if (string.IsNullOrEmpty(raw))
        {
            limit = ConnectorHistoryQuery.DefaultLimit;
            error = null;
            return true;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit)
            || limit < 1 || limit > ConnectorHistoryQuery.MaxLimit)
        {
            limit = 0;
            error = $"limit must be an integer between 1 and {ConnectorHistoryQuery.MaxLimit}.";
            return false;
        }

        error = null;
        return true;
    }
}
