using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Common;
using OrqentraApi.Users;
using OrqentraApi.Users.Dto;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("v1/users")]
[Authorize]
public sealed class UsersController(IUserRepository users) : ControllerBase
{
    /// <summary>
    /// Returns the active users for the caller's organization, taken from the validated JWT
    /// 'org' claim. The client cannot name the organization.
    ///
    /// Deactivated users are excluded by default.
    /// Pass ?include_deactivated=true to include them.
    ///
    /// Never returns password_hash, mfa_secret, refresh tokens, or secrets.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool include_deactivated = false)
    {
        var orgId = RequireOrgId();

        // A non-UUID org claim means IAM issued something this service cannot use. Rejecting as
        // unauthorized rather than 400 keeps it a credential fault, which is what it is.
        if (!Guid.TryParse(orgId, out var orgGuid))
            throw new UnauthorizedAccessException("The 'org' claim is not a valid organization id");

        var records  = await users.ListByOrganizationAsync(orgGuid, include_deactivated,
                            HttpContext.RequestAborted);
        var response = records.Select(r => UserResponse.From(r, include_deactivated)).ToList();

        return Ok(ResponseHelper.Ok(response, HttpContext));
    }

    // The organization comes from the validated token and nowhere else.
    // See TenantOrganizationResolver.
    private string RequireOrgId() => HttpContext.RequireOrganizationId();
}
