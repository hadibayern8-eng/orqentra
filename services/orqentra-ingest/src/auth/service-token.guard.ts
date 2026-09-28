import {
  CanActivate,
  createParamDecorator,
  ExecutionContext,
  Inject,
  Injectable,
  InternalServerErrorException,
  Logger,
  UnauthorizedException,
} from '@nestjs/common';
import type { Request, Response } from 'express';
import { ServiceTokenVerifier, VerifiedServicePrincipal } from './service-token-verifier';

/** DI token for the one configured S3a verifier. */
export const SERVICE_TOKEN_VERIFIER = Symbol('orqentra-ingest.service-token-verifier');

/**
 * The trusted carrier from the guard to the handler. MODULE-PRIVATE: nothing outside this file can write it,
 * so a principal on a request can only have been put there by {@link ServiceTokenGuard} after the real
 * verifier accepted a token. It is non-enumerable, non-writable and non-configurable once set.
 */
const VERIFIED_PRINCIPAL = Symbol('orqentra-ingest.verified-service-principal');

/** A bearer credential and nothing else: the exact scheme, one space, one token, no trailing text. */
const BEARER = /^Bearer ([^\s]+)$/;

/** The one refusal. Every authentication failure produces exactly this, so none is an oracle. */
function unauthorized(response: Response): UnauthorizedException {
  response.setHeader('WWW-Authenticate', 'Bearer');
  return new UnauthorizedException({ statusCode: 401, message: 'Unauthorized' });
}

/**
 * ITEM 12, S5a — ROUTE-LOCAL service-token authentication for POST /v1/events.
 *
 * Applied with @UseGuards on that one handler, never globally: /health and /health/ready stay anonymous.
 * It requires exactly `Authorization: Bearer <token>`, hands the token to the real S3a
 * {@link ServiceTokenVerifier}, and on success attaches the frozen verified principal through the
 * module-private carrier and REMOVES the Authorization header from the request, so nothing downstream can
 * re-parse it and the raw token is held no longer than the verification. Every refusal — missing header,
 * wrong scheme, and every verifier rejection — is the same 401 body with `WWW-Authenticate: Bearer`; only a
 * closed category is logged.
 */
@Injectable()
export class ServiceTokenGuard implements CanActivate {
  private readonly logger = new Logger(ServiceTokenGuard.name);

  constructor(@Inject(SERVICE_TOKEN_VERIFIER) private readonly verifier: ServiceTokenVerifier) {}

  canActivate(context: ExecutionContext): boolean {
    const http = context.switchToHttp();
    const request = http.getRequest<Request>();
    const response = http.getResponse<Response>();

    const header = request.headers.authorization;
    const match = typeof header === 'string' ? BEARER.exec(header) : null;

    let category: string;
    if (!match) {
      category = header === undefined ? 'missing' : 'scheme';
    } else {
      const result = this.verifier.verify(match[1]);
      if (result.ok) {
        Object.defineProperty(request, VERIFIED_PRINCIPAL, {
          value: result.principal,
          enumerable: false,
          writable: false,
          configurable: false,
        });
        delete request.headers.authorization;
        return true;
      }
      category = result.rejection;
    }

    this.logger.warn(JSON.stringify({ msg: 'Service token refused', category, request_id: safeRequestId(request) }));
    throw unauthorized(response);
  }
}

/**
 * The verified principal the guard attached, or an internal invariant failure. It never reads a JWT, the
 * Authorization header or the body: if the guard did not run, there is no principal to find.
 */
export function verifiedPrincipalOf(request: object): VerifiedServicePrincipal {
  const principal = (request as Record<symbol, unknown>)[VERIFIED_PRINCIPAL];
  if (principal === undefined || principal === null) {
    throw new InternalServerErrorException({ statusCode: 500, message: 'Internal Server Error' });
  }
  return principal as VerifiedServicePrincipal;
}

/** Handler parameter decorator for {@link verifiedPrincipalOf}. */
export const VerifiedPrincipal = createParamDecorator(
  (_data: unknown, context: ExecutionContext): VerifiedServicePrincipal =>
    verifiedPrincipalOf(context.switchToHttp().getRequest<Request>()),
);

/** pino-http's own numeric/uuid request id — never the caller-supplied X-Request-Id header text. */
function safeRequestId(request: Request): string | number | null {
  const id = (request as unknown as { id?: unknown }).id;
  return typeof id === 'number' || (typeof id === 'string' && /^[A-Za-z0-9-]{1,64}$/.test(id)) ? id : null;
}
