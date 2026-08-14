using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Health;
using OrqentraApi.Health.Platform;

namespace OrqentraApi.Controllers;

/// <summary>
/// Operator-level platform health.
///
/// Requires the PlatformAdmin policy (platform_role=super_admin, issued by orqentra-iam),
/// NOT merely an authenticated organization admin. Anonymous callers get 401; an
/// authenticated user without the platform claim gets 403.
///
/// The response is deliberately organization-agnostic: it contains no organization_id and
/// no tenant data, so it cannot leak one tenant's operational state to another. Frontend
/// navigation gating is a convenience, never the security boundary.
/// </summary>
[ApiController]
[Route("v1/platform")]
[Authorize(Policy = PlatformAuthorization.PolicyName)]
public sealed class PlatformHealthController(IPlatformHealthService platformHealth) : ControllerBase
{
    [HttpGet("health")]
    [ProducesResponseType(typeof(PlatformHealthResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHealth(CancellationToken ct)
        => Ok(await platformHealth.GetAsync(ct));

    /// <summary>Same rollup, component statuses only - for a compact operator view.</summary>
    [HttpGet("health/summary")]
    [ProducesResponseType(typeof(PlatformHealthSummaryResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSummary(CancellationToken ct)
    {
        var full = await platformHealth.GetAsync(ct);
        return Ok(new PlatformHealthSummaryResponse(
            full.Overall,
            full.Infrastructure,
            full.Pipeline.Select(p => new ComponentHealth(p.Stage, p.Status, null, p.Reason)).ToList(),
            full.CheckedAt));
    }
}
