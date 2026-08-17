using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Memberships;
using OrqentraApi.Memberships.Dto;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/memberships")]
[Authorize]
public sealed class MembershipsController(IMembershipRepository memberships) : ControllerBase
{
    /// <summary>
    /// Returns active memberships for the caller's organization, taken from the validated JWT
    /// 'org' claim. The client cannot name the organization.
    ///
    /// Deactivated memberships are excluded by default.
    /// Pass ?include_deactivated=true to include them.
    ///
    /// Never returns password_hash, mfa_secret, session tokens, or invitation data.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool include_deactivated = false)
    {
        var orgGuid = RequireOrgGuid();

        var records  = await memberships.ListByOrganizationAsync(orgGuid, include_deactivated,
                            HttpContext.RequestAborted);
        var response = records.Select(r => MembershipResponse.From(r, include_deactivated)).ToList();

        return Ok(ResponseHelper.Ok(response, HttpContext));
    }

    /// <summary>
    /// Returns a single membership by ID within the caller's organization.
    /// Returns 404 if the membership does not exist there — a membership in another tenant is
    /// reported as missing rather than forbidden, so the response cannot confirm its existence.
    /// </summary>
    [HttpGet("{membershipId}")]
    public async Task<IActionResult> GetById(string membershipId)
    {
        var orgGuid = RequireOrgGuid();

        if (!Guid.TryParse(membershipId, out var membershipGuid))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_MEMBERSHIP_ID", "membershipId must be a valid UUID")));

        var record = await memberships.GetByIdAsync(membershipGuid, orgGuid,
                         HttpContext.RequestAborted);

        if (record is null)
            return NotFound(ResponseHelper.Error(HttpContext,
                new ApiError("MEMBERSHIP_NOT_FOUND",
                    "Membership not found in the requested organization")));

        return Ok(ResponseHelper.Ok(MembershipResponse.FromDetail(record), HttpContext));
    }

    /// <summary>
    /// The organization comes from the validated token and nowhere else — see
    /// TenantOrganizationResolver. A non-UUID claim means IAM issued something this service
    /// cannot use, so it is rejected as a credential fault rather than a bad request.
    /// </summary>
    private Guid RequireOrgGuid()
        => Guid.TryParse(HttpContext.RequireOrganizationId(), out var orgGuid)
            ? orgGuid
            : throw new UnauthorizedAccessException("The 'org' claim is not a valid organization id");
}
