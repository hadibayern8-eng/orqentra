using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Invitations;
using OrqentraApi.Invitations.Dto;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/invitations")]
[Authorize]
public sealed class InvitationsController(IInvitationRepository invitations) : ControllerBase
{
    private static readonly HashSet<string> ValidStatuses =
        ["pending", "accepted", "expired", "revoked"];

    /// <summary>
    /// Returns invitations for the caller's organization, taken from the validated JWT 'org'
    /// claim. The client cannot name the organization.
    ///
    /// Optionally filter by ?status= (pending | accepted | expired | revoked).
    ///
    /// Never returns token_hash. Never returns invited_by_user_id.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status = null)
    {
        // A non-UUID org claim means IAM issued something this service cannot use. Rejecting as
        // unauthorized rather than 400 keeps it a credential fault, which is what it is.
        if (!Guid.TryParse(HttpContext.RequireOrganizationId(), out var orgGuid))
            throw new UnauthorizedAccessException("The 'org' claim is not a valid organization id");

        if (status is not null && !ValidStatuses.Contains(status))
            return BadRequest(ResponseHelper.Error(HttpContext,
                new ApiError("INVALID_STATUS",
                    "status must be one of: pending, accepted, expired, revoked")));

        var records  = await invitations.ListByOrganizationAsync(orgGuid, status,
                            HttpContext.RequestAborted);
        var response = records.Select(InvitationResponse.From).ToList();

        return Ok(ResponseHelper.Ok(response, HttpContext));
    }
}
