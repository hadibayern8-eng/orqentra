import { Injectable, UnauthorizedException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { JwtService } from '@nestjs/jwt';
import { randomUUID } from 'crypto';
import { ErrorCode } from '@orqentra/shared-types';
import { RateLimits, RateLimitService } from '../../redis/rate-limit.service.js';
import { verifySecret } from '../../common/crypto/argon2-parameters.js';
import {
  SERVICE_TOKEN_SCOPE,
  ServiceJwtPayload,
  TokenAudience,
  TokenUse,
} from '../jwt/jwt-payload.interface.js';
import type {
  ServiceTokenRequestDto,
  ServiceTokenResponse,
} from './dto/service-token.dto.js';

/** Request context this service needs. clientIp is socket-derived; see RateLimitService.clientIp. */
export interface ServiceTokenRequestMeta {
  clientIp: string;
}

/**
 * Authenticates THE ONE service principal and mints organization-scoped ingest tokens.
 *
 * <h3>What this deliberately is not</h3>
 * <p>
 * No user row, no membership, no session family, no refresh credential, and NO CONNECTOR LOOKUP.
 * IAM is not the connector authority and must not become one: it has no connector knowledge, and
 * giving it some would create a second place where connector-to-organization truth lives. That
 * correctness is proved at the ingest boundary by a tenant-scoped binding query, which is why that
 * lookup is not optional there.
 * </p>
 *
 * <h3>Root authority, stated plainly</h3>
 * <p>
 * This principal may mint a token for ANY organization. That is deliberate and accepted:
 * orqentra-api hosts connector execution for every tenant, already holds every tenant's connector
 * records and already reaches Vault, so a per-tenant credential could not express its job and
 * would add no authority it does not already have. The leaf token is still bounded — it carries
 * one org, and the ingest binding query runs under that org's RLS context.
 * </p>
 */
@Injectable()
export class ServicePrincipalService {
  private readonly clientId: string;
  private readonly secretHash: string;
  private readonly tokenTtlSeconds: number;

  constructor(
    private readonly jwtService: JwtService,
    config: ConfigService,
    private readonly rateLimits: RateLimitService,
  ) {
    // getOrThrow, not get: this provider only exists when ServicePrincipalModule decided the
    // principal was configured, so a missing value here means those two disagreed — which must be
    // a loud construction failure, not a service that starts and authenticates nobody.
    this.clientId = config.getOrThrow<string>('SERVICE_PRINCIPAL_CLIENT_ID').trim();
    this.secretHash = config.getOrThrow<string>('SERVICE_PRINCIPAL_SECRET_HASH').trim();

    // ConfigService hands back the RAW environment string, not the Zod-parsed number. Passing a
    // string straight to jsonwebtoken's expiresIn would be read as an `ms` timespan, so "300"
    // would mean 300 MILLISECONDS. Coerced and range-checked here rather than trusted.
    //
    // Number(), NOT parseInt(): parseInt('300.5') is 300, so a fractional value would silently
    // truncate into range here while the Zod schema's .int() rejects it at boot. The two guards
    // must agree, or this one would quietly accept configuration the boot validator refused.
    const raw = config.get<string | number>('SERVICE_TOKEN_EXPIRES_IN', 300);
    const ttl = typeof raw === 'number' ? raw : Number(String(raw).trim());
    if (!Number.isInteger(ttl) || ttl < 120 || ttl > 900) {
      throw new Error(
        'SERVICE_TOKEN_EXPIRES_IN must be an integer number of seconds between 120 and 900.',
      );
    }
    this.tokenTtlSeconds = ttl;
  }

  /**
   * Authenticates the principal and mints one organization-scoped service token.
   *
   * <h3>Order of operations, and why</h3>
   * <ol>
   *   <li>READ the failure budget. Argon2id at 64 MiB is expensive by design, so an exhausted
   *       budget must short-circuit before the work — the same reason login charges its buckets
   *       ahead of hashing.</li>
   *   <li>VERIFY, unconditionally and identically for every caller (see below).</li>
   *   <li>On failure, charge the failure budget and answer 401.</li>
   *   <li>On success, clear the failure budget, then charge the ISSUANCE budget. Issuance is
   *       charged only after authentication so an unauthenticated caller can never spend a
   *       legitimate tenant's allowance.</li>
   * </ol>
   *
   * <h3>Why an unknown client id costs exactly what a wrong secret costs</h3>
   * <p>
   * An unknown client id is verified against the CONFIGURED principal's own hash and the result is
   * thrown away. That is literally the same call with the same inputs as the known-id path, so the
   * two are indistinguishable by timing without a dummy hash, without lazy priming, and without
   * the first-request-only shape a lazily computed dummy would create — where the very first
   * unknown-id request pays a hash PLUS a verify while every known-id request pays a verify alone.
   * It cannot authenticate anyone: the boolean is discarded on that branch.
   * </p>
   */
  async issueToken(
    dto: ServiceTokenRequestDto,
    meta: ServiceTokenRequestMeta,
  ): Promise<ServiceTokenResponse> {
    const failureIdentity = RateLimitService.servicePrincipalFailureIdentity(
      dto.clientId,
      meta.clientIp,
    );

    // Throws 429 when spent, WITHOUT incrementing: a caller who is about to succeed must not be
    // charged. Redis unavailable raises 503 from here — fail closed, never unlimited.
    await this.rateLimits.check(RateLimits.SERVICE_TOKEN_FAILURE, failureIdentity);

    const known = dto.clientId.trim() === this.clientId;

    // ALWAYS one verification, on both branches, against a real hash.
    let secretMatches = false;
    try {
      secretMatches = await verifySecret(this.secretHash, dto.clientSecret);
    } catch {
      // A malformed stored hash or a rejected input must produce the ordinary 401, never a 500
      // that distinguishes this request from any other failure.
      secretMatches = false;
    }

    if (!known || !secretMatches) {
      await this.rateLimits.penalize(RateLimits.SERVICE_TOKEN_FAILURE, failureIdentity);
      throw this.invalidClientCredentials();
    }

    // Verified. Clear the failure budget so a legitimate caller is never walked toward a lockout
    // by their own earlier mistakes, then charge the tenant-isolated issuance budget.
    await this.rateLimits.reset(RateLimits.SERVICE_TOKEN_FAILURE, failureIdentity);
    await this.rateLimits.enforce(
      RateLimits.SERVICE_TOKEN_ISSUE,
      RateLimitService.servicePrincipalIssueIdentity(this.clientId, dto.organizationId),
    );

    return {
      accessToken: this.mint(dto.organizationId),
      expiresIn: this.tokenTtlSeconds,
    };
  }

  /**
   * Builds the service claim set. Deliberately NOT routed through AuthService.issueAccessToken.
   *
   * <p>
   * Separate construction is the control: a shared builder with flags would be one wrong default
   * away from putting `role` on a machine token, and `role` is precisely what would let it satisfy
   * an organization policy at a resource server whose audience check was later misconfigured. The
   * SIGNER is shared — one JwtService, one private key, one issuer — because duplicating key
   * custody would be the larger risk.
   * </p>
   */
  private mint(organizationId: string): string {
    const payload: Omit<ServiceJwtPayload, 'aud' | 'iss' | 'iat' | 'exp'> = {
      sub: this.clientId,
      org: organizationId,
      token_use: TokenUse.Service,
      scope: SERVICE_TOKEN_SCOPE,
      jti: randomUUID(),
    };

    // audience per call, never in the shared signOptions — see AuthService.issueAccessToken for
    // why neither issuance path may inherit the other's recipients. issuer stays universal.
    return this.jwtService.sign(payload, {
      expiresIn: this.tokenTtlSeconds,
      audience: TokenAudience.Ingest,
    });
  }

  /**
   * ONE shape for every credential failure.
   *
   * Unknown client id, wrong secret and a malformed stored verifier are indistinguishable from the
   * outside: same status, same code, same message. Naming which one failed would turn this into an
   * oracle for whether a principal exists.
   */
  private invalidClientCredentials(): UnauthorizedException {
    return new UnauthorizedException({
      code: ErrorCode.AUTH_TOKEN_INVALID,
      message: 'Invalid client credentials',
    });
  }
}
