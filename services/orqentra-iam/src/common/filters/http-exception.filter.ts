import {
  ArgumentsHost,
  Catch,
  ExceptionFilter,
  HttpException,
  HttpStatus,
} from '@nestjs/common';
import type { Response, Request } from 'express';
import { singleErrorResponse } from '@orqentra/shared-events';
import { ErrorCode } from '@orqentra/shared-types';

type HttpExceptionBody = {
  code?: string;
  message?: string;
  field?: string;
};

/**
 * Maps every HttpException to the standard ApiResponse error envelope.
 * Applied globally in main.ts so all error responses have a consistent shape.
 *
 * The filter reads request.requestId and request.organizationId set by
 * LoggingInterceptor (or falls back to 'unknown').
 */
@Catch(HttpException)
export class HttpExceptionFilter implements ExceptionFilter {
  catch(
    exception: HttpException,
    host: ArgumentsHost,
  ): void {
    const ctx = host.switchToHttp();
    const response = ctx.getResponse<Response>();
    const request = ctx.getRequest<
      Request & { requestId?: string; organizationId?: string }
    >();

    const status = exception.getStatus();
    const body = exception.getResponse();

    const { code, message, field } = this.extractError(body, status);

    response.status(status).json(
      singleErrorResponse(
        code,
        message,
        request.requestId ?? 'unknown',
        request.organizationId ?? 'unknown',
        field,
      ),
    );
  }

  private extractError(
    body: string | object,
    status: number,
  ): { code: string; message: string; field?: string } {
    if (typeof body === 'object' && body !== null) {
      const typed = body as HttpExceptionBody;
      return {
        code: typed.code ?? this.statusToCode(status),
        message: typed.message ?? 'An error occurred',
        field: typed.field,
      };
    }

    return {
      code: this.statusToCode(status),
      message: typeof body === 'string' ? body : 'An error occurred',
    };
  }

  private statusToCode(status: number): string {
    switch (status) {
      case HttpStatus.UNAUTHORIZED:
        return ErrorCode.AUTH_TOKEN_INVALID;
      case HttpStatus.FORBIDDEN:
        return ErrorCode.AUTH_INSUFFICIENT_ROLE;
      case HttpStatus.NOT_FOUND:
        return ErrorCode.ORG_NOT_FOUND;
      case HttpStatus.SERVICE_UNAVAILABLE:
        return ErrorCode.SERVICE_UNAVAILABLE;
      default:
        return ErrorCode.INTERNAL_ERROR;
    }
  }
}
