using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using OrqentraApi.Common;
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
