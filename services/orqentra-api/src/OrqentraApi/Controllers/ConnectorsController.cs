using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Scheduling;
using OrqentraApi.Events;
using OrqentraApi.Middleware;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/connectors")]
// DEFAULT = READ. Every action that only inspects state inherits this; the four that change
// connector identity or lifecycle override it with ConnectorManage, and the stub test route
// overrides it with ConnectorOperate. There is no bare [Authorize] left on this controller.
[Authorize(Policy = ConnectorAuthorization.ReadPolicyName)]
public sealed class ConnectorsController(
    IConnectorService connectors,
    IConnectorAdapterResolver adapters,
    IEventRepository eventRepository,
    IOdooSyncHistoryRepository syncHistory,
    SchedulerRuntimeStatus scheduler) : ControllerBase
{
    /// <summary>
    /// Returns all connectors for the organization, which is taken from the caller's validated
    /// JWT 'org' claim and cannot be selected by the client.
    /// events_ingested_today is computed from ClickHouse (actual stored events) — not the
    /// PostgreSQL running counter, which counted dispatched records rather than stored events.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var orgId = RequireOrgId();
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

    // Registration establishes connector identity and accepts a credential_ref.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost]
    public async Task<IActionResult> Register([FromBody] RegisterConnectorRequest req)
    {
        var orgId = RequireOrgId();
        var record = await connectors.RegisterAsync(orgId, req);
        return StatusCode(StatusCodes.Status201Created,
            ResponseHelper.Created(ConnectorResponse.From(record), HttpContext));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var orgId = RequireOrgId();
        var record = await connectors.GetByIdAsync(id, orgId);
        if (record is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {id} not found")));
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    // Update rewrites fourteen fields including auth_method, transport and ues_mapping.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateConnectorRequest req)
    {
        var orgId = RequireOrgId();
        var record = await connectors.UpdateAsync(id, orgId, req,
            new OrqentraApi.Connectors.Framework.EventTypeCoverage.ConnectorDeclarationActor(
                HttpContext.User.FindFirst("sub")?.Value,
                HttpContext.Items[RequestIdMiddlewareKeys.RequestId] as string ?? string.Empty),
            HttpContext.RequestAborted);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    // Lifecycle.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("{id:guid}/enable")]
    public async Task<IActionResult> Enable(Guid id)
    {
        var orgId = RequireOrgId();
        var record = await connectors.EnableAsync(id, orgId);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    // Lifecycle: disabling stops all ingestion for this connector.
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("{id:guid}/disable")]
    public async Task<IActionResult> Disable(Guid id)
    {
        var orgId = RequireOrgId();
        var record = await connectors.DisableAsync(id, orgId);
        return Ok(ResponseHelper.Ok(ConnectorResponse.From(record), HttpContext));
    }

    // OPERATE, even though the service behind this is still a stub that returns
    // "not yet implemented". The policy describes the capability the route NAMES, so a future
    // real implementation cannot silently inherit employee-level access.
    [Authorize(Policy = ConnectorAuthorization.OperatePolicyName)]
    [HttpPost("{id:guid}/test")]
    public async Task<IActionResult> Test(Guid id)
    {
        var orgId = RequireOrgId();
        var result = await connectors.TestConnectionAsync(id, orgId);
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Returns what the adapter behind this connector can be asked to do. Metadata only — this is
    /// the read-only surface, it executes nothing.
    ///
    /// TENANT RESOLUTION ORDER IS THE SECURITY PROPERTY HERE. The connector is loaded by
    /// (id, organization) FIRST, from the caller's validated JWT 'org' claim, and only a connector
    /// that lookup actually returned is resolved to an adapter. The inverse order — resolve
    /// globally by id, then check ownership — would leak the existence and source system of another
    /// tenant's connector through timing or error shape. A connector belonging to another
    /// organization is indistinguishable from one that does not exist: both are 404, exactly as
    /// GetById already behaves.
    ///
    /// A connector whose persisted source_system has no registered adapter is reported explicitly
    /// as unsupported (409). It is NOT hidden, NOT silently reinterpreted, and the row is not
    /// modified — the control plane must be able to see misconfigured connectors.
    ///
    /// Reads no credential. Answering "what can this adapter do" needs adapter metadata only, so
    /// nothing on this path touches Vault.
    /// </summary>
    [HttpGet("{id:guid}/capabilities")]
    public async Task<IActionResult> GetCapabilities(Guid id)
    {
        var orgId = RequireOrgId();

        // 1. Tenant-scoped lookup FIRST. Never a global lookup followed by an ownership check.
        var record = await connectors.GetByIdAsync(id, orgId, HttpContext.RequestAborted);
        if (record is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Connector {id} not found")));

        // 2. Only now, for a connector this organization demonstrably owns, resolve the adapter.
        //    TryResolve rather than Resolve: an unsupported persisted source system is an expected
        //    control-plane condition, not an exceptional one.
        if (!adapters.TryResolve(record.SourceSystem, out var adapter) || adapter is null)
        {
            return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                "UNSUPPORTED_CONNECTOR_SOURCE",
                $"No connector adapter is registered for source_system '{record.SourceSystem}'. " +
                "The connector record is unchanged and remains readable; it cannot be executed " +
                "until a matching adapter is registered.")));
        }

        return Ok(ResponseHelper.Ok(
            // SI-3: Polling is reported only when the scheduler can actually run this source in this process — a
            // process-level verdict, never tenant data, configuration or a secret.
            ConnectorCapabilitiesResponse.From(
                record, adapter.Descriptor, scheduler.IsPollingExecutable(adapter.Descriptor.SourceSystem)),
            HttpContext));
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

    // The organization comes from the validated token and nowhere else.
    // See TenantOrganizationResolver.
    private string RequireOrgId() => HttpContext.RequireOrganizationId();
}
