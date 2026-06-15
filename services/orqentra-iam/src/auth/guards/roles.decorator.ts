import { SetMetadata } from '@nestjs/common';
import type { UserRole } from '../../users/entities/user.entity.js';

export const ROLES_KEY = 'roles';

/**
 * Declares which roles may access a route or controller.
 * Must be used together with RbacGuard.
 *
 * Usage:
 *   @Roles('admin', 'super_admin')
 *   @UseGuards(JwtAuthGuard, RbacGuard)
 *   @Delete(':id')
 *   deleteOrg() { ... }
 */
export const Roles = (...roles: UserRole[]) => SetMetadata(ROLES_KEY, roles);
