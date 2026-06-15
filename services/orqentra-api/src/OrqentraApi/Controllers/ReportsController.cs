using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/reports")]
[Authorize]
public sealed class ReportsController : ControllerBase
{
    [HttpGet]
    public IActionResult GetReports()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Reports list — coming soon")));

    [HttpPost]
    public IActionResult GenerateReport()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Generate report — coming soon")));

    [HttpGet("{id:guid}")]
    public IActionResult GetReport(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Report detail — coming soon")));
}
