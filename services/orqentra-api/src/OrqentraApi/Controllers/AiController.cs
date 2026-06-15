using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/ai")]
[Authorize]
public sealed class AiController : ControllerBase
{
    [HttpPost("rca")]
    public IActionResult TriggerRca()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "RCA — coming soon")));

    [HttpGet("forecasts")]
    public IActionResult GetForecasts()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "AI forecasts — coming soon")));

    [HttpPost("query")]
    public IActionResult Query()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "AI query / SSE — coming soon")));

    [HttpGet("knowledge")]
    public IActionResult GetKnowledge()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Knowledge base — coming soon")));
}
