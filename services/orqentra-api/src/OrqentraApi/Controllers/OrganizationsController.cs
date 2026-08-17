using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Middleware;
using OrqentraApi.Organizations;
using OrqentraApi.Organizations.Dto;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/organizations")]
public sealed class OrganizationsController(IOrganizationRepository organizations) : ControllerBase
{
    /// <summary>
    /// Returns the current organization for the authenticated user.
    /// In production the organization is resolved from the JWT 'org' claim.
    /// In local dev, pass ?organization_id= as a query parameter fallback.
    /// </summary>
    [HttpGet("me")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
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

    /// <summary>
    /// Updates mutable organization fields (name, timezone).
    /// slug, region, and plan_id are not tenant-editable.
    /// </summary>
    [HttpPatch("me")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> UpdateMe(
        [FromBody] UpdateOrganizationRequest body,
        [FromQuery] string? organization_id)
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

        if (body.Name is null && body.Timezone is null)
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("EMPTY_PATCH", "At least one field (name, timezone) must be provided")));

        if (body.Name is not null && (body.Name.Trim().Length == 0 || body.Name.Length > 200))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_NAME", "name must be between 1 and 200 characters")));

        if (body.Timezone is not null && (body.Timezone.Trim().Length == 0 || body.Timezone.Length > 100))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_TIMEZONE", "timezone must be between 1 and 100 characters")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;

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

    // Delegates to the single authoritative implementation. An authenticated caller's org
    // claim always wins; the query parameter is honoured only in the transitional
    // development mode. See TenantOrganizationResolver.
    private string? ResolveOrgId(string? queryParamOrgId)
        => HttpContext.ResolveOrganizationId(queryParamOrgId);
}
