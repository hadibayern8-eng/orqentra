using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Events;
using OrqentraApi.Middleware;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/connectors")]
public sealed class ConnectorsController(
    IConnectorService connectors,
    IEventRepository eventRepository,
    IOdooSyncHistoryRepository syncHistory) : ControllerBase
{
    /// <summary>
    /// Returns all connectors for the organization.
    /// Organization is resolved from the JWT 'org' claim when a Bearer token is present.
    /// In Development/local environments pass <c>?organization_id=&lt;org&gt;</c> instead.
    /// events_ingested_today is computed from ClickHouse (actual stored events) — not the
    /// PostgreSQL running counter, which counted dispatched records rather than stored events.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> List([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required — pass a JWT Bearer token with an 'org' claim or supply ?organization_id= as a query parameter")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;

        var ct = HttpContext.RequestAborted;

        // Run all data-source queries concurrently.
        var recordsTask       = connectors.ListAsync(orgId, ct);
        var eventCountTask    = eventRepository.CountTodayGroupedByConnectorAsync(orgId, ct);
        var syncTotalsTask    = syncHistory.GetTodaySyncTotalsGroupedAsync(orgId, ct);
        var lastIngestedTask  = eventRepository.GetLastIngestionTimeGroupedByConnectorAsync(orgId, ct);

        await Task.WhenAll(recordsTask, eventCountTask, syncTotalsTask, lastIngestedTask);

        var records      = recordsTask.Result;
        var eventCounts  = eventCountTask.Result;
        var syncTotals   = syncTotalsTask.Result;
        var lastIngested = lastIngestedTask.Result;

        var result = records.Select(r =>
        {
            var response = ConnectorResponse.From(r);
            var cidStr   = r.ConnectorId.ToString();

            // events_ingested_today: count from ClickHouse by ingestion_time (UTC today).
            response.Health.EventsIngestedToday    = eventCounts.TryGetValue(cidStr, out var ec) ? ec : 0;
            response.Health.TimezoneUsedForToday   = "UTC";
            response.Health.LastEventIngestedAt    = lastIngested.TryGetValue(cidStr, out var li) ? li : null;

            // Sync activity metrics from Odoo sync history.
            if (syncTotals.TryGetValue(r.ConnectorId, out var totals))
            {
                response.Health.RecordsFetchedToday    = totals.RecordsFetchedToday;
                response.Health.DuplicatesSkippedToday = totals.DuplicatesSkippedToday;
            }

            return response;
        }).ToList();

        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    [HttpPost]
    public async Task<IActionResult> Register([FromBody] RegisterConnectorRequest req)
    {
        var orgId = RequireOrgId();
        var record = await connectors.RegisterAsync(orgId, req);
        return StatusCode(StatusCodes.Status201Created,
            ResponseHelper.Created(ConnectorResponse.From(record), HttpContext));
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> GetById(Guid id, [FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var record = await connectors.GetByIdAsync(id, orgId);
        if (record is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {id} not found")));
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateConnectorRequest req)
    {
        var orgId = RequireOrgId();
        var record = await connectors.UpdateAsync(id, orgId, req);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    [HttpPost("{id:guid}/enable")]
    public async Task<IActionResult> Enable(Guid id)
    {
        var orgId = RequireOrgId();
        var record = await connectors.EnableAsync(id, orgId);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    [HttpPost("{id:guid}/disable")]
    public async Task<IActionResult> Disable(Guid id)
    {
        var orgId = RequireOrgId();
        var record = await connectors.DisableAsync(id, orgId);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    [HttpPost("{id:guid}/test")]
    public async Task<IActionResult> Test(Guid id)
    {
        var orgId = RequireOrgId();
        var result = await connectors.TestConnectionAsync(id, orgId);
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    [HttpGet("{id:guid}/health")]
    public async Task<IActionResult> GetHealth(Guid id)
    {
        var orgId = RequireOrgId();
        var health = await connectors.GetHealthAsync(id, orgId);
        return Ok(ResponseHelper.Ok(health, HttpContext));
    }

    [HttpGet("{id:guid}/logs")]
    public async Task<IActionResult> GetLogs(Guid id, [FromQuery] int limit = 50)
    {
        var orgId = RequireOrgId();
        var logs = await connectors.GetLogsAsync(id, orgId, Math.Clamp(limit, 1, 200));
        return Ok(ResponseHelper.Ok(logs, HttpContext));
    }

    // JWT org claim first; fall back to ?organization_id= for dev/local use.
    // Delegates to the single authoritative implementation. An authenticated caller's org
    // claim always wins; the query parameter is honoured only in the transitional
    // development mode. See TenantOrganizationResolver.
    private string? ResolveOrgId(string? queryParamOrgId)
        => HttpContext.ResolveOrganizationId(queryParamOrgId);

    private string RequireOrgId()
    {
        var orgId = HttpContext.Items[OrganizationContextKeys.OrganizationId] as string;
        if (string.IsNullOrEmpty(orgId))
            throw new UnauthorizedAccessException("organization_id claim is missing from the token");
        return orgId;
    }
}
