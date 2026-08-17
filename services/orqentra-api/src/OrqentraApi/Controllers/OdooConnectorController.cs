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
/// </summary>
[ApiController]
[Route("v1/connectors/odoo")]
[Authorize]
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
        var config = await odooService.GetConfigAsync(orgId);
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
        var connector = await odooService.GetConnectorAsync(orgId);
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
    [HttpPost("configure")]
    public async Task<IActionResult> Configure([FromBody] OdooConfigureRequest req)
    {
        var orgId = RequireOrgId();
        var connector = await odooService.ConfigureAsync(orgId, req);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(connector), HttpContext));
    }

    /// <summary>
    /// Tests connectivity to the configured Odoo instance.
    /// Returns mock_mode=true when the connector has not been configured with a real API key.
    /// </summary>
    [HttpPost("test-connection")]
    public async Task<IActionResult> TestConnection()
    {
        var orgId = RequireOrgId();
        var result = await odooService.TestConnectionAsync(orgId);
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Triggers an immediate Odoo sync.
    /// Fetches sale.order records (or uses mock data when not yet configured with real credentials)
    /// and dispatches only new or changed records to orqentra-ingest.
    /// Returns sync_run_id, records_fetched, events_dispatched, duplicates_skipped, failed_records.
    /// </summary>
    [HttpPost("sync-now")]
    public async Task<IActionResult> SyncNow()
    {
        var orgId = RequireOrgId();
        var result = await odooService.SyncNowAsync(orgId);
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Returns the most recent Odoo sync run history for the organization (up to 20 runs).
    /// </summary>
    [HttpGet("sync-history")]
    public async Task<IActionResult> SyncHistory()
    {
        var orgId = RequireOrgId();
        var runs = await odooService.GetSyncHistoryAsync(orgId);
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
        var snapshot = await discoveryService.GetLatestSnapshotAsync(orgId);
        if (snapshot is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No discovery snapshot found — run discovery first")));

        return Ok(ResponseHelper.Ok(snapshot, HttpContext));
    }

    /// <summary>
    /// Runs Odoo discovery now, persists the snapshot, and returns the result.
    /// Authenticates with stored credentials — never exposes the API key in the response.
    /// </summary>
    [HttpPost("discovery/run")]
    public async Task<IActionResult> RunDiscovery()
    {
        var orgId = RequireOrgId();
        var snapshot = await discoveryService.RunDiscoveryAsync(orgId);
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
        var plan = await discoveryService.GetSyncPlanAsync(orgId);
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
    [HttpPost("backfill")]
    public async Task<IActionResult> Backfill([FromBody] OdooBackfillRequest request)
    {
        var orgId = RequireOrgId();

        var actorUserId = HttpContext.User.FindFirst("sub")?.Value;

        try
        {
            var result = await backfillService.RunBackfillAsync(orgId, request, actorUserId);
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
}
