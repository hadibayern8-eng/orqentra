using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using OrqentraApi.Common;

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
