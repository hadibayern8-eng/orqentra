import {
  Body,
  Controller,
  HttpCode,
  HttpStatus,
  Post,
  Req,
  Res,
  UnauthorizedException,
  UseGuards,
} from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import type { Request, Response } from 'express';
import { ErrorCode } from '@orqentra/shared-types';
import { RateLimitService } from '../redis/rate-limit.service.js';
import { AuthService } from './auth.service.js';
import { LoginDto } from './dto/login.dto.js';
import { RegisterOrgAdminDto } from './dto/register-org-admin.dto.js';
import { JwtAuthGuard } from './guards/jwt-auth.guard.js';
import { CurrentUser } from '../common/decorators/current-user.decorator.js';
import type { JwtPayload } from './jwt/jwt-payload.interface.js';
import {
  clearRefreshCookie,
  readRefreshCookie,
  refreshCookieMaxAgeMs,
  setRefreshCookie,
} from './refresh-cookie.js';

/**
 * Access tokens are returned in the response body; refresh tokens NEVER are.
 *
 * The refresh credential travels only as an HttpOnly cookie, so JavaScript on the page cannot
 * read it and an XSS cannot exfiltrate it. Clients hold the short-lived access token in memory
 * and rely on the cookie being sent automatically to /v1/auth/refresh.
 */
export interface AccessTokenResponse {
  accessToken: string;
  expiresIn: number;
}

/**
 * The password leg succeeded but the account has an active second factor.
 *
 * <p>
 * Note what is NOT here: no accessToken, no refreshToken, not even as null. The two responses are
 * separate types with no overlapping token fields, so a client cannot read `accessToken` off this
 * one and get a defined-but-empty value — the property is genuinely absent from the JSON. A
 * `{ accessToken: null }` shape would invite exactly the bug where a client treats the presence of
 * the key as evidence that it is authenticated.
 * </p>
 *
 * <p>
 * `mfaRequired` is a literal true rather than a boolean, so it discriminates the union at compile
 * time as well as at runtime.
 * </p>
 */
export interface MfaChallengeResponse {
  mfaRequired: true;
  challengeToken: string;
  expiresIn: number;
}

export type LoginResponse = AccessTokenResponse | MfaChallengeResponse;

@Controller('auth')
export class AuthController {
  constructor(
    private readonly authService: AuthService,
    private readonly config: ConfigService,
  ) {}

  /** Refresh cookie lifetime tracks the session's absolute ceiling. */
  private refreshCookieMaxAgeMs(): number {
    return refreshCookieMaxAgeMs(this.config);
  }

  @Post('register')
  @HttpCode(HttpStatus.CREATED)
  register(
    @Body() body: RegisterOrgAdminDto,
  ): Promise<{ userId: string; email: string }> {
    return this.authService.registerOrgAdmin(body);
  }

  /**
   * Submits a password. Returns EITHER an authenticated session or an MFA challenge.
   *
   * The two outcomes are built as separate object literals rather than one object with optional
   * fields, so the MFA response provably has no token properties on it at all.
   */
  @Post('login')
  @HttpCode(HttpStatus.OK)
  async login(
    @Body() body: LoginDto,
    @Req() req: Request,
    @Res({ passthrough: true }) res: Response,
  ): Promise<LoginResponse> {
    const result = await this.authService.login(body, {
      ipAddress: req.ip ?? null,
      userAgent: (req.headers['user-agent'] as string | undefined) ?? null,
      // The rate-limit identity, read from the socket. Never req.ip, which Express derives from
      // X-Forwarded-For once a proxy is trusted — letting the caller pick their own bucket.
      clientIp: RateLimitService.clientIp(req),
    });

    if (result.outcome === 'mfa_required') {
      // No session exists yet, so there is no refresh cookie to set. Falling through to
      // setRefreshCookie here would be the whole bug this branch exists to prevent.
      return {
        mfaRequired: true,
        challengeToken: result.challengeToken,
        expiresIn: result.expiresIn,
      };
    }

    setRefreshCookie(res, this.config, result.refreshToken, this.refreshCookieMaxAgeMs());

    // Deliberately omits refreshToken.
    return { accessToken: result.accessToken, expiresIn: result.expiresIn };
  }

  /**
   * Reads the refresh credential from the cookie only — never from the body or a query
   * parameter, so it cannot end up in a URL, a proxy log, or a referrer header.
   */
  @Post('refresh')
  @HttpCode(HttpStatus.OK)
  async refresh(
    @Req() req: Request,
    @Res({ passthrough: true }) res: Response,
  ): Promise<AccessTokenResponse> {
    const rawToken = readRefreshCookie(req);
    if (!rawToken) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_REFRESH_INVALID,
        message: 'Invalid refresh token',
      });
    }

    try {
      const tokens = await this.authService.refresh(rawToken, {
        ipAddress: req.ip ?? null,
        userAgent: (req.headers['user-agent'] as string | undefined) ?? null,
      });

      setRefreshCookie(res, this.config, tokens.refreshToken, this.refreshCookieMaxAgeMs());
      return { accessToken: tokens.accessToken, expiresIn: tokens.expiresIn };
    } catch (err) {
      // The cookie is dead whatever the reason — expired, revoked, or a replay that just
      // revoked the family. Clearing it stops the browser resending a credential that can only
      // fail. It reveals nothing: the error body is identical in every case.
      clearRefreshCookie(res, this.config);
      throw err;
    }
  }

  @UseGuards(JwtAuthGuard)
  @Post('logout')
  @HttpCode(HttpStatus.NO_CONTENT)
  async logout(
    @Req() req: Request,
    @Res({ passthrough: true }) res: Response,
    @CurrentUser() user: JwtPayload,
  ): Promise<void> {
    const rawToken = readRefreshCookie(req);

    // Database family revocation is the authoritative half; the cookie clear is only client
    // hygiene. A cleared cookie with a live family would still leave every issued refresh token
    // usable by anyone who captured one.
    if (rawToken) {
      await this.authService.logout(rawToken, user.org);
    }

    clearRefreshCookie(res, this.config);
  }
}
