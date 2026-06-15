import {
  CallHandler,
  ExecutionContext,
  Injectable,
  NestInterceptor,
} from '@nestjs/common';
import { Observable } from 'rxjs';
import type { Request } from 'express';
import { assertOrganizationId } from '@orqentra/shared-events';
import type { JwtPayload } from '../../auth/jwt/jwt-payload.interface.js';

/**
 * Extracts organization_id from the JWT payload and stores it on the request
 * object so it is available to controllers and services without needing to
 * re-parse the token.
 *
 * This interceptor runs after JwtAuthGuard — request.user is guaranteed to
 * be present when this interceptor is active on authenticated routes.
 *
 * The PostgreSQL RLS session variable (app.current_organization_id) is set at
 * the repository layer per-query, not here, because NestJS interceptors do
 * not have access to the TypeORM connection pool at this point.
 */
@Injectable()
export class OrgIsolationInterceptor implements NestInterceptor {
  intercept(context: ExecutionContext, next: CallHandler): Observable<unknown> {
    const req = context
      .switchToHttp()
      .getRequest<Request & { organizationId?: string; user?: JwtPayload }>();

    if (req.user?.org) {
      // Validate and attach — throws OrganizationIdMissingError if empty.
      assertOrganizationId(req.user.org);
      req.organizationId = req.user.org;
    }

    return next.handle();
  }
}
