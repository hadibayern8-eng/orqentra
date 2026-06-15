import { Injectable } from '@nestjs/common';
import { AuthGuard } from '@nestjs/passport';

/**
 * Applies JWT RS256 authentication to a route.
 *
 * Usage:
 *   @UseGuards(JwtAuthGuard)
 *   @Get('profile')
 *   getProfile(@CurrentUser() user: JwtPayload) { ... }
 *
 * Returns HTTP 401 if the token is missing, expired, or has an invalid signature.
 */
@Injectable()
export class JwtAuthGuard extends AuthGuard('jwt') {}
