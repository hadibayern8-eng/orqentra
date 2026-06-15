import { Injectable, UnauthorizedException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { PassportStrategy } from '@nestjs/passport';
import { ExtractJwt, Strategy } from 'passport-jwt';
import { JwtPayload } from './jwt-payload.interface.js';
import { ErrorCode } from '@orqentra/shared-types';

/**
 * Passport strategy for RS256 JWT access tokens.
 *
 * - Tokens are extracted from the Authorization: Bearer header.
 * - Signature verification uses the RS256 public key loaded from JWT_PUBLIC_KEY.
 * - Validated payload is attached to request.user for downstream guards.
 * - Does NOT validate refresh tokens — those are handled separately.
 */
@Injectable()
export class JwtStrategy extends PassportStrategy(Strategy, 'jwt') {
  constructor(config: ConfigService) {
    super({
      jwtFromRequest: ExtractJwt.fromAuthHeaderAsBearerToken(),
      ignoreExpiration: false,
      algorithms: ['RS256'],
      secretOrKey: config.getOrThrow<string>('JWT_PUBLIC_KEY').replace(/\\n/g, '\n'),
    });
  }

  validate(payload: JwtPayload): JwtPayload {
    if (!payload.sub || !payload.org || !payload.role) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Token payload is missing required claims',
      });
    }
    return payload;
  }
}
