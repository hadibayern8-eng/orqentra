using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Controllers;

/// <summary>
/// The OPERATOR SURFACE for connector secret-mutation recovery — the first and only way to reach
/// the fencing machinery D3C-B built, which until now nothing in the product could invoke.
///
/// WHAT A SAFELY-STUCK CONNECTOR IS
///
/// A generic secret mutation that ends with an unknown outcome deliberately leaves a pending marker
/// in PostgreSQL rather than guessing. That is correct — and without an operator surface it is also
/// a dead end, because nothing can decide the question afterwards. These three routes let an
/// authorised operator find such a connector, look at it, and resolve it. Nothing here changes a
/// secret, verifies a configuration, or advances an epoch.
///
/// AUTHORIZATION IS NARROWER THAN THE REST OF THE CONNECTOR SURFACE, ON PURPOSE
///
/// Recovery is a consequential credential-control action even though it never returns a secret, so
/// it requires organization <c>role=admin</c>. Every other connector route still carries plain
/// <c>[Authorize]</c>; closing that gap is Phase D3D and is not quietly done here.
/// <c>platform_role=super_admin</c> grants nothing on these routes — see
/// <see cref="OrganizationAuthorization"/>.
///
/// THE CLIENT CHOOSES TWO THINGS AND NOTHING ELSE
///
///   connectorId   from the route
///   expected epoch from the If-Match header
///
/// The organization comes from the validated token. The pending operation id, the Vault base
/// version, the credential reference and the source system are all read from server-owned state
/// under a row lock. THE POST TAKES NO BODY AT ALL, which is what makes a force flag, a
/// caller-supplied Vault version and a caller-chosen operation id impossible to send rather than
/// merely rejected.
///
/// READS NEVER TOUCH VAULT. Both GETs answer from PostgreSQL alone, so listing a tenant's connectors
/// costs zero Vault round-trips and a connector with no marker never has its credential reference
/// resolved at all.
/// </summary>
[ApiController]
[Route("v1/connectors")]
[Authorize(Policy = OrganizationAuthorization.AdminPolicyName)]
public sealed class ConnectorSecretRecoveryController(
    IConnectorSecretRecoveryStore recoveryStore,
    ConnectorSecretRecoveryService recovery) : ControllerBase
{
    /// <summary>
    /// Every connector in THIS tenant currently holding a pending secret mutation.
    ///
    /// This is the discovery surface: before it existed, an operator could only learn that a
    /// connector was stuck by reading PostgreSQL directly. PostgreSQL only — one statement, no Vault
    /// contact regardless of how many connectors are returned.
    /// </summary>
    [HttpGet("secret-recovery/pending")]
    public async Task<IActionResult> ListPending([FromQuery] int limit = 50)
    {
        var orgId = RequireOrgId();
        var pending = await recoveryStore.ListPendingAsync(
            orgId, Math.Clamp(limit, 1, 200), HttpContext.RequestAborted);

        return Ok(ResponseHelper.Ok(
            pending.Select(ConnectorRecoveryStatusResponse.From).ToList(), HttpContext));
    }

    /// <summary>
    /// Recovery status for one connector, and the source of the <c>ETag</c> a subsequent recovery
    /// must present.
    ///
    /// A connector belonging to another organization is indistinguishable from one that does not
    /// exist: both are 404, exactly as every other connector read behaves.
    /// </summary>
    [HttpGet("{connectorId:guid}/secret-recovery")]
    public async Task<IActionResult> GetStatus(Guid connectorId)
    {
        var orgId = RequireOrgId();
        var status = await recoveryStore.GetStatusAsync(orgId, connectorId, HttpContext.RequestAborted);
        if (status is null) return ConnectorNotFound(connectorId);

        // The validator is emitted only when there is something to recover. Handing out a
        // precondition for a connector with nothing pending would invite a recovery request against
        // a state that was never stuck.
        if (status.HasPendingMutation)
            Response.Headers.ETag = ConnectorRecoveryETag.Format(status.ConfigurationRevision);

        return Ok(ResponseHelper.Ok(ConnectorRecoveryStatusResponse.From(status), HttpContext));
    }

    /// <summary>
    /// Resolves the pending mutation the operator OBSERVED — never merely "whatever is pending now".
    ///
    /// <c>If-Match</c> is mandatory. Its absence is 428 rather than a permissive default, because a
    /// default would recreate exactly the stale-operator hazard the header exists to prevent: an
    /// operator looks at a stuck connector, that mutation resolves, a new one begins, and the click
    /// they make afterwards would kill the new one.
    ///
    /// There is NO request body, NO force parameter and NO way to name a Vault version or an
    /// operation id.
    /// </summary>
    [HttpPost("{connectorId:guid}/secret-recovery")]
    public async Task<IActionResult> Recover(Guid connectorId)
    {
        var orgId = RequireOrgId();
        var ct = HttpContext.RequestAborted;

        var precondition = ConnectorRecoveryETag.Parse(Request.Headers.IfMatch.ToString());
        switch (precondition.Parse)
        {
            case RecoveryPreconditionParse.Missing:
                return StatusCode(StatusCodes.Status428PreconditionRequired,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "SECRET_RECOVERY_PRECONDITION_REQUIRED",
                        "An If-Match header carrying the recovery ETag from the status endpoint is " +
                        "required. Recovery acts only on the state you observed.")));

            case RecoveryPreconditionParse.Malformed:
                return BadRequest(ResponseHelper.Error(HttpContext, new ApiError(
                    "SECRET_RECOVERY_PRECONDITION_MALFORMED",
                    "If-Match must be exactly one strong entity tag issued by the recovery status " +
                    "endpoint. Wildcards, weak validators and tag lists are not accepted.")));
        }

        var actor = new ConnectorRecoveryActor(
            HttpContext.User.FindFirst("sub")?.Value,
            HttpContext.Items[RequestIdMiddlewareKeys.RequestId] as string ?? string.Empty);

        var result = await recovery.RecoverPendingSecretMutationAsync(
            orgId, connectorId, precondition.ExpectedRevision, actor, ct);

        return Map(connectorId, result);
    }

    /// <summary>
    /// Internal outcomes to HTTP. Two rules run through all of it: a 200 is returned ONLY when the
    /// marker actually cleared, and no Vault status, path, version or exception text ever reaches a
    /// client — every message below is a fixed application string.
    /// </summary>
    private IActionResult Map(Guid connectorId, ConnectorSecretRecoveryResult result)
    {
        switch (result.Status)
        {
            case ConnectorSecretRecoveryStatus.NotFound:
                return ConnectorNotFound(connectorId);

            case ConnectorSecretRecoveryStatus.PreconditionStale:
                return StatusCode(StatusCodes.Status412PreconditionFailed,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "SECRET_RECOVERY_PRECONDITION_FAILED",
                        "The connector's configuration has changed since the status you observed. " +
                        "Re-read the recovery status and retry with the current ETag.")));

            case ConnectorSecretRecoveryStatus.NothingPending:
                // The precondition MATCHED — there is simply nothing pending. This is also the safe
                // idempotent answer to a retry whose first attempt already succeeded, and reporting
                // 412 here would wrongly tell an operator their view was stale when it is current.
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "SECRET_RECOVERY_NOT_PENDING",
                    "This connector has no pending secret mutation; there is nothing to recover.")));

            case ConnectorSecretRecoveryStatus.RecoveryUnavailableLegacyState:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "SECRET_RECOVERY_UNAVAILABLE_LEGACY_STATE",
                    "This connector's pending mutation predates the recovery mechanism and cannot " +
                    "be resolved through this API. It requires a trusted operator investigation.")));

            case ConnectorSecretRecoveryStatus.VaultStateUninterpretable:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "SECRET_RECOVERY_STATE_UNINTERPRETABLE",
                    "The connector's credential state could not be interpreted safely, so nothing " +
                    "was changed and the connector remains blocked. A trusted operator " +
                    "investigation of the credential service is required.")));

            case ConnectorSecretRecoveryStatus.VaultOutcomeUnknown:
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "SECRET_RECOVERY_OUTCOME_UNKNOWN",
                        "The credential service did not return a usable outcome. Nothing was " +
                        "concluded, the connector remains blocked, and the request may be retried.")));
        }

        // A conclusion was reached. It is reported as success ONLY if the marker actually cleared —
        // a connector that is still blocked must never be described as recovered.
        if (!result.MarkerCleared)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                ResponseHelper.Error(HttpContext, new ApiError(
                    "SECRET_RECOVERY_OUTCOME_UNKNOWN",
                    "The credential state was resolved but the connector could not be unblocked. " +
                    "It remains blocked and the request may be retried.")));

        return Ok(ResponseHelper.Ok(new ConnectorRecoveryOutcomeResponse
        {
            ConnectorId = connectorId.ToString(),
            SourceSystem = result.SourceSystem,
            ConfigurationRevision = result.ConfigurationEpoch ?? 0,
            Outcome = result.Status.ToString(),
            RecoveryRequired = false,
            // Recovery settles the epoch a mutation created; it never verifies one. The connector is
            // unblocked and still unverified, which is honest rather than convenient.
            ConfigurationVerified = false,
            NextAction = ConnectorRecoveryOutcomeResponse.VerificationGuidance,
        }, HttpContext));
    }

    private IActionResult ConnectorNotFound(Guid connectorId)
        => NotFound(ResponseHelper.Error(HttpContext,
            new ApiError("NOT_FOUND", $"Connector {connectorId} not found")));

    // The organization comes from the validated token and nowhere else. See TenantOrganizationResolver.
    private string RequireOrgId() => HttpContext.RequireOrganizationId();
}
