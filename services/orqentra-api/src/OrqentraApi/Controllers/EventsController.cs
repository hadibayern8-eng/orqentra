using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Events;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/events")]
[Authorize]
public sealed class EventsController(IEventService events) : ControllerBase
{
    /// <summary>
    /// Returns up to <paramref name="limit"/> recent events ordered by ingestion_time descending.
    /// The organization is taken from the caller's validated JWT 'org' claim; it cannot be
    /// selected by the client.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetEvents(
        [FromQuery] int limit = EventService.DefaultLimit,
        [FromQuery] string? search = null)
    {
        var orgId = HttpContext.RequireOrganizationId();
        var result = await events.ListRecentAsync(orgId, limit, search);
        return Ok(ResponseHelper.Ok(result, HttpContext));
    }

    /// <summary>
    /// Alias for GET /v1/events — provided for clients that prefer the /recent path.
    /// Accepts the same <c>limit</c> and <c>search</c> parameters.
    /// </summary>
    [HttpGet("recent")]
    public Task<IActionResult> GetRecentEvents(
        [FromQuery] int limit = EventService.DefaultLimit,
        [FromQuery] string? search = null)
        => GetEvents(limit, search);

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetEvent(Guid id)
    {
        var orgId = HttpContext.RequireOrganizationId();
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
    public IActionResult ResolveEvent(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Event resolve — coming soon")));

    [HttpGet("stream")]
    public IActionResult GetEventStream()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "SSE event stream — coming soon")));
}
