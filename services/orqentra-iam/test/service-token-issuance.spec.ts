import 'reflect-metadata';
import { UnauthorizedException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { JwtService } from '@nestjs/jwt';
import { Test } from '@nestjs/testing';
import { ErrorCode } from '@orqentra/shared-types';

jest.mock('argon2', () => ({
  argon2id: 0,
  hash: jest.fn(),
  verify: jest.fn(),
}));

import * as argon2 from 'argon2';
import { ServicePrincipalService } from '../src/auth/service-principal/service-principal.service.js';
import { RateLimits, RateLimitService } from '../src/redis/rate-limit.service.js';

/**
 * Service-token claim construction and service-principal authentication.
 *
 * <p>
 * The claim set is asserted by ABSENCE as much as by presence. `role` is the one that matters
 * most: orqentra-api's organization policies read it, so a service token that carried one would be
 * a machine credential capable of satisfying a human authorization rule the moment any resource
 * server's audience validation were misconfigured. Absent keys, never falsy values — a
 * `role: undefined` would serialize away here but would be one careless default from becoming a
 * real claim.
 * </p>
 */

const CLIENT_ID = 'orqentra-api-connector-dispatch';
const SECRET = 'x'.repeat(48);
const HASH = '$argon2id$v=19$m=65536,t=3,p=1$c2FsdHNhbHQ$aGFzaGhhc2g';
const ORG_A = '00000000-0000-0000-0000-000000000001';
const ORG_B = '00000000-0000-0000-0000-0000000000bb';

const mockVerify = argon2.verify as jest.Mock;

describe('ServicePrincipalService', () => {
  let service: ServicePrincipalService;
  let jwt: { sign: jest.Mock };
  let limits: {
    check: jest.Mock;
    penalize: jest.Mock;
    reset: jest.Mock;
    enforce: jest.Mock;
  };

  const build = async (env: Record<string, string | number> = {}): Promise<void> => {
    jwt = { sign: jest.fn().mockReturnValue('signed.service.token') };
    limits = {
      check: jest.fn().mockResolvedValue(undefined),
      penalize: jest.fn().mockResolvedValue(undefined),
      reset: jest.fn().mockResolvedValue(undefined),
      enforce: jest.fn().mockResolvedValue(undefined),
    };

    const values: Record<string, unknown> = {
      SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID,
      SERVICE_PRINCIPAL_SECRET_HASH: HASH,
      ...env,
    };

    const moduleRef = await Test.createTestingModule({
      providers: [
        ServicePrincipalService,
        { provide: JwtService, useValue: jwt },
        { provide: RateLimitService, useValue: limits },
        {
          provide: ConfigService,
          useValue: {
            getOrThrow: (key: string) => {
              if (values[key] === undefined) throw new Error(`missing ${key}`);
              return values[key];
            },
            get: (key: string, fallback?: unknown) => values[key] ?? fallback,
          },
        },
      ],
    }).compile();

    service = moduleRef.get(ServicePrincipalService);
  };

  const request = (overrides: Record<string, string> = {}) => ({
    clientId: CLIENT_ID,
    clientSecret: SECRET,
    organizationId: ORG_A,
    ...overrides,
  });

  beforeEach(async () => {
    jest.clearAllMocks();
    mockVerify.mockResolvedValue(true);
    await build();
  });

  // ── Claim construction ────────────────────────────────────────────────────

  describe('claims', () => {
    it('mints sub, org, token_use, scope and a fresh jti', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      const payload = jwt.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.sub).toBe(CLIENT_ID);
      expect(payload.org).toBe(ORG_A);
      expect(payload.token_use).toBe('service');
      expect(payload.scope).toBe('events:publish');
      expect(typeof payload.jti).toBe('string');
    });

    it('addresses the token to orqentra-ingest via SIGN OPTIONS', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      const options = jwt.sign.mock.calls[0][1] as Record<string, unknown>;
      expect(options.audience).toBe('orqentra-ingest');

      // Never as a payload claim: the human path does the same, so neither issuance path can
      // inherit the other's recipients from a shared signOptions default.
      const payload = jwt.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload).not.toHaveProperty('aud');
    });

    it('never addresses a service token to a human resource server', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      const options = jwt.sign.mock.calls[0][1] as Record<string, unknown>;
      expect(options.audience).not.toBe('orqentra-api');
      expect(options.audience).not.toBe('orqentra-iam');
    });

    it.each([['role'], ['platform_role'], ['amr']])(
      'omits the human claim %s entirely',
      async (claim) => {
        await service.issueToken(request(), { clientIp: '127.0.0.1' });

        const payload = jwt.sign.mock.calls[0][0] as Record<string, unknown>;
        expect(payload).not.toHaveProperty(claim);
      },
    );

    it('scopes the token to the REQUESTED organization, not a default', async () => {
      await service.issueToken(request({ organizationId: ORG_B }), { clientIp: '127.0.0.1' });

      const payload = jwt.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.org).toBe(ORG_B);
    });

    it('issues a fresh jti per token', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      const first = (jwt.sign.mock.calls[0][0] as Record<string, unknown>).jti;
      const second = (jwt.sign.mock.calls[1][0] as Record<string, unknown>).jti;
      expect(first).not.toBe(second);
    });

    it('returns an access token and its lifetime, and NO refresh credential', async () => {
      const result = await service.issueToken(request(), { clientIp: '127.0.0.1' });

      expect(result).toEqual({ accessToken: 'signed.service.token', expiresIn: 300 });
      // A machine principal re-authenticates; it never rotates a long-lived credential.
      expect(result).not.toHaveProperty('refreshToken');
    });
  });

  // ── TTL ───────────────────────────────────────────────────────────────────

  describe('lifetime', () => {
    it('defaults to 300 seconds', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      const options = jwt.sign.mock.calls[0][1] as Record<string, unknown>;
      expect(options.expiresIn).toBe(300);
    });

    it('coerces the RAW environment STRING to a number', async () => {
      // ConfigService returns process.env values as strings. jsonwebtoken reads a string
      // expiresIn as an `ms` timespan, so an uncoerced "600" would mean 600 MILLISECONDS and
      // every service token would expire before it could be used.
      await build({ SERVICE_TOKEN_EXPIRES_IN: '600' });
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      const options = jwt.sign.mock.calls[0][1] as Record<string, unknown>;
      expect(options.expiresIn).toBe(600);
      expect(typeof options.expiresIn).toBe('number');
    });

    it.each([['119'], ['901'], ['0'], ['-300'], ['abc'], ['300.5']])(
      'refuses to construct with an out-of-range or non-integer TTL %p',
      async (value) => {
        await expect(build({ SERVICE_TOKEN_EXPIRES_IN: value })).rejects.toThrow(
          /SERVICE_TOKEN_EXPIRES_IN/,
        );
      },
    );

    it.each([['120'], ['900']])('accepts the boundary value %p', async (value) => {
      await expect(build({ SERVICE_TOKEN_EXPIRES_IN: value })).resolves.toBeUndefined();
    });
  });

  // ── Authentication ────────────────────────────────────────────────────────

  describe('authentication', () => {
    it('rejects a wrong secret with 401 and mints nothing', async () => {
      mockVerify.mockResolvedValue(false);

      await expect(service.issueToken(request(), { clientIp: '127.0.0.1' })).rejects.toThrow(
        UnauthorizedException,
      );
      expect(jwt.sign).not.toHaveBeenCalled();
    });

    it('rejects an unknown client id with the IDENTICAL failure', async () => {
      // EXACTLY TWO CALLS, both of which must fail, compared against each other. Nothing else
      // runs inside this test: an extra call that SUCCEEDS would mint a token in the middle of a
      // negative proof and charge the shared rate-limit mocks, and its result would not be part
      // of the comparison — noise that a later reader could mistake for load-bearing setup.
      mockVerify.mockResolvedValue(false);

      const failureBodyFor = (
        overrides: Record<string, string> = {},
      ): Promise<unknown> =>
        service
          .issueToken(request(overrides), { clientIp: '127.0.0.1' })
          .then(
            () => {
              throw new Error('expected an authentication failure, but a token was issued');
            },
            (e: UnauthorizedException) => e.getResponse(),
          );

      const wrongSecretBody = await failureBodyFor();
      const unknownClientBody = await failureBodyFor({ clientId: 'somebody-else' });

      // Non-vacuity: if either call had succeeded, failureBodyFor would have thrown above rather
      // than yielding a body, so an accidental pair of successes cannot satisfy this equality.
      expect(unknownClientBody).toEqual(wrongSecretBody);
      expect(unknownClientBody).toMatchObject({ code: ErrorCode.AUTH_TOKEN_INVALID });

      // No credential was accepted, so nothing may have been signed on either call.
      expect(jwt.sign).not.toHaveBeenCalled();
    });

    it('performs EXACTLY ONE verification for an unknown client id, same as for a known one', async () => {
      // The timing property. A lazily prepared dummy hash would make the FIRST unknown-id request
      // pay a hash plus a verify while a known-id request pays a verify alone — a first-request
      // shape that distinguishes the two. Verifying the submitted secret against the configured
      // principal's own hash and discarding the result is literally the same call.
      mockVerify.mockResolvedValue(false);
      await service
        .issueToken(request({ clientId: 'somebody-else' }), { clientIp: '127.0.0.1' })
        .catch(() => undefined);
      const unknownCalls = mockVerify.mock.calls.length;

      jest.clearAllMocks();
      mockVerify.mockResolvedValue(false);
      await service.issueToken(request(), { clientIp: '127.0.0.1' }).catch(() => undefined);
      const knownCalls = mockVerify.mock.calls.length;

      expect(unknownCalls).toBe(1);
      expect(knownCalls).toBe(1);
      expect(argon2.hash).not.toHaveBeenCalled();
    });

    it('never authenticates an unknown client id even when the secret verifies', async () => {
      // verify returns TRUE here. Only the client-id branch stands between this and a token.
      mockVerify.mockResolvedValue(true);

      await expect(
        service.issueToken(request({ clientId: 'somebody-else' }), { clientIp: '127.0.0.1' }),
      ).rejects.toThrow(UnauthorizedException);
      expect(jwt.sign).not.toHaveBeenCalled();
    });

    it('answers 401 rather than 500 when the stored verifier is malformed', async () => {
      mockVerify.mockRejectedValue(new Error('pchstr'));

      await expect(service.issueToken(request(), { clientIp: '127.0.0.1' })).rejects.toThrow(
        UnauthorizedException,
      );
    });

    it('never puts the secret or the hash in the error body', async () => {
      mockVerify.mockResolvedValue(false);

      const body = await service
        .issueToken(request(), { clientIp: '127.0.0.1' })
        .catch((e: UnauthorizedException) => JSON.stringify(e.getResponse()));

      expect(body).not.toContain(SECRET);
      expect(body).not.toContain(HASH);
      expect(body).not.toContain(CLIENT_ID);
    });
  });

  // ── Rate limiting ─────────────────────────────────────────────────────────

  describe('rate limiting', () => {
    it('reads the failure budget BEFORE running Argon2', async () => {
      await service.issueToken(request(), { clientIp: '10.0.0.7' });

      expect(limits.check).toHaveBeenCalledWith(
        RateLimits.SERVICE_TOKEN_FAILURE,
        expect.stringContaining('10.0.0.7'),
      );
      expect(limits.check.mock.invocationCallOrder[0]).toBeLessThan(
        mockVerify.mock.invocationCallOrder[0],
      );
    });

    it('keys the failure budget on the principal AND the source address', async () => {
      await service.issueToken(request(), { clientIp: '10.0.0.7' });

      const identity = limits.check.mock.calls[0][1] as string;
      expect(identity).toContain(CLIENT_ID);
      expect(identity).toContain('10.0.0.7');
    });

    it('charges the failure budget only on failure', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });
      expect(limits.penalize).not.toHaveBeenCalled();

      mockVerify.mockResolvedValue(false);
      await service.issueToken(request(), { clientIp: '127.0.0.1' }).catch(() => undefined);
      expect(limits.penalize).toHaveBeenCalledWith(
        RateLimits.SERVICE_TOKEN_FAILURE,
        expect.any(String),
      );
    });

    it('clears the failure budget after a successful authentication', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      expect(limits.reset).toHaveBeenCalledWith(
        RateLimits.SERVICE_TOKEN_FAILURE,
        expect.any(String),
      );
    });

    it('keys the issuance budget on the principal AND the organization', async () => {
      await service.issueToken(request(), { clientIp: '127.0.0.1' });

      const identity = limits.enforce.mock.calls[0][1] as string;
      expect(limits.enforce).toHaveBeenCalledWith(
        RateLimits.SERVICE_TOKEN_ISSUE,
        expect.any(String),
      );
      expect(identity).toContain(ORG_A);
    });

    it('gives two organizations DIFFERENT issuance buckets', async () => {
      // The tenant-isolation property: one organization exhausting its budget cannot 429 another.
      await service.issueToken(request({ organizationId: ORG_A }), { clientIp: '127.0.0.1' });
      await service.issueToken(request({ organizationId: ORG_B }), { clientIp: '127.0.0.1' });

      const a = limits.enforce.mock.calls[0][1] as string;
      const b = limits.enforce.mock.calls[1][1] as string;
      expect(a).not.toBe(b);
    });

    it('does NOT charge the issuance budget for a failed authentication', async () => {
      // Otherwise an unauthenticated attacker could spend a legitimate tenant's allowance and
      // deny that tenant by guessing secrets.
      mockVerify.mockResolvedValue(false);

      await service.issueToken(request(), { clientIp: '127.0.0.1' }).catch(() => undefined);
      expect(limits.enforce).not.toHaveBeenCalled();
    });

    it('fails closed when Redis is unavailable', async () => {
      limits.check.mockRejectedValue(new Error('redis down'));

      await expect(service.issueToken(request(), { clientIp: '127.0.0.1' })).rejects.toThrow(
        'redis down',
      );
      expect(jwt.sign).not.toHaveBeenCalled();
    });
  });
});
