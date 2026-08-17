using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Middleware;
using OrqentraApi.Users;
using OrqentraApi.Users.Dto;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/users")]
public sealed class UsersController(IUserRepository users) : ControllerBase
{
    /// <summary>
    /// Returns the active users for the current organization.
    /// Organization is resolved from the JWT 'org' claim (production) or
    /// ?organization_id= query parameter (local dev fallback).
    ///
    /// Deactivated users are excluded by default.
    /// Pass ?include_deactivated=true to include them.
    ///
    /// Never returns password_hash, mfa_secret, refresh tokens, or secrets.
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

        var records  = await users.ListByOrganizationAsync(orgGuid, include_deactivated,
                            HttpContext.RequestAborted);
        var response = records.Select(r => UserResponse.From(r, include_deactivated)).ToList();

        return Ok(ResponseHelper.Ok(response, HttpContext));
    }

    // JWT org claim first; ?organization_id= query param for local dev.
    // Delegates to the single authoritative implementation. An authenticated caller's org
    // claim always wins; the query parameter is honoured only in the transitional
    // development mode. See TenantOrganizationResolver.
    private string? ResolveOrgId(string? queryParamOrgId)
        => HttpContext.ResolveOrganizationId(queryParamOrgId);
}
