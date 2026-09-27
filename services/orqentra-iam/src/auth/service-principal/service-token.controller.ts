import { Body, Controller, HttpCode, HttpStatus, Post, Req } from '@nestjs/common';
import type { Request } from 'express';
import { RateLimitService } from '../../redis/rate-limit.service.js';
import { ServicePrincipalService } from './service-principal.service.js';
import {
  ServiceTokenRequestDto,
  type ServiceTokenResponse,
} from './dto/service-token.dto.js';

/**
 * The service-principal token surface, at POST /v1/auth/service-token.
 *
 * <p>
 * Shares the `auth` prefix with AuthController and sits alongside MfaController's `auth/mfa`,
 * which is the established pattern here for splitting one route family across controllers by
 * concern. It lives in its own controller specifically so it can be CONDITIONALLY REGISTERED: when
 * no service principal is configured this class is never handed to Nest, the router never maps the
 * path, and the route answers an ordinary 404 with no surface to probe. A configuration flag on a
 * mapped route that then refused service would be a worse design — the endpoint would still exist.
 * </p>
 *
 * <p>
 * DELIBERATELY UNAUTHENTICATED in the bearer sense, like login: the credential IS the body. There
 * is no JwtAuthGuard here, and there must not be — a caller that already held an Orqentra token
 * would have no reason to ask for one.
 * </p>
 *
 * <p>
 * HTTP only: read the request, call one orchestration method, return its result. Every failure
 * arrives as an exception that is already the correct, deliberately uninformative shape.
 * </p>
 */
@Controller('auth')
export class ServiceTokenController {
  constructor(private readonly servicePrincipal: ServicePrincipalService) {}

  @Post('service-token')
  @HttpCode(HttpStatus.OK)
  issue(
    @Body() body: ServiceTokenRequestDto,
    @Req() req: Request,
  ): Promise<ServiceTokenResponse> {
    return this.servicePrincipal.issueToken(body, {
      // Socket address, never a forwarded header: a caller able to choose its own rate-limit
      // bucket has no rate limit. See RateLimitService.clientIp.
      clientIp: RateLimitService.clientIp(req),
    });
  }
}
