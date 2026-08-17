using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Organizations;
using OrqentraApi.Organizations.Dto;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/organizations")]
[Authorize]
public sealed class OrganizationsController(IOrganizationRepository organizations) : ControllerBase
{
    /// <summary>
    /// Returns the caller's own organization, resolved from the validated JWT 'org' claim.
    /// There is no route or query parameter here by design: "me" is whoever the token says,
    /// so no caller can address another tenant.
    /// </summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me()
    {
        var orgId = RequireOrgId();

        // A non-UUID org claim means IAM issued something this service cannot use. Rejecting as
        // unauthorized rather than 400 keeps it a credential fault, which is what it is.
        if (!Guid.TryParse(orgId, out var orgGuid))
            throw new UnauthorizedAccessException("The 'org' claim is not a valid organization id");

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

    /// <summary>
    /// Updates mutable organization fields (name, timezone).
    /// slug, region, and plan_id are not tenant-editable.
    /// </summary>
    [HttpPatch("me")]
    public async Task<IActionResult> UpdateMe([FromBody] UpdateOrganizationRequest body)
    {
        var orgId = RequireOrgId();

        if (!Guid.TryParse(orgId, out var orgGuid))
            throw new UnauthorizedAccessException("The 'org' claim is not a valid organization id");

        if (body.Name is null && body.Timezone is null)
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("EMPTY_PATCH", "At least one field (name, timezone) must be provided")));

        if (body.Name is not null && (body.Name.Trim().Length == 0 || body.Name.Length > 200))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_NAME", "name must be between 1 and 200 characters")));

        if (body.Timezone is not null && (body.Timezone.Trim().Length == 0 || body.Timezone.Length > 100))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_TIMEZONE", "timezone must be between 1 and 100 characters")));

        var current = await organizations.GetByIdAsync(orgGuid, HttpContext.RequestAborted);
        if (current is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Organization {orgId} not found")));

        var updated = await organizations.UpdateAsync(
            orgGuid,
            name:     body.Name     ?? current.Name,
            timezone: body.Timezone ?? current.Timezone,
            ct:       HttpContext.RequestAborted);

        if (updated is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("NOT_FOUND", $"Organization {orgId} not found")));

        return Ok(ResponseHelper.Ok(new
        {
            id       = updated.Id,
            name     = updated.Name,
            slug     = updated.Slug,
            timezone = updated.Timezone,
            region   = updated.Region,
        }, HttpContext));
    }

    // The organization comes from the validated token and nowhere else.
    // See TenantOrganizationResolver.
    private string RequireOrgId() => HttpContext.RequireOrganizationId();
}
