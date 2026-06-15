using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/dashboard")]
[Authorize]
public sealed class DashboardController : ControllerBase
{
    [HttpGet("health")]
    public IActionResult GetHealth()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Dashboard health — coming soon")));

    [HttpGet("kpis")]
    public IActionResult GetKpis()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Dashboard KPIs — coming soon")));

    [HttpGet("forecasts")]
    public IActionResult GetForecasts()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Dashboard forecasts — coming soon")));
}
