using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using OrqentraApi.Common;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Filters;

public sealed class GlobalExceptionFilter(ILogger<GlobalExceptionFilter> logger) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        var (statusCode, errors) = Map(context.Exception);

        logger.LogError(
            context.Exception,
            "Unhandled exception on {Method} {Path}",
            context.HttpContext.Request.Method,
            context.HttpContext.Request.Path);

        var requestId = context.HttpContext.Items[RequestIdMiddlewareKeys.RequestId] as string
                        ?? Guid.NewGuid().ToString();
        var orgId = context.HttpContext.Items[OrganizationContextKeys.OrganizationId] as string;

        var envelope = new ApiResponse<object>(
            Data: null,
            Meta: new ApiMeta(
                RequestId: requestId,
                Timestamp: DateTimeOffset.UtcNow,
                ApiVersion: "1",
                OrganizationId: orgId),
            Pagination: null,
            Errors: errors);

        context.Result = new ObjectResult(envelope) { StatusCode = statusCode };
        context.ExceptionHandled = true;
    }

    private static (int StatusCode, IReadOnlyList<ApiError> Errors) Map(Exception exception)
        => exception switch
        {
            // ── Connector secret-store failures (Phase C) ────────────────────────────────
            // Vault infrastructure/auth failure: unavailable, sealed, token invalid/expired,
            // permission denied, or request timeout. Always fails closed — there is no fallback to
            // PostgreSQL and no mock mode. The client-visible message is a FIXED generic string:
            // the exception's own message can carry Vault status codes and path detail, so it is
            // never returned to the caller (it is still logged server-side above).
            VaultSecretStoreException => (StatusCodes.Status503ServiceUnavailable,
                [new ApiError("SECRET_STORE_UNAVAILABLE",
                    "Connector credential service is temporarily unavailable.")]),

            // Credential reference is malformed, non-canonical, or does not belong to the
            // environment/organization/connector it is attached to. This is a connector
            // CONFIGURATION fault detected before any Vault call — not a transient outage.
            // Expected vs actual identifiers are never disclosed to the caller.
            CredentialReferenceException => (StatusCodes.Status409Conflict,
                [new ApiError("CONNECTOR_CREDENTIAL_CONFIGURATION_INVALID",
                    "Connector credential configuration is invalid.")]),

            // A connector whose persisted source_system has no registered adapter. A CONFIGURATION
            // condition like CredentialReferenceException above, not a server fault — so 409
            // rather than the 500 the default arm would produce. The capabilities route handles
            // this case explicitly via TryResolve; this arm exists so a future caller that uses
            // Resolve() still gets a truthful status instead of a misleading INTERNAL_ERROR.
            // The message names only the source system, which the caller can already read from
            // its own connector record.
            ConnectorAdapterNotFoundException canfe => (StatusCodes.Status409Conflict,
                [new ApiError("UNSUPPORTED_CONNECTOR_SOURCE",
                    $"No connector adapter is registered for source_system '{canfe.SourceSystem}'.")]),

            // An operation invoked on an adapter that does not declare it. Phase B exposes no
            // execution route, so this is unreachable from the API today; mapped now so it can
            // never surface as a 500 when Phase C adds execution.
            ConnectorOperationNotSupportedException conse => (StatusCodes.Status422UnprocessableEntity,
                [new ApiError("CONNECTOR_OPERATION_NOT_SUPPORTED",
                    $"Connector '{conse.SourceSystem}' does not support the {conse.Operation} operation.")]),

            // A legacy Odoo route that carries no connector id was used by an organization owning
            // several Odoo instances. 409 rather than picking one: an arbitrary choice would run
            // the operation against the wrong instance's credentials and state. The candidate
            // connector ids are returned because the caller already owns and can list them, and
            // they are exactly what is needed to retry unambiguously.
            AmbiguousConnectorInstanceException acie => (StatusCodes.Status409Conflict,
                [new ApiError("AMBIGUOUS_CONNECTOR_INSTANCE",
                    $"{acie.Message} Candidate connector ids: " +
                    string.Join(", ", acie.CandidateConnectorIds))]),

            // RUNTIME EVENT-TYPE H1b (D-H1-2). A run refused at admission because the connector's stored
            // event_type_definitions do not cover what the frozen run can emit. 409: the connector's STATE
            // conflicts with the operation, and nothing was attempted. The message carries only the closed
            // reason and the missing catalog identifiers — never model names, configuration, credentials or
            // the stored declaration. Distinct from the per-event pipeline code CONNECTOR_UNKNOWN_EVENT_TYPE.
            ConnectorEventTypeCoverageIncompleteException cov => (StatusCodes.Status409Conflict,
                [new ApiError(cov.ErrorCode, cov.Message)]),

            // D-SI-1. A NEW emitting execution of a DISABLED connector, refused at admission before any credential read,
            // source call, run row or dispatch. 409 for the same reason as coverage: the connector's STATE conflicts with
            // the operation. Fixed message — nothing about the connector beyond "disabled".
            ConnectorDisabledException dis => (StatusCodes.Status409Conflict,
                [new ApiError(dis.ErrorCode, dis.Message)]),

            // RUNTIME EVENT-TYPE H1c. A PUT whose event_type_definitions would no longer cover what the connector's
            // CURRENT NORMAL plan can emit. The same code and status as the run refusal (D-H1-2); nothing was written.
            ConnectorDeclarationCoverageIncompleteException dcov => (StatusCodes.Status409Conflict,
                [new ApiError(dcov.ErrorCode, dcov.Message)]),

            ValidationException ve => (StatusCodes.Status422UnprocessableEntity,
                [new ApiError("VALIDATION_ERROR", ve.Message)]),

            ArgumentException ae => (StatusCodes.Status400BadRequest,
                [new ApiError("BAD_REQUEST", ae.Message)]),

            UnauthorizedAccessException => (StatusCodes.Status401Unauthorized,
                [new ApiError("UNAUTHORIZED", "Authentication required")]),

            KeyNotFoundException knfe => (StatusCodes.Status404NotFound,
                [new ApiError("NOT_FOUND", knfe.Message)]),

            InvalidOperationException ioe => (StatusCodes.Status409Conflict,
                [new ApiError("CONFLICT", ioe.Message)]),

            JsonException => (StatusCodes.Status400BadRequest,
                [new ApiError("INVALID_JSON", "Request body is not valid JSON")]),

            NotImplementedException => (StatusCodes.Status501NotImplemented,
                [new ApiError("NOT_IMPLEMENTED", "This endpoint is not yet implemented")]),

            _ => (StatusCodes.Status500InternalServerError,
                [new ApiError("INTERNAL_ERROR", "An unexpected error occurred")])
        };
}
