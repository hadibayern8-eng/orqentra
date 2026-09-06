using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Controllers;

/// <summary>
/// THE GENERIC CONNECTOR CONFIGURATION SURFACE — describe, read, replace.
///
/// Until now a tenant could configure a connector only through the source-specific legacy route
/// (<c>POST /v1/connectors/odoo/configure</c>), which knows one adapter, audits nothing, and has no
/// concurrency token. These three routes are the source-agnostic replacement, built on the D2 epoch,
/// the D3 marker plus Vault CAS protocol, and the D3D role model.
///
/// WHAT THIS SURFACE DOES NOT DO, AND MUST NOT BE MADE TO DO
///
/// It does not execute anything, and it does not make the configuration it stores OPERATIONAL. The
/// real Odoo connector remains legacy-managed: its generic writes are fenced with 409, and its
/// runtime keeps reading <c>ues_mapping["_odoo_config"]</c>. Cutting execution over is D5, and D5
/// must first implement the rule that generic configuration may be consumed only at an exactly
/// verified epoch with no pending marker.
///
/// THREE ROUTES, THREE POLICIES, AND THE ASYMMETRY IS DELIBERATE
///
///   GET  configuration/schema   ConnectorRead     - public metadata about a connector TYPE. Any
///                                                   tenant member may see what a connector needs;
///                                                   it discloses no tenant data whatsoever.
///   GET  configuration          ConnectorManage   - the tenant's OWN values. Narrower than Read
///                                                   because configuration values are operational
///                                                   detail (hosts, databases, accounts), and the
///                                                   set of people who should see them is the set
///                                                   who may change them.
///   PUT  configuration          ConnectorManage   - changes credentials. admin only.
///
/// There is NO PATCH. A partial-update verb alongside a full-replacement one makes "the caller did
/// not send this field" mean two different things, and that ambiguity is exactly what the explicit
/// secret Retain/Set/Clear vocabulary exists to remove.
///
/// TENANCY COMES FROM THE TOKEN. No route, body or query carries an organization id; the connector
/// is addressed by its own id within the caller's organization, and a foreign id is answered with
/// the same 404 as one that does not exist.
/// </summary>
// AUTHORIZATION ATTRIBUTES ARE ADDITIVE, NOT OVERRIDING. An action's [Authorize] is evaluated
// ALONGSIDE the controller's, so the EFFECTIVE role set is the intersection. That is why the
// controller default is the LOOSEST policy on this surface and the stricter one is applied per
// action: written the other way round - Manage on the class, Read on the schema route - the schema
// route would silently resolve to admin-only, which is not what it says and not what was approved.
[ApiController]
[Route("v1/connectors")]
[Authorize(Policy = ConnectorAuthorization.ReadPolicyName)]
public sealed class ConnectorConfigurationController(
    ConnectorConfigurationService configuration,
    OrqentraApi.Connectors.Odoo.IOdooLegacyAdoptionService adoption) : ControllerBase
{
    /// <summary>
    /// PLATFORM SAFETY LIMIT for a configuration write body: 1 MB.
    ///
    /// It is an Orqentra limit, chosen so a request that could not plausibly be a configuration is
    /// refused before it is parsed or reaches the credential store. It is NOT a guaranteed universal
    /// per-secret limit of any credential store, and must not be documented as one. Provider
    /// <c>MaxLength</c> constraints remain authoritative wherever declared and may be far stricter.
    ///
    /// Deliberately NOT a small per-secret ceiling. A certificate chain is routinely 4-12 KB and a
    /// service-account key 2-3 KB, so a tight blanket limit would reject credentials a future
    /// connector legitimately needs, while doing nothing the provider constraints do not already do
    /// better.
    /// </summary>
    public const long MaxConfigurationRequestBytes = 1_048_576;

    // ── Schema ────────────────────────────────────────────────────────────────

    /// <summary>
    /// What this connector needs configured. Type-level metadata plus the connector's own adoption
    /// state; no stored values, no secret state, and no Vault contact.
    /// </summary>
    [HttpGet("{connectorId:guid}/configuration/schema")]
    public async Task<IActionResult> GetSchema(Guid connectorId)
    {
        var result = await configuration.GetSchemaAsync(
            RequireOrgId(), connectorId, HttpContext.RequestAborted);

        return result.Status switch
        {
            ConnectorConfigurationReadStatus.Success =>
                Ok(ResponseHelper.Ok(
                    ConnectorConfigurationSchemaResponse.From(connectorId, result), HttpContext)),

            ConnectorConfigurationReadStatus.SourceUnsupported => SourceUnsupported(),

            _ => ConnectorNotFound(connectorId),
        };
    }

    // ── Read ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// The connector's DESIRED configuration, plus whether it has been verified and whether it is
    /// currently blocked.
    ///
    /// The <c>ETag</c> returned here is the one a subsequent write must present — including
    /// <c>"cfg-1:0"</c> for a connector that has never been configured, which is what makes the
    /// first write a compare-and-set like every other one instead of a race between two creators.
    /// </summary>
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpGet("{connectorId:guid}/configuration")]
    public async Task<IActionResult> GetConfiguration(Guid connectorId)
    {
        var result = await configuration.GetConfigurationAsync(
            RequireOrgId(), connectorId, HttpContext.RequestAborted);

        switch (result.Status)
        {
            case ConnectorConfigurationReadStatus.SourceUnsupported:
                return SourceUnsupported();

            case ConnectorConfigurationReadStatus.SchemaUnsupported:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "CONFIGURATION_SCHEMA_UNSUPPORTED",
                    "This connector's stored configuration was written against a newer schema " +
                    "version than this deployment understands, so it cannot be shown or changed " +
                    "safely.")));

            case ConnectorConfigurationReadStatus.Success:
                Response.Headers.ETag = ConnectorConfigurationETag.Format(
                    result.Snapshot!.State.Revision);
                return Ok(ResponseHelper.Ok(
                    ConnectorConfigurationResponse.From(connectorId, result), HttpContext));

            default:
                return ConnectorNotFound(connectorId);
        }
    }

    // ── Write ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Replaces the connector's non-secret configuration and, optionally, its secret material.
    ///
    /// <c>values</c> is a COMPLETE replacement: an omitted non-secret key is removed or falls back
    /// to its server-owned default. Secrets are the opposite and deliberately so — an omitted secret
    /// is RETAINED, because editing a URL must never require re-typing a credential the caller may
    /// not even possess. Removing one is asked for explicitly with <c>action: "clear"</c>, and an
    /// empty string is never interpreted as a clear.
    ///
    /// <c>If-Match</c> IS MANDATORY. Its absence is 428 rather than a permissive default, because a
    /// default recreates precisely the stale-client hazard the header exists to prevent.
    ///
    /// AN HTTP FAILURE DOES NOT ALWAYS MEAN NOTHING CHANGED. A secret-bearing write can fail after
    /// PostgreSQL has persisted the new document and advanced the epoch. Every response — success or
    /// failure — carries <c>configuration_applied</c> and <c>secret_application_status</c> saying
    /// exactly which half landed, and no failure carries an ETag. Re-read the configuration before
    /// retrying.
    ///
    /// The body is taken as raw JSON rather than a bound model because three of this contract's
    /// rules turn on whether a property is PRESENT — see
    /// <see cref="ConnectorConfigurationWriteRequestParser"/>.
    /// </summary>
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPut("{connectorId:guid}/configuration")]
    [RequestSizeLimit(MaxConfigurationRequestBytes)]
    public async Task<IActionResult> ReplaceConfiguration(Guid connectorId, [FromBody] JsonElement body)
    {
        var result = await configuration.ReplaceConfigurationAsync(
            RequireOrgId(),
            connectorId,
            Request.Headers.IfMatch.ToString(),
            body,
            new ConnectorConfigurationActor(
                HttpContext.User.FindFirst("sub")?.Value,
                HttpContext.Items[RequestIdMiddlewareKeys.RequestId] as string ?? string.Empty),
            HttpContext.RequestAborted);

        return Map(connectorId, result);
    }

    /// <summary>
    /// Internal outcomes to HTTP.
    ///
    /// Three rules run through all of it. An ETag is emitted ONLY on success. Every failure body
    /// carries the same result shape, so a client never has to infer what applied. And no message
    /// below contains a Vault status, path, version, exception text or credential reference — every
    /// one is a fixed application string.
    /// </summary>
    private IActionResult Map(Guid connectorId, ConnectorConfigurationWriteResult result)
    {
        var data = ConnectorConfigurationWriteResponse.From(result);

        switch (result.Status)
        {
            // ── Applied, or deliberately nothing to apply ─────────────────────
            case ConnectorConfigurationRequestStatus.Success:
            case ConnectorConfigurationRequestStatus.NoOp:
                Response.Headers.ETag = ConnectorConfigurationETag.Format(
                    result.ConfigurationRevision!.Value);
                return Ok(ResponseHelper.Ok(data, HttpContext));

            // ── The target ───────────────────────────────────────────────────
            case ConnectorConfigurationRequestStatus.NotFound:
                return ConnectorNotFound(connectorId);

            case ConnectorConfigurationRequestStatus.LegacyManaged:
                // Replaces D4's CONFIGURATION_LEGACY_MANAGED. That code said "some other route owns
                // this"; there is no such route any more. The connector's configuration still lives
                // in the frozen legacy snapshot and has never been projected into the generic
                // model, and projecting it is an explicit, audited, Manage-gated ownership
                // transition rather than something an ordinary write may do on the caller's behalf.
                return Fail(StatusCodes.Status409Conflict, data,
                    "ODOO_LEGACY_ADOPTION_REQUIRED",
                    "This connector still uses its legacy configuration. Adopt it into the generic " +
                    "configuration system before editing it here; adoption copies the existing " +
                    "settings and does not change the stored credential.");

            case ConnectorConfigurationRequestStatus.AdoptionVerificationRequired:
                // FROZEN. Legacy fallback and generic configuration share one credential_ref and
                // one Vault api_key, so a write here - a secret write above all - would move the
                // credential underneath the frozen legacy configuration that is still executing,
                // silently, with nothing inconsistent for PostgreSQL to notice.
                return Fail(StatusCodes.Status409Conflict, data,
                    "ODOO_ADOPTION_VERIFICATION_REQUIRED",
                    "This connector has been adopted but not yet verified, so its configuration is " +
                    "frozen while it continues to run on its legacy settings. Verify it first; " +
                    "after that it can be edited normally.");

            case ConnectorConfigurationRequestStatus.AdoptionNotCandidate:
                return Fail(StatusCodes.Status409Conflict, data,
                    "ODOO_ADOPTION_NOT_CANDIDATE",
                    "This connector is not in a state that action applies to.");

            case ConnectorConfigurationRequestStatus.AdoptionCredentialMissing:
                return Fail(StatusCodes.Status409Conflict, data,
                    "ODOO_ADOPTION_CREDENTIAL_MISSING",
                    "The connector's required credential is not present in the credential store.");

            case ConnectorConfigurationRequestStatus.AdoptionLegacyConfigurationInvalid:
                return Fail(StatusCodes.Status422UnprocessableEntity, data,
                    "ODOO_ADOPTION_LEGACY_CONFIGURATION_INVALID",
                    "The legacy configuration cannot be represented in the generic configuration " +
                    "schema, so it cannot be adopted automatically.");

            case ConnectorConfigurationRequestStatus.SourceUnsupported:
                return SourceUnsupported();

            // ── The precondition ─────────────────────────────────────────────
            case ConnectorConfigurationRequestStatus.PreconditionRequired:
                return Fail(StatusCodes.Status428PreconditionRequired, data,
                    "CONFIGURATION_PRECONDITION_REQUIRED",
                    "An If-Match header carrying the ETag from the configuration endpoint is " +
                    "required. A write applies only to the state you read.");

            case ConnectorConfigurationRequestStatus.PreconditionMalformed:
                return Fail(StatusCodes.Status400BadRequest, data,
                    "CONFIGURATION_PRECONDITION_MALFORMED",
                    "If-Match must be exactly one strong entity tag issued by the configuration " +
                    "endpoint. Wildcards, weak validators, tag lists and tags from other resources " +
                    "are not accepted.");

            case ConnectorConfigurationRequestStatus.PreconditionFailed:
                return Fail(StatusCodes.Status412PreconditionFailed, data,
                    "CONFIGURATION_PRECONDITION_FAILED",
                    "This connector's configuration has changed since the state you read. Re-read " +
                    "the configuration and reapply your change.");

            // ── The contract version ─────────────────────────────────────────
            case ConnectorConfigurationRequestStatus.SchemaVersionMismatch:
                return Fail(StatusCodes.Status409Conflict, data,
                    "CONFIGURATION_SCHEMA_VERSION_MISMATCH",
                    "The request declares a different configuration schema version than this " +
                    "connector's provider currently serves. Re-read the schema and resubmit.");

            case ConnectorConfigurationRequestStatus.SchemaUpgradeRequired:
                return Fail(StatusCodes.Status409Conflict, data,
                    "CONFIGURATION_SCHEMA_UPGRADE_REQUIRED",
                    "This connector's stored configuration conforms to an older schema version. It " +
                    "must be upgraded before it can be changed; nothing is migrated automatically.");

            case ConnectorConfigurationRequestStatus.SchemaUnsupported:
                return Fail(StatusCodes.Status409Conflict, data,
                    "CONFIGURATION_SCHEMA_UNSUPPORTED",
                    "This connector's stored configuration was written against a newer schema " +
                    "version than this deployment understands, so it cannot be changed safely.");

            // ── The request ──────────────────────────────────────────────────
            case ConnectorConfigurationRequestStatus.ValidationFailed:
                // Every problem at once, so a caller fixing a form is not sent through one round
                // trip per mistake. Messages name field KEYS and never values.
                return UnprocessableEntity(ResponseHelper.ErrorWithData(HttpContext, data,
                    [.. result.Errors.Select(e => new ApiError(
                        "CONFIGURATION_VALIDATION_ERROR", e.Message, e.FieldKey))]));

            // ── The connector's state ────────────────────────────────────────
            case ConnectorConfigurationRequestStatus.SecretMutationPending:
                return Fail(StatusCodes.Status409Conflict, data,
                    "CONFIGURATION_SECRET_MUTATION_PENDING",
                    "A credential change is already in flight for this connector and its outcome is " +
                    "not yet settled. Resolve it through the secret-recovery surface; there is no " +
                    "way to override or ignore it here.");

            case ConnectorConfigurationRequestStatus.CredentialReferenceMissing:
                return Fail(StatusCodes.Status409Conflict, data,
                    "CONNECTOR_CREDENTIAL_REFERENCE_MISSING",
                    "This connector has no credential reference, so credential material cannot be " +
                    "stored for it. Nothing was written.");

            case ConnectorConfigurationRequestStatus.CredentialReferenceInvalid:
                return Fail(StatusCodes.Status409Conflict, data,
                    "CONNECTOR_CREDENTIAL_CONFIGURATION_INVALID",
                    "Connector credential configuration is invalid, so credential material cannot " +
                    "be stored for it. Nothing was written.");

            // ── Our own preconditions for acting at all ──────────────────────
            case ConnectorConfigurationRequestStatus.AuditUnavailable:
                // FAIL CLOSED. A configuration write that cannot be recorded does not happen.
                return Fail(StatusCodes.Status500InternalServerError, data,
                    "CONFIGURATION_AUDIT_UNAVAILABLE",
                    "The change could not be recorded, so it was not attempted. Nothing was " +
                    "changed and the request may be retried.");

            // ── The credential store ─────────────────────────────────────────
            case ConnectorConfigurationRequestStatus.SecretStoreUnavailable:
                // CASE A: the failure happened BEFORE any write, provable by position in the
                // sequence rather than by classifying an error.
                return Fail(StatusCodes.Status503ServiceUnavailable, data,
                    "CONFIGURATION_SECRET_STORE_UNAVAILABLE",
                    "The credential service could not be reached before anything was changed. " +
                    "Nothing was written and the request may be retried.");

            case ConnectorConfigurationRequestStatus.SecretRejected:
                // CASE C: Vault provably applied nothing - but the DOCUMENT was persisted and the
                // epoch advanced. The body says so; the message must not imply a rollback.
                return Fail(StatusCodes.Status502BadGateway, data,
                    "CONFIGURATION_SECRET_REJECTED",
                    "The credential service refused the change and no credential was modified. The " +
                    "non-secret configuration WAS saved and the configuration revision advanced. " +
                    "Re-read the configuration before retrying the credential change.");

            case ConnectorConfigurationRequestStatus.SecretOutcomeUnknown:
            default:
                // CASE B: genuinely unknown. Never described as failed OR applied.
                return Fail(StatusCodes.Status503ServiceUnavailable, data,
                    "CONFIGURATION_SECRET_OUTCOME_UNKNOWN",
                    "The credential service did not return a usable outcome, so it is not known " +
                    "whether the credential changed. The non-secret configuration WAS saved, the " +
                    "connector is now blocked, and the pending change must be resolved through the " +
                    "secret-recovery surface.");
        }
    }

    private IActionResult Fail(
        int statusCode, ConnectorConfigurationWriteResponse data, string code, string message)
        => StatusCode(statusCode,
            ResponseHelper.ErrorWithData(HttpContext, data, new ApiError(code, message)));

    private IActionResult SourceUnsupported()
        => Conflict(ResponseHelper.Error(HttpContext, new ApiError(
            "CONFIGURATION_SOURCE_UNSUPPORTED",
            "This connector's source system declares no configurable fields, so it has no generic " +
            "configuration contract.")));

    private IActionResult ConnectorNotFound(Guid connectorId)
        => NotFound(ResponseHelper.Error(HttpContext,
            new ApiError("NOT_FOUND", $"Connector {connectorId} not found")));

    // The organization comes from the validated token and nowhere else.
    // ── Ownership transitions ─────────────────────────────────────────────────

    /// <summary>
    /// Projects a legacy connector's frozen configuration into the generic model.
    ///
    /// SEPARATE FROM PUT, DELIBERATELY. An ordinary write must never perform an ownership
    /// transition, however well-formed it is — a control an admin presses weekly is the wrong place
    /// to hide a one-way change to how a live connector is configured.
    ///
    /// NO BODY. Adoption's only input is what is already in the frozen snapshot, so a caller-
    /// supplied document, a force flag or an override field are impossible to SEND rather than
    /// merely rejected — the same reasoning that gave the D3C-C recovery POST no body.
    ///
    /// Nothing changes operationally: the connector keeps running on legacy until activation, and
    /// the credential is not touched at all.
    /// </summary>
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("{connectorId:guid}/configuration/adopt-legacy")]
    public async Task<IActionResult> AdoptLegacy(Guid connectorId)
    {
        var result = await adoption.AdoptAsync(
            RequireOrgId(), connectorId,
            Request.Headers.IfMatch.ToString(),
            new ConnectorConfigurationActor(
                HttpContext.User.FindFirst("sub")?.Value, HttpContext.TraceIdentifier),
            HttpContext.RequestAborted);

        switch (result.Status)
        {
            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.Success:
                // The new tag, so the caller can activate the exact revision it just created
                // without a re-read that could race another writer.
                Response.Headers.ETag =
                    ConnectorConfigurationETag.Format(result.ConfigurationRevision!.Value);
                return Ok(ResponseHelper.Ok(new
                {
                    connector_id = connectorId.ToString(),
                    adoption_state = ConnectorAdoptionState.LegacyAdoptionCandidate,
                    configuration_revision = result.ConfigurationRevision,
                    configuration_verified = false,
                    next_step = "Run activate-legacy to verify this configuration against the live "
                                + "instance. Until then the connector keeps running on its legacy "
                                + "configuration and cannot be edited.",
                }, HttpContext));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.NotFound:
                return NotFound(ResponseHelper.Error(HttpContext,
                    new ApiError("NOT_FOUND", "Connector not found.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.NotCandidate:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "ODOO_ADOPTION_NOT_CANDIDATE",
                    "This connector is not legacy-managed, so there is nothing to adopt.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.PreconditionRequired:
                return StatusCode(StatusCodes.Status428PreconditionRequired,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "PRECONDITION_REQUIRED",
                        "If-Match is required. Read the configuration first and send its ETag.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.PreconditionMalformed:
                return BadRequest(ResponseHelper.Error(HttpContext, new ApiError(
                    "PRECONDITION_MALFORMED",
                    "If-Match must be a single strong ETag in the configuration namespace.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.PreconditionFailed:
                return StatusCode(StatusCodes.Status412PreconditionFailed,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "PRECONDITION_FAILED",
                        "The connector is no longer at the revision you read.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.LegacyConfigurationInvalid:
                return UnprocessableEntity(ResponseHelper.Error(HttpContext,
                    [.. result.Errors.Select(e => new ApiError(
                        "ODOO_ADOPTION_LEGACY_CONFIGURATION_INVALID", e.Message, e.FieldKey))]));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.CredentialReferenceMissing:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "CONNECTOR_CREDENTIAL_REFERENCE_MISSING",
                    "This connector has no credential reference. Nothing was adopted.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.CredentialReferenceInvalid:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "CONNECTOR_CREDENTIAL_CONFIGURATION_INVALID",
                    "Connector credential configuration is invalid. Nothing was adopted.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.CredentialMissing:
                // DISTINCT from the two above and from the 503 below: the store answered, and the
                // secret is not there. Adopting anyway would produce a candidate that can never
                // verify while displaying as successfully adopted.
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "ODOO_ADOPTION_CREDENTIAL_MISSING",
                    "The connector's required credential is not present in the credential store, "
                    + "so this connector cannot be adopted. Nothing was changed.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.SecretStoreUnavailable:
                // Retryable, and therefore a different status entirely from "absent".
                return StatusCode(StatusCodes.Status503ServiceUnavailable,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "CONFIGURATION_SECRET_STORE_UNAVAILABLE",
                        "The credential service could not be reached. Nothing was changed and the "
                        + "request may be retried.")));

            case OrqentraApi.Connectors.Odoo.OdooAdoptionStatus.AuditUnavailable:
                return StatusCode(StatusCodes.Status500InternalServerError,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "CONFIGURATION_AUDIT_UNAVAILABLE",
                        "The change could not be recorded, so it was not attempted.")));

            default:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "ODOO_ADOPTION_CONFLICT",
                    "The connector changed while adoption was running. Nothing was adopted.")));
        }
    }

    /// <summary>
    /// THE CUTOVER. Tests the exact candidate revision against the live instance and, only on
    /// success, records verification — which sets the one-way ownership latch.
    ///
    /// MANAGE, AND THAT IS THE WHOLE POINT OF A SEPARATE ROUTE. Ordinary test-connection stays
    /// ConnectorOperate, and in the candidate state it tests the FROZEN LEGACY configuration and
    /// cannot verify anything. So a manager can check that the connector still works without being
    /// able to surrender legacy ownership, and there is exactly one route in the system that can
    /// perform first activation.
    ///
    /// It runs the SAME external test and the SAME verification CAS as ordinary verification. No
    /// forked Odoo logic, no second verification primitive, no activation column.
    /// </summary>
    [Authorize(Policy = ConnectorAuthorization.ManagePolicyName)]
    [HttpPost("{connectorId:guid}/configuration/activate-legacy")]
    public async Task<IActionResult> ActivateLegacy(Guid connectorId)
    {
        var result = await adoption.ActivateAsync(
            RequireOrgId(), connectorId,
            Request.Headers.IfMatch.ToString(),
            new ConnectorConfigurationActor(
                HttpContext.User.FindFirst("sub")?.Value, HttpContext.TraceIdentifier),
            HttpContext.RequestAborted);

        switch (result.Status)
        {
            case OrqentraApi.Connectors.Odoo.OdooActivationStatus.NotFound:
                return NotFound(ResponseHelper.Error(HttpContext,
                    new ApiError("NOT_FOUND", "Connector not found.")));

            case OrqentraApi.Connectors.Odoo.OdooActivationStatus.NotCandidate:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "ODOO_ADOPTION_NOT_CANDIDATE",
                    "This connector is not a legacy adoption candidate.")));

            case OrqentraApi.Connectors.Odoo.OdooActivationStatus.PreconditionRequired:
                return StatusCode(StatusCodes.Status428PreconditionRequired,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "PRECONDITION_REQUIRED",
                        "If-Match is required. Read the configuration first and send its ETag.")));

            case OrqentraApi.Connectors.Odoo.OdooActivationStatus.PreconditionMalformed:
                return BadRequest(ResponseHelper.Error(HttpContext, new ApiError(
                    "PRECONDITION_MALFORMED",
                    "If-Match must be a single strong ETag in the configuration namespace.")));

            case OrqentraApi.Connectors.Odoo.OdooActivationStatus.PreconditionFailed:
                return StatusCode(StatusCodes.Status412PreconditionFailed,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "PRECONDITION_FAILED",
                        "The connector is no longer at the revision you read.")));

            case OrqentraApi.Connectors.Odoo.OdooActivationStatus.AuditUnavailable:
                return StatusCode(StatusCodes.Status500InternalServerError,
                    ResponseHelper.Error(HttpContext, new ApiError(
                        "CONFIGURATION_AUDIT_UNAVAILABLE",
                        "The activation could not be recorded, so it was not attempted.")));

            case OrqentraApi.Connectors.Odoo.OdooActivationStatus.Blocked:
                return Conflict(ResponseHelper.Error(HttpContext, new ApiError(
                    "CONNECTOR_CONFIGURATION_NOT_VERIFIED",
                    result.Message ?? "This connector cannot be activated in its current state.")));
        }

        // 200 for every remaining outcome, INCLUDING the ones that did not activate.
        //
        // Nothing failed in those cases — a connection genuinely succeeded, or genuinely did not.
        // The body carries both facts separately because after a concurrent write they became
        // different statements, and a client that saw only "success" would walk away from a
        // connector that never executes.
        var activated = result.Status == OrqentraApi.Connectors.Odoo.OdooActivationStatus.Activated;
        if (activated)
        {
            Response.Headers.ETag =
                ConnectorConfigurationETag.Format(result.TestedConfigurationRevision!.Value);
        }

        return Ok(ResponseHelper.Ok(new
        {
            connector_id = connectorId.ToString(),
            connection_succeeded = result.ConnectionSucceeded,
            verification_applied = result.VerificationApplied,
            verification_outcome = result.Status switch
            {
                OrqentraApi.Connectors.Odoo.OdooActivationStatus.Activated => "verified",
                OrqentraApi.Connectors.Odoo.OdooActivationStatus.ConnectionFailed => "connection_failed",
                OrqentraApi.Connectors.Odoo.OdooActivationStatus.ConfigurationChangedDuringVerification
                    => "configuration_changed_during_verification",
                OrqentraApi.Connectors.Odoo.OdooActivationStatus.SecretMutationStarted
                    => "secret_mutation_started_during_verification",
                _ => "not_verified",
            },
            tested_configuration_revision = result.TestedConfigurationRevision,
            current_configuration_revision = result.CurrentConfigurationRevision,
            configuration_verified = activated,
            adoption_state = activated
                ? ConnectorAdoptionState.GenericActive
                : ConnectorAdoptionState.LegacyAdoptionCandidate,
            message = result.Message,
        }, HttpContext));
    }

    private string RequireOrgId() => HttpContext.RequireOrganizationId();
}
