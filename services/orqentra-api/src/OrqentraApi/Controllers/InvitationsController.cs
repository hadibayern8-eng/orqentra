using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Invitations;
using OrqentraApi.Invitations.Dto;
using OrqentraApi.Middleware;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/invitations")]
[Authorize]
public sealed class InvitationsController(IInvitationRepository invitations) : ControllerBase
{
    private static readonly HashSet<string> ValidStatuses =
        ["pending", "accepted", "expired", "revoked"];

    /// <summary>
    /// Returns invitations for the current organization.
    /// Organization is resolved from the JWT 'org' claim (production) or
    /// ?organization_id= query parameter (local dev fallback).
    ///
    /// Optionally filter by ?status= (pending | accepted | expired | revoked).
    ///
    /// Never returns token_hash. Never returns invited_by_user_id.
    /// </summary>
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> List(
        [FromQuery] string? organization_id,
        [FromQuery] string? status = null)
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

        if (status is not null && !ValidStatuses.Contains(status))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_STATUS",
                    "status must be one of: pending, accepted, expired, revoked")));

        HttpContext.Items[OrganizationContextKeys.OrganizationId] = orgId;

        var records  = await invitations.ListByOrganizationAsync(orgGuid, status,
                            HttpContext.RequestAborted);
        var response = records.Select(InvitationResponse.From).ToList();

        return Ok(ResponseHelper.Ok(response, HttpContext));
    }

    private string? ResolveOrgId(string? queryParamOrgId)
    {
        var jwtOrgId = HttpContext.Items[OrganizationContextKeys.OrganizationId] as string;
        if (!string.IsNullOrEmpty(jwtOrgId)) return jwtOrgId;
        return string.IsNullOrEmpty(queryParamOrgId) ? null : queryParamOrgId;
    }
}
