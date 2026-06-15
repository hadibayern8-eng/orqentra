import { createParamDecorator, ExecutionContext } from '@nestjs/common';
import type { Request } from 'express';

/**
 * Extracts the organization_id from the request.
 * Populated by OrgIsolationInterceptor after JWT validation.
 *
 * Prefer this over reading req.user.org directly in controllers —
 * this is the single canonical place to read the tenant identifier.
 *
 * Usage:
 *   @Get('profile')
 *   @UseGuards(JwtAuthGuard)
 *   getProfile(@OrganizationId() orgId: string) { ... }
 */
export const OrganizationId = createParamDecorator(
  (_data: unknown, ctx: ExecutionContext): string => {
    const request = ctx
      .switchToHttp()
      .getRequest<Request & { organizationId?: string }>();
    return request.organizationId ?? '';
  },
);
