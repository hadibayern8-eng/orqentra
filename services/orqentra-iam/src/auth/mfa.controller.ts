import {
  Body,
  Controller,
  Get,
  HttpCode,
  HttpStatus,
  Post,
  Req,
  Res,
  UseGuards,
} from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import type { Request, Response } from 'express';
import { RateLimitService } from '../redis/rate-limit.service.js';
import { CurrentUser } from '../common/decorators/current-user.decorator.js';
import { MfaAuthService } from './mfa-auth.service.js';
import type { EnrollmentProvisioning, MfaStatus } from './mfa-auth.service.js';
import { MfaDisableDto, MfaEnrollConfirmDto, MfaEnrollDto, MfaVerifyDto } from './dto/mfa.dto.js';
import { JwtAuthGuard } from './guards/jwt-auth.guard.js';
import type { JwtPayload } from './jwt/jwt-payload.interface.js';
import { refreshCookieMaxAgeMs, setRefreshCookie } from './refresh-cookie.js';
import type { AccessTokenResponse } from './auth.controller.js';

/**
 * The MFA HTTP surface, under /v1/auth/mfa.
 *
 * <p>
 * HTTP only: read the request, call one orchestration method, shape the response. No branching on
 * factor state, no session decisions, and no interpretation of failures — every unsuccessful path
 * arrives here as an exception that is already the correct, deliberately uninformative shape.
 * </p>
 *
 * <p>
 * Lives in AuthModule rather than MfaModule so that the module graph stays acyclic: this needs
 * AuthService to mint sessions, and AuthService needs the MFA primitives to decide whether a login
 * requires a second factor. MfaModule supplies the primitives and depends on nothing here.
 * </p>
 */
@Controller('auth/mfa')
export class MfaController {
  constructor(
    private readonly mfaAuth: MfaAuthService,
    private readonly config: ConfigService,
  ) {}

  /**
   * Request context, including the socket-derived rate-limit identity.
   *
   * The authenticated MFA endpoints throttle too — a valid token must not be an unlimited
   * password oracle — so they need the same clientIp discipline as login.
   */
  private metaFor(req: Request): {
    ipAddress: string | null;
    userAgent: string | null;
    clientIp: string;
  } {
    return {
      ipAddress: req.ip ?? null,
      userAgent: (req.headers['user-agent'] as string | undefined) ?? null,
      // Socket address, never a forwarded header — see RateLimitService.clientIp.
      clientIp: RateLimitService.clientIp(req),
    };
  }

  /**
   * The caller's current MFA configuration, for Settings → Security.
   *
   * Read from the ACTIVE FACTOR, which is the authority. Neither the token's `amr` claim nor
   * `user_sessions.mfa_method` is consulted: both describe how a session authenticated in the
   * past, and neither tracks a factor added or removed since.
   */
  @UseGuards(JwtAuthGuard)
  @Get('status')
  @HttpCode(HttpStatus.OK)
  status(@CurrentUser() user: JwtPayload): Promise<MfaStatus> {
    return this.mfaAuth.status(user);
  }

  /**
   * Starts enrollment. Requires a valid access token AND the account password.
   *
   * The response carries the provisioning secret in two forms — the otpauth URI for the QR code
   * and the Base32 manual key — and is the only time either is available.
   */
  @UseGuards(JwtAuthGuard)
  @Post('enroll')
  @HttpCode(HttpStatus.OK)
  enroll(
    @Body() body: MfaEnrollDto,
    @Req() req: Request,
    @CurrentUser() user: JwtPayload,
  ): Promise<EnrollmentProvisioning> {
    return this.mfaAuth.beginEnrollment(user, body, this.metaFor(req));
  }

  /**
   * Activates the pending factor and returns the recovery codes — once, and never again.
   *
   * Issues no token and sets no cookie: this call revokes every refresh family the user has,
   * including the caller's own. See MfaAuthService.confirmEnrollment for why a replacement session
   * would be the wrong thing to hand back.
   */
  @UseGuards(JwtAuthGuard)
  @Post('enroll/confirm')
  @HttpCode(HttpStatus.OK)
  confirm(
    @Body() body: MfaEnrollConfirmDto,
    @Req() req: Request,
    @CurrentUser() user: JwtPayload,
  ): Promise<{ recoveryCodes: string[] }> {
    return this.mfaAuth.confirmEnrollment(user, body, this.metaFor(req));
  }

  /**
   * Second leg of login. Deliberately UNAUTHENTICATED — there is no access token yet, and there
   * must not be: the password leg issued a challenge and nothing else.
   *
   * The challenge is the credential that carries identity here, which is why it is opaque,
   * server-backed, single-use and short-lived rather than a signed assertion the client holds.
   *
   * On success this sets the SAME refresh cookie as password-only login, through the same helper.
   * A second, MFA-specific cookie policy would be a second thing to keep correct.
   */
  @Post('verify')
  @HttpCode(HttpStatus.OK)
  async verify(
    @Body() body: MfaVerifyDto,
    @Req() req: Request,
    @Res({ passthrough: true }) res: Response,
  ): Promise<AccessTokenResponse> {
    const tokens = await this.mfaAuth.completeChallenge(body, this.metaFor(req));

    setRefreshCookie(res, this.config, tokens.refreshToken, refreshCookieMaxAgeMs(this.config));

    // Deliberately omits refreshToken: it travels only as the HttpOnly cookie.
    return { accessToken: tokens.accessToken, expiresIn: tokens.expiresIn };
  }

  /**
   * Self-service disable. Password AND a second factor; 204 with no body.
   *
   * Issues no tokens. Like confirm, this revokes every refresh family, so the caller's own session
   * ends here.
   */
  @UseGuards(JwtAuthGuard)
  @Post('disable')
  @HttpCode(HttpStatus.NO_CONTENT)
  disable(
    @Body() body: MfaDisableDto,
    @Req() req: Request,
    @CurrentUser() user: JwtPayload,
  ): Promise<void> {
    return this.mfaAuth.disable(user, body, this.metaFor(req));
  }
}
