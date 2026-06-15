import { createParamDecorator, ExecutionContext } from '@nestjs/common';
import type { Request } from 'express';
import type { JwtPayload } from '../../auth/jwt/jwt-payload.interface.js';

/**
 * Extracts the authenticated user's JWT payload from the request.
 * Only valid on routes protected by JwtAuthGuard.
 *
 * Usage:
 *   @Get('me')
 *   @UseGuards(JwtAuthGuard)
 *   getMe(@CurrentUser() user: JwtPayload) { ... }
 */
export const CurrentUser = createParamDecorator(
  (_data: unknown, ctx: ExecutionContext): JwtPayload => {
    const request = ctx
      .switchToHttp()
      .getRequest<Request & { user?: JwtPayload }>();
    // request.user is set by PassportStrategy.validate() — guaranteed present after JwtAuthGuard.
    return request.user as JwtPayload;
  },
);
