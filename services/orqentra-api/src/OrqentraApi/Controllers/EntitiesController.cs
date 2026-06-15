using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/entities")]
[Authorize]
public sealed class EntitiesController : ControllerBase
{
    [HttpGet]
    public IActionResult GetEntities()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Entities list — coming soon")));

    [HttpGet("{id:guid}")]
    public IActionResult GetEntity(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Entity detail — coming soon")));

    [HttpGet("proposals")]
    public IActionResult GetProposals()
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Entity proposals — coming soon")));

    [HttpPost("proposals/{id:guid}/approve")]
    public IActionResult ApproveProposal(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Approve proposal — coming soon")));

    [HttpPost("proposals/{id:guid}/reject")]
    public IActionResult RejectProposal(Guid id)
        => StatusCode(StatusCodes.Status501NotImplemented,
            ResponseHelper.Error(HttpContext, new ApiError("NOT_IMPLEMENTED", "Reject proposal — coming soon")));
}
