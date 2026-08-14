using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Health;

namespace OrqentraApi.Controllers;

[ApiController]
[Route("health")]
[AllowAnonymous]
public sealed class HealthController(ReadinessService readiness) : ControllerBase
{
    /// <summary>
    /// LIVENESS. Answers exactly one question: "is this process running and routing?"
    ///
    /// It performs no I/O and touches no dependency, so it stays 200 while PostgreSQL,
    /// Vault, ClickHouse or Kafka are down. That is deliberate: an orchestrator must not
    /// restart a healthy API because a database is unavailable. Use /health/ready to
    /// decide whether the API can actually serve requests.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(HealthResponse), StatusCodes.Status200OK)]
    public IActionResult GetHealth()
        => Ok(new HealthResponse("orqentra-api", "healthy", DateTimeOffset.UtcNow));

    /// <summary>
    /// READINESS. "Can this API serve real Orqentra requests?"
    ///
    /// Checks PostgreSQL, Vault and ClickHouse in parallel under bounded timeouts.
    /// Kafka and Redis are intentionally excluded - orqentra-api has no client for
    /// either, so their outage does not stop it serving connectors, users or orgs.
    ///
    /// 200 ready / 503 not ready. Failures report a fixed reason code only; no exception
    /// text, host, port, connection string, credential, token or Vault path is returned.
    /// </summary>
    [HttpGet("ready")]
    [ProducesResponseType(typeof(ReadinessResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ReadinessResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetReady(CancellationToken ct)
    {
        var (ready, response) = await readiness.EvaluateAsync(ct);
        return ready
            ? Ok(response)
            : StatusCode(StatusCodes.Status503ServiceUnavailable, response);
    }
}

public sealed record HealthResponse(string Service, string Status, DateTimeOffset Timestamp);
