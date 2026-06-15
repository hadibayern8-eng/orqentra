using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Middleware;
using OrqentraApi.Organizations;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/organizations")]
[Authorize]
public sealed class OrganizationsController(IOrganizationRepository organizations) : ControllerBase
{
    /// <summary>
    /// Returns the current organization for the authenticated user.
    /// In production the organization is resolved from the JWT 'org' claim.
    /// In local dev, pass ?organization_id= as a query parameter fallback.
    /// </summary>
    [HttpGet("me")]
    [AllowAnonymous]
    public async Task<IActionResult> Me([FromQuery] string? organization_id)
    {
        var orgId = ResolveOrgId(organization_id);
        if (string.IsNullOrEmpty(orgId))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("MISSING_ORG",
                    "organization_id is required — pass a JWT Bearer token with an 'org' claim " +
                    "or supply ?organization_id= as a query parameter")));

        if (!Guid.TryParse(orgId, out var orgGuid))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_ORG", "organization_id must be a valid UUID")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;

        var record = await organizations.GetByIdAsync(orgGuid, HttpContext.RequestAborted);
        if (record is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Organization {orgId} not found")));

        return Ok(ResponseHelper.Ok(new
        {
            id       = record.Id,
            name     = record.Name,
            slug     = record.Slug,
            timezone = record.Timezone,
            region   = record.Region,
        }, HttpContext));
    }

    private string? ResolveOrgId(string? queryParamOrgId)
    {
        var jwtOrgId = HttpContext.Items[OrganizationContextKeys.OrganizationId] as string;
        if (!string.IsNullOrEmpty(jwtOrgId)) return jwtOrgId;
        return string.IsNullOrEmpty(queryParamOrgId) ? null : queryParamOrgId;
    }
}
