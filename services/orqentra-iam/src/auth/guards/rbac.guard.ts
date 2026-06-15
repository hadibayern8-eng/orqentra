import {
  CanActivate,
  ExecutionContext,
  ForbiddenException,
  Injectable,
} from '@nestjs/common';
import { Reflector } from '@nestjs/core';
import type { Request } from 'express';
import { ROLES_KEY } from './roles.decorator.js';
import type { JwtPayload } from '../jwt/jwt-payload.interface.js';
import { ErrorCode } from '@orqentra/shared-types';

/**
 * RBAC guard — enforces role requirements declared via @Roles().
 *
 * Must be used AFTER JwtAuthGuard so request.user is populated.
 * If no @Roles() decorator is present the route is accessible to any
 * authenticated user.
 *
 * Full OPA-based policy enforcement is handled at the Kong gateway layer.
 * This guard is the in-process defence-in-depth check.
 */
@Injectable()
export class RbacGuard implements CanActivate {
  constructor(private readonly reflector: Reflector) {}

  canActivate(context: ExecutionContext): boolean {
    const requiredRoles = this.reflector.getAllAndOverride<string[]>(ROLES_KEY, [
      context.getHandler(),
      context.getClass(),
    ]);

    // No role restriction — any authenticated user may proceed.
    if (!requiredRoles || requiredRoles.length === 0) {
      return true;
    }

    const request = context.switchToHttp().getRequest<Request & { user?: JwtPayload }>();
    const user = request.user;

    if (!user?.role) {
      throw new ForbiddenException({
        code: ErrorCode.AUTH_INSUFFICIENT_ROLE,
        message: 'Access denied — role claim missing from token',
      });
    }

    if (!requiredRoles.includes(user.role)) {
      throw new ForbiddenException({
        code: ErrorCode.AUTH_INSUFFICIENT_ROLE,
        message: `Access denied — required role: ${requiredRoles.join(' | ')}`,
      });
    }

    return true;
  }
}
