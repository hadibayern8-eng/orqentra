using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Events;
using OrqentraApi.Middleware;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/events")]
public sealed class EventsController(IEventService events) : ControllerBase
{
    /// <summary>
    /// Returns up to <paramref name="limit"/> recent events ordered by ingestion_time descending.
    /// Organization is resolved from the JWT 'org' claim when a Bearer token is present.
    /// In Development/local environments without a full auth setup, pass
    /// <c>?organization_id=&lt;org&gt;</c> as a query parameter instead.
    /// </summary>
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> GetEvents(
        [FromQuery] string? organization_id,
        [FromQuery] int limit = EventService.DefaultLimit,
        [FromQuery] string? search = null)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required — pass a JWT Bearer token with an 'org' claim or supply ?organization_id= as a query parameter")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var result = await events.ListRecentAsync(orgId, limit, search);
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Alias for GET /v1/events — provided for clients that prefer the /recent path.
    /// Accepts the same <c>limit</c>, <c>organization_id</c>, and <c>search</c> parameters.
    /// </summary>
    [HttpGet("recent")]
    [AllowAnonymous]
    public Task<IActionResult> GetRecentEvents(
        [FromQuery] string? organization_id,
        [FromQuery] int limit = EventService.DefaultLimit,
        [FromQuery] string? search = null)
        => GetEvents(organization_id, limit, search);

    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    public async Task<IActionResult> GetEvent(Guid id, [FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG", "organization_id is required")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;
        var result = await events.GetByIdAsync(id.ToString(), orgId);
        if (result is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Event {id} not found")));

        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    [HttpGet("{id:guid}/causal-chain")]
    public IActionResult GetCausalChain(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Causal chain — coming soon")));

    [HttpGet("{id:guid}/similar")]
    public IActionResult GetSimilarEvents(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Similar events — coming soon")));

    [HttpPatch("{id:guid}/resolve")]
    [Authorize]
    public IActionResult ResolveEvent(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Event resolve — coming soon")));

    [HttpGet("stream")]
    public IActionResult GetEventStream()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "SSE event stream — coming soon")));

    // Try JWT 'org' claim first; fall back to ?organization_id= query param for dev/local use.
    private string? ResolveOrgId(string? queryParamOrgId)
    {
        var jwtOrgId = HttpContext.Items[OrganizationContextKeys.OrganizationId] as string;
        if (!string.IsNullOrEmpty(jwtOrgId)) return jwtOrgId;
        return string.IsNullOrEmpty(queryParamOrgId) ? null : queryParamOrgId;
    }
}
