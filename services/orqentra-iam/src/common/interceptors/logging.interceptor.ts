import {
  CallHandler,
  ExecutionContext,
  Injectable,
  NestInterceptor,
} from '@nestjs/common';
import { InjectPinoLogger, PinoLogger } from 'nestjs-pino';
import { Observable, tap } from 'rxjs';
import type { Request } from 'express';
import { randomUUID } from 'crypto';
import type { JwtPayload } from '../../auth/jwt/jwt-payload.interface.js';

/**
 * Attaches a request_id and organization_id to every log line within a
 * request's lifecycle. The request_id is taken from x-request-id if present
 * (injected by the Kong gateway), or generated locally for dev/test.
 */
@Injectable()
export class LoggingInterceptor implements NestInterceptor {
  constructor(
    @InjectPinoLogger(LoggingInterceptor.name)
    private readonly logger: PinoLogger,
  ) {}

  intercept(context: ExecutionContext, next: CallHandler): Observable<unknown> {
    const req = context
      .switchToHttp()
      .getRequest<Request & { requestId?: string; user?: JwtPayload }>();

    const requestId =
      (req.headers['x-request-id'] as string | undefined) ?? randomUUID();
    const organizationId = req.user?.org ?? 'unauthenticated';

    // Attach to request so filters and guards can read it.
    req.requestId = requestId;

    const start = Date.now();

    return next.handle().pipe(
      tap({
        next: () => {
          this.logger.assign({ request_id: requestId, organization_id: organizationId });
          this.logger.info(
            { method: req.method, path: req.path, duration_ms: Date.now() - start },
            'request.completed',
          );
        },
        error: (err: unknown) => {
          this.logger.assign({ request_id: requestId, organization_id: organizationId });
          this.logger.warn(
            { method: req.method, path: req.path, duration_ms: Date.now() - start },
            err instanceof Error ? err.message : 'request.error',
          );
        },
      }),
    );
  }
}
