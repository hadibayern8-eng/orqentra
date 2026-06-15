using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/audit-log")]
[Authorize]
public sealed class AuditController : ControllerBase
{
    [HttpGet]
    public IActionResult GetAuditLog()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Audit log — coming soon")));
}
