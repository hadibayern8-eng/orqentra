using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Controllers;

/// <summary>
/// Odoo-specific connector management endpoints.
/// Every endpoint operates on the organization in the caller's validated JWT 'org' claim; the
/// client cannot name a different one.
/// Credentials are never returned in any response body.
///
/// LEGACY INSTANCE ADDRESSING — these routes carry NO connector id.
/// An organization may own several Odoo connector instances ("Odoo Lebanon", "Odoo UAE"), so a
/// route that names none is only unambiguous while exactly one exists. The rule, applied by
/// <see cref="OdooConnectorInstance"/> rather than by each action:
///
///   0 Odoo connectors → 404 NOT_FOUND                     (unchanged behaviour)
///   1 Odoo connector  → that instance                     (today's tenants keep working)
///   2+ Odoo connectors→ 409 AMBIGUOUS_CONNECTOR_INSTANCE  (NEVER an arbitrary pick)
///
/// The services underneath all accept an explicit connectorId; these routes simply have none to
/// pass. Instance-addressed execution routes are Phase C2 — they are deliberately NOT added here.
/// </summary>
[ApiController]
[Route("v1/connectors/odoo")]
// DEFAULT = READ, because this legacy controller mixes reads, execution and the single most
// sensitive write in the connector surface. Each non-read action names its own stricter policy.
[Authorize(Policy = ConnectorAuthorization.ReadPolicyName)]
public sealed class OdooConnectorController(
    IOdooConnectorService  odooService,
    IOdooDiscoveryService  discoveryService,
    IOdooBackfillService   backfillService) : ControllerBase
{
    /// <summary>
    /// Returns the non-secret Odoo config (URL, database, username, api_mode, detected state).
    /// Used by the frontend to pre-fill the Configure form.
    /// api_key is never returned.
    /// </summary>
    [HttpGet("config")]
    public async Task<IActionResult> GetConfig()
    {
        var orgId = RequireOrgId();
        var connectorId = await ResolveSoleInstanceAsync(orgId);
        var config = connectorId is { } id ? await odooService.GetConfigAsync(orgId, id) : null;
        if (config is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_CONFIGURED", "Odoo connector has not been configured yet")));

        return Ok(ResponseHelper.Ok(config, HttpContext));
    }

    /// <summary>Returns the Odoo connector record for the organization.</summary>
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var orgId = RequireOrgId();
        var connectorId = await ResolveSoleInstanceAsync(orgId);
        var connector = connectorId is { } id ? await odooService.GetConnectorAsync(orgId, id) : null;
        if (connector is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No Odoo connector registered for this organization")));

        return Ok(ResponseHelper.Ok(ConnectorResponse.From(connector), HttpContext));
    }

    /// <summary>
    /// Configures Odoo connection credentials.
    /// Non-secret fields (URL, database, username) are stored on the connector record.
    /// The API key goes to Vault — never written to the database or returned in responses.
    /// </summary>
    // MANAGE. This is the only route in the whole connector surface that WRITES CREDENTIAL
    // MATERIAL to Vault: it stores api_key and sets credential_ref, and it still owns the real
    // Odoo configuration path until the D5 cutover. Its runtime behaviour is untouched by D3D --
    // only who may call it changes.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("configure")]
    public async Task<IActionResult> Configure([FromBody] OdooConfigureRequest req)
    {
        var orgId = RequireOrgId();
        var connector = await odooService.ConfigureAsync(orgId, await RequireSoleInstanceAsync(orgId), req);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(connector), HttpContext));
    }

    /// <summary>
    /// Tests connectivity to the configured Odoo instance.
    /// Returns mock_mode=true when the connector has not been configured with a real API key.
    /// </summary>
    // OPERATE: resolves the stored credential and authenticates to the live Odoo instance.
    // It never returns the secret, but it lets a caller exercise a configured external identity.
    [Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
    [HttpPost("test-connection")]
    public async Task<IActionResult> TestConnection()
    {
        var orgId = RequireOrgId();
        var result = await odooService.TestConnectionAsync(orgId, await RequireSoleInstanceAsync(orgId));
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Triggers an immediate Odoo sync.
    /// Fetches sale.order records (or uses mock data when not yet configured with real credentials)
    /// and dispatches only new or changed records to orqentra-ingest.
    /// Returns sync_run_id, records_fetched, events_dispatched, duplicates_skipped, failed_records.
    /// </summary>
    // OPERATE: external fetch plus Kafka production plus ingestion-state movement.
    [Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
    [HttpPost("sync-now")]
    public async Task<IActionResult> SyncNow()
    {
        var orgId = RequireOrgId();
        var result = await odooService.SyncNowAsync(orgId, await RequireSoleInstanceAsync(orgId));
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Returns the most recent Odoo sync run history for the organization (up to 20 runs).
    /// </summary>
    [HttpGet("sync-history")]
    public async Task<IActionResult> SyncHistory()
    {
        var orgId = RequireOrgId();
        var connectorId = await ResolveSoleInstanceAsync(orgId);
        var runs = connectorId is { } id
            ? await odooService.GetSyncHistoryAsync(orgId, id)
            : Array.Empty<OdooSyncRun>();
        return Ok(ResponseHelper.Ok(runs, HttpContext));
    }

    /// <summary>
    /// Returns the latest persisted Odoo discovery snapshot for the organization.
    /// Returns 404 when discovery has never been run.
    /// </summary>
    [HttpGet("discovery")]
    public async Task<IActionResult> GetDiscovery()
    {
        var orgId = RequireOrgId();
        var soleId = await ResolveSoleInstanceAsync(orgId);
        var snapshot = soleId is { } sid ? await discoveryService.GetLatestSnapshotAsync(orgId, sid) : null;
        if (snapshot is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No discovery snapshot found — run discovery first")));

        return Ok(ResponseHelper.Ok(snapshot, HttpContext));
    }

    /// <summary>
    /// Runs Odoo discovery now, persists the snapshot, and returns the result.
    /// Authenticates with stored credentials — never exposes the API key in the response.
    /// </summary>
    // OPERATE: external enumeration that persists a discovery snapshot.
    [Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
    [HttpPost("discovery/run")]
    public async Task<IActionResult> RunDiscovery()
    {
        var orgId = RequireOrgId();
        var snapshot = await discoveryService.RunDiscoveryAsync(orgId, await RequireSoleInstanceAsync(orgId));
        return Ok(ResponseHelper.Ok(snapshot, HttpContext));
    }

    /// <summary>
    /// Returns the sync plan derived from the latest discovery snapshot.
    /// Returns 404 when discovery has never been run.
    /// </summary>
    [HttpGet("sync-plan")]
    public async Task<IActionResult> GetSyncPlan()
    {
        var orgId = RequireOrgId();
        var planId = await ResolveSoleInstanceAsync(orgId);
        var plan = planId is { } pid ? await discoveryService.GetSyncPlanAsync(orgId, pid) : null;
        if (plan is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No sync plan available — run discovery first")));

        return Ok(ResponseHelper.Ok(plan, HttpContext));
    }

    /// <summary>
    /// Runs a backfill / rebuild-events operation for the Odoo connector.
    /// Three modes (see OdooBackfillRequest.Mode for full description):
    ///   rebuild_missing_events — check ClickHouse, republish only missing events (safe default)
    ///   force_republish        — republish all records regardless of ClickHouse state
    ///   reset_sync_state       — clear dedup tables so next sync re-ingests everything
    /// Credentials are never returned. Audit log entry is written before the operation starts.
    /// </summary>
    // MANAGE: same unbounded republish and dedup-reset reasoning as the generic route.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("backfill")]
    public async Task<IActionResult> Backfill([FromBody] OdooBackfillRequest request)
    {
        var orgId = RequireOrgId();

        var actorUserId = HttpContext.User.FindFirst("sub")?.Value;

        try
        {
            // connectorId is null: this legacy route carries no connector id, so the service
            // resolves the organization's SOLE Odoo connector and fails with
            // AMBIGUOUS_CONNECTOR_INSTANCE when there are several. See the class-level note.
            var result = await backfillService.RunBackfillAsync(
                orgId, await RequireSoleInstanceAsync(orgId), request, actorUserId);
            return Ok(ResponseHelper.Ok(result, HttpContext));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", ex.Message)));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_MODE", ex.Message)));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("BACKFILL_FAILED", ex.Message)));
        }
    }

    // The organization comes from the validated token and nowhere else.
    // See TenantOrganizationResolver.
    private string RequireOrgId() => HttpContext.RequireOrganizationId();

    // ── LEGACY SOLE-INSTANCE RESOLUTION ───────────────────────────────────────
    // These two helpers are the ONLY sanctioned way to reach sole-instance behaviour, and they
    // exist only because these particular routes carry no connector id. Every service call above
    // passes a CONCRETE Guid; none of them is nullable. That is deliberate — a future generic
    // route, the adapter, or the scheduler cannot slip into "the organization's Odoo connector" by
    // omitting an argument, because there is no argument to omit.
    //
    // Both raise AmbiguousConnectorInstanceException (→ 409 AMBIGUOUS_CONNECTOR_INSTANCE) when the
    // organization owns several Odoo connectors. Neither ever picks one.

    /// <summary>
    /// Sole Odoo connector id, or null when the organization owns none — for routes whose current
    /// behaviour tolerates absence (NOT_CONFIGURED, an empty history list, a 404 body they build
    /// themselves).
    /// </summary>
    private Task<Guid?> ResolveSoleInstanceAsync(string organizationId)
        => odooService.TryResolveSoleConnectorIdAsync(organizationId, HttpContext.RequestAborted);

    /// <summary>
    /// Sole Odoo connector id, throwing KeyNotFoundException (→ 404) when the organization owns
    /// none — for routes that already 404 in that case.
    /// </summary>
    private Task<Guid> RequireSoleInstanceAsync(string organizationId)
        => odooService.RequireSoleConnectorIdAsync(organizationId, HttpContext.RequestAborted);
}
