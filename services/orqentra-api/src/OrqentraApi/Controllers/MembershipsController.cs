using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Memberships;
using OrqentraApi.Memberships.Dto;
using OrqentraApi.Middleware;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/memberships")]
public sealed class MembershipsController(IMembershipRepository memberships) : ControllerBase
{
    /// <summary>
    /// Returns active memberships for the current organization.
    /// Organization is resolved from the JWT 'org' claim (production) or
    /// ?organization_id= query parameter (local dev fallback).
    ///
    /// Deactivated memberships are excluded by default.
    /// Pass ?include_deactivated=true to include them.
    ///
    /// Never returns password_hash, mfa_secret, session tokens, or invitation data.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> List(
        [FromQuery] string? organization_id,
        [FromQuery] bool    include_deactivated = false)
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

        var records  = await memberships.ListByOrganizationAsync(orgGuid, include_deactivated,
                            HttpContext.RequestAborted);
        var response = records.Select(r => MembershipResponse.From(r, include_deactivated)).ToList();

        return Ok(ResponseHelper.Ok(response, HttpContext));
    }

    /// <summary>
    /// Returns a single membership by ID within the current organization.
    /// Returns 404 if the membership does not exist in the requested organization.
    /// </summary>
    [HttpGet("{membershipId}")]
    [Authorize(Policy = TenantResourceAuthorization.PolicyName)]
    public async Task<IActionResult> GetById(
        string              membershipId,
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

        if (!Guid.TryParse(membershipId, out var membershipGuid))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_MEMBERSHIP_ID", "membershipId must be a valid UUID")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;

        var record = await memberships.GetByIdAsync(membershipGuid, orgGuid,
                         HttpContext.RequestAborted);

        if (record is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("MEMBERSHIP_NOT_FOUND",
                    "Membership not found in the requested organization")));

        return Ok(ResponseHelper.Ok(MembershipResponse.FromDetail(record), HttpContext));
    }

    // JWT org claim first; ?organization_id= query param for local dev.
    // Delegates to the single authoritative implementation. An authenticated caller's org
    // claim always wins; the query parameter is honoured only in the transitional
    // development mode. See TenantOrganizationResolver.
    private string? ResolveOrgId(string? queryParamOrgId)
        => HttpContext.ResolveOrganizationId(queryParamOrgId);
}
