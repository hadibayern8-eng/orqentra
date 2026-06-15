using Microsoft.AspNetCore.Mvc;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(HealthResponse), StatusCodes.Status200OK)]
    public IActionResult GetHealth()
        => Ok(new HealthResponse("orqentra-api", "healthy", DateTimeOffset.UtcNow));
}

public sealed record HealthResponse(string Service, string Status, DateTimeOffset Timestamp);
