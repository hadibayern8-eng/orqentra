using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Middleware;

namespace OrqentraApi.Controllers;

/// <summary>
/// Odoo-specific connector management endpoints.
/// All endpoints accept JWT org claim (production) or ?organization_id= query param (local dev).
/// Credentials are never returned in any response body.
/// </summary>
[ApiController]
[Route("v1/connectors/odoo")]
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
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> GetConfig([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var config = await odooService.GetConfigAsync(orgId);
        if (config is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_CONFIGURED", "Odoo connector has not been configured yet")));

        return Ok(ResponseHelper.Ok(config, HttpContext));
    }

    /// <summary>Returns the Odoo connector record for the organization.</summary>
    [HttpGet]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> Get([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var connector = await odooService.GetConnectorAsync(orgId);
        if (connector is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", "No Odoo connector registered for this organization")));

        return Ok(ResponseHelper.Ok(ConnectorResponse.From(connector), HttpContext));
    }

    /// <summary>
    /// Configures Odoo connection credentials.
    /// Non-secret fields (URL, database, username) are stored on the connector record.
    /// The API key is kept in-memory only — never written to the database or returned in responses.
    /// </summary>
    [HttpPost("configure")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> Configure(
        [FromQuery] string? organization_id,
        [FromBody] OdooConfigureRequest req)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var connector = await odooService.ConfigureAsync(orgId, req);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(connector), HttpContext));
    }

    /// <summary>
    /// Tests connectivity to the configured Odoo instance.
    /// Returns mock_mode=true when the connector has not been configured with a real API key.
    /// </summary>
    [HttpPost("test-connection")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> TestConnection([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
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
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> SyncNow([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var result = await odooService.SyncNowAsync(orgId);
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Returns the most recent Odoo sync run history for the organization (up to 20 runs).
    /// </summary>
    [HttpGet("sync-history")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> SyncHistory([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var runs = await odooService.GetSyncHistoryAsync(orgId);
        return Ok(ResponseHelper.Ok(runs, HttpContext));
    }

    /// <summary>
    /// Returns the latest persisted Odoo discovery snapshot for the organization.
    /// Returns 404 when discovery has never been run.
    /// </summary>
    [HttpGet("discovery")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> GetDiscovery([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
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
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> RunDiscovery([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var snapshot = await discoveryService.RunDiscoveryAsync(orgId);
        return Ok(ResponseHelper.Ok(snapshot, HttpContext));
    }

    /// <summary>
    /// Returns the sync plan derived from the latest discovery snapshot.
    /// Returns 404 when discovery has never been run.
    /// </summary>
    [HttpGet("sync-plan")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> GetSyncPlan([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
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
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> Backfill(
        [FromQuery] string? organization_id,
        [FromBody] OdooBackfillRequest request)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;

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

    // Delegates to the single authoritative implementation. An authenticated caller's org
    // claim always wins; the query parameter is honoured only in the transitional
    // development mode. See TenantOrganizationResolver.
    private string? ResolveOrgId(string? queryParamOrgId)
        => HttpContext.ResolveOrganizationId(queryParamOrgId);
}
