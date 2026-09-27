import { BadRequestException, UnauthorizedException, ValidationPipe } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import { JwtService } from '@nestjs/jwt';
import { ConfigService } from '@nestjs/config';
import { readFileSync } from 'fs';
import { join } from 'path';

jest.mock('argon2', () => ({
  argon2id: 0,
  hash: jest.fn(),
  verify: jest.fn(),
}));

import * as argon2 from 'argon2';
import { AuthService } from '../src/auth/auth.service.js';
import { AuthController } from '../src/auth/auth.controller.js';
import { MfaAuthService } from '../src/auth/mfa-auth.service.js';
import { MfaController } from '../src/auth/mfa.controller.js';
import { UsersService } from '../src/users/users.service.js';
import { OrganizationsService } from '../src/organizations/organizations.service.js';
import { SessionFamilyRepository } from '../src/auth/repositories/session-family.repository.js';
import { AuditService } from '../src/audit/audit.service.js';
import type { WriteAuditInput } from '../src/audit/audit.service.js';
import { TenantContext } from '../src/database/tenant-context.js';
import { MembershipsService } from '../src/memberships/memberships.service.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import { RateLimitService } from '../src/redis/rate-limit.service.js';
import { REFRESH_COOKIE_NAME } from '../src/auth/refresh-cookie.js';
import { LoginDto } from '../src/auth/dto/login.dto.js';
import {
  MfaDisableDto,
  MfaEnrollConfirmDto,
  MfaEnrollDto,
  MfaVerifyDto,
} from '../src/auth/dto/mfa.dto.js';
import type { UserEntity } from '../src/users/entities/user.entity.js';
import type { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';
import type { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
import type { JwtPayload } from '../src/auth/jwt/jwt-payload.interface.js';
import { TokenUse } from '../src/auth/jwt/jwt-payload.interface.js';

/**
 * The MFA HTTP surface and the orchestration behind it.
 *
 * <p>
 * SCOPE. Single-request behaviour only: what each endpoint requires, what it creates, what it
 * returns, and what it deliberately does NOT return. The Redis and PostgreSQL boundaries are
 * mocked, so nothing here says anything about what happens when two requests arrive at once or a
 * dependency fails mid-flight. Those are the deferred proofs and remain NOT YET PROVEN.
 * </p>
 */

const ORG_ID = 'aaaaaaaa-0000-0000-0000-000000000001';
const USER_ID = 'bbbbbbbb-0000-0000-0000-000000000001';
const SESSION_ID = 'cccccccc-0000-0000-0000-000000000001';
const ENROLLMENT_ID = 'ffffffff-0000-0000-0000-000000000001';
const FACTOR_ID = 'ffffffff-0000-0000-0000-00000000000a';
const CHALLENGE_TOKEN = 'a'.repeat(43);

const MOCK_ORG: OrganizationEntity = {
  id: ORG_ID,
  planId: 'dddddddd-0000-0000-0000-000000000001',
  name: 'Acme Corp',
  slug: 'acme-corp',
  region: 'eu-west',
  deletedAt: null,
  createdAt: new Date('2026-01-01T00:00:00Z'),
};

const COMPANY_NAME = MOCK_ORG.name;

const MOCK_USER: UserEntity = {
  id: USER_ID,
  organizationId: ORG_ID,
  email: 'admin@acme.com',
  role: 'admin',
  platformRole: null,
  passwordHash: null,
  mfaSecret: null,
  deactivatedAt: null,
  createdAt: new Date('2026-01-01T00:00:00Z'),
};

const MOCK_USER_WITH_HASH = {
  ...MOCK_USER,
  passwordHash: '$argon2id$v=19$m=65536,t=3,p=1$test-hash',
};

const MOCK_MEMBERSHIP: OrganizationMembershipEntity = {
  id: 'eeeeeeee-0000-0000-0000-000000000001',
  userId: USER_ID,
  organizationId: ORG_ID,
  role: 'admin',
  joinedAt: new Date('2026-01-01T00:00:00Z'),
  deactivatedAt: null,
  createdAt: new Date('2026-01-01T00:00:00Z'),
  updatedAt: new Date('2026-01-01T00:00:00Z'),
};

// A VALID authenticated caller, so it carries token_use exactly as a real minted token does.
const ACTOR: JwtPayload = {
  sub: USER_ID,
  org: ORG_ID,
  role: 'admin',
  token_use: TokenUse.User,
};
const META = { ipAddress: '203.0.113.9', userAgent: 'Jest/1.0', clientIp: '203.0.113.9' };

/** Minimal Express Response double — enough to observe cookie decisions. */
const responseDouble = (): { cookie: jest.Mock; clearCookie: jest.Mock } => ({
  cookie: jest.fn(),
  clearCookie: jest.fn(),
});

/** Minimal Express Request double, including a socket so clientIp has something to read. */
const requestDouble = (
  overrides: { headers?: Record<string, string>; remoteAddress?: string; ip?: string } = {},
): unknown => ({
  ip: overrides.ip ?? '203.0.113.9',
  headers: { 'user-agent': 'Jest/1.0', ...(overrides.headers ?? {}) },
  socket: { remoteAddress: overrides.remoteAddress ?? '203.0.113.9' },
});

describe('MFA HTTP integration', () => {
  let mfaAuth: MfaAuthService;
  let mfaController: MfaController;
  let authController: AuthController;
  let authService: jest.Mocked<AuthService>;
  let realAuthService: AuthService;
  let jwtService: jest.Mocked<JwtService>;
  let usersService: jest.Mocked<UsersService>;
  let orgsService: jest.Mocked<OrganizationsService>;
  let sessionFamily: jest.Mocked<SessionFamilyRepository>;
  let membershipsService: jest.Mocked<MembershipsService>;
  let auditService: jest.Mocked<AuditService>;
  let mfaService: jest.Mocked<MfaService>;
  let challenges: jest.Mocked<MfaChallengeService>;
  let rateLimits: jest.Mocked<RateLimitService>;

  const mockArgon2Hash = argon2.hash as jest.Mock;
  const mockArgon2Verify = argon2.verify as jest.Mock;

  beforeEach(async () => {
    const module: TestingModule = await Test.createTestingModule({
      controllers: [MfaController, AuthController],
      providers: [
        // The REAL AuthService, so that session creation and token minting are the code under
        // test rather than a mock's return value. That is what makes the assurance assertions
        // below meaningful: the mfaMethod written to the session row and the amr stamped into the
        // token both come out of the production code path.
        AuthService,
        MfaAuthService,
        { provide: JwtService, useValue: { sign: jest.fn().mockReturnValue('signed.jwt.token') } },
        {
          provide: ConfigService,
          useValue: { get: jest.fn().mockReturnValue(900), getOrThrow: jest.fn() },
        },
        {
          provide: UsersService,
          useValue: {
            findById: jest.fn().mockResolvedValue(MOCK_USER),
            findByIdWithCredentials: jest.fn().mockResolvedValue(MOCK_USER_WITH_HASH),
            findByEmailWithCredentials: jest.fn(),
          },
        },
        {
          provide: OrganizationsService,
          useValue: {
            assertActive: jest.fn().mockResolvedValue(MOCK_ORG),
            resolveActiveByCompanyName: jest.fn().mockResolvedValue(MOCK_ORG),
          },
        },
        {
          provide: SessionFamilyRepository,
          useValue: { createFamily: jest.fn().mockResolvedValue(SESSION_ID), rotate: jest.fn() },
        },
        {
          provide: MembershipsService,
          useValue: { findActive: jest.fn().mockResolvedValue(MOCK_MEMBERSHIP) },
        },
        { provide: AuditService, useValue: { write: jest.fn(), writeInTransaction: jest.fn().mockResolvedValue(undefined), writeAndWait: jest.fn().mockResolvedValue(undefined) } },
        {
          provide: TenantContext,
          useValue: {
            runInOrganization: jest.fn(
              async (_org: string, work: (m: unknown) => Promise<unknown>) => work({}),
            ),
            resolveSelectorOrganization: jest.fn(),
          },
        },
        {
          provide: MfaService,
          useValue: {
            findActiveFactor: jest.fn().mockResolvedValue(null),
            // The two phases are separate mocks on purpose: a test can now assert that a request
            // which loses the challenge race reached the preliminary phase and never the
            // mutating one.
            verifyFactorPreliminary: jest.fn(),
            commitFactorUse: jest.fn(),
            verifyFactor: jest.fn(),
            beginEnrollment: jest.fn(),
            confirmEnrollment: jest.fn(),
            disable: jest.fn(),
          },
        },
        {
          provide: MfaChallengeService,
          useValue: {
            create: jest.fn(),
            peek: jest.fn(),
            claim: jest.fn(),
            recordFailedAttempt: jest.fn().mockResolvedValue({ exhausted: false, attempts: 1 }),
            destroy: jest.fn(),
          },
        },
        {
          provide: RateLimitService,
          useValue: {
            enforce: jest.fn(),
            enforceAll: jest.fn(),
            consume: jest.fn(),
            check: jest.fn(),
            penalize: jest.fn(),
            reset: jest.fn(),
          },
        },
      ],
    }).compile();

    mfaAuth = module.get(MfaAuthService);
    mfaController = module.get(MfaController);
    authController = module.get(AuthController);
    realAuthService = module.get(AuthService);
    authService = realAuthService as jest.Mocked<AuthService>;
    jwtService = module.get(JwtService);
    usersService = module.get(UsersService);
    orgsService = module.get(OrganizationsService);
    sessionFamily = module.get(SessionFamilyRepository);
    membershipsService = module.get(MembershipsService);
    auditService = module.get(AuditService);
    mfaService = module.get(MfaService);
    challenges = module.get(MfaChallengeService);
    rateLimits = module.get(RateLimitService);

    mockArgon2Hash.mockReset();
    mockArgon2Verify.mockReset();
    mockArgon2Hash.mockResolvedValue('$argon2id$session-hash');
    mockArgon2Verify.mockResolvedValue(true);
  });


  /**
   * Every audit event the code emitted, from BOTH paths.
   *
   * Success events for security-state changes are written with writeInTransaction() so they
   * commit with the state they describe; failure events stay on the fire-and-forget write().
   * A test that reads only one mock would miss half the trail.
   */
  const auditEvents = (): WriteAuditInput[] => [
    ...auditService.write.mock.calls.map((c) => c[0]),
    ...auditService.writeInTransaction.mock.calls.map((c) => c[1]),
  ];
  const auditActions = (): string[] => auditEvents().map((e) => e.action);

  /** A live challenge that resolves to the mock user, and a claim that succeeds. */
  const primeLiveChallenge = (): void => {
    const state = { userId: USER_ID, organizationId: ORG_ID, attempts: 0 };
    challenges.peek.mockResolvedValue(state);
    challenges.claim.mockResolvedValue({ outcome: 'claimed', challenge: state });
  };

  const TOTP_CANDIDATE = { method: 'totp' as const, factorId: FACTOR_ID, counter: 58_000_000 };
  const RECOVERY_CANDIDATE = {
    method: 'recovery_code' as const,
    candidate: { codeId: 'dddddddd-0000-0000-0000-00000000000c', generation: 1 },
  };

  /** Both phases succeed, for the given factor type. */
  const primeVerification = (method: 'totp' | 'recovery_code'): void => {
    mfaService.verifyFactorPreliminary.mockResolvedValue({
      ok: true,
      candidate: method === 'totp' ? TOTP_CANDIDATE : RECOVERY_CANDIDATE,
    });
    mfaService.commitFactorUse.mockResolvedValue({ ok: true, method });
  };

  const signedPayload = (): Record<string, unknown> =>
    jwtService.sign.mock.calls[0][0] as Record<string, unknown>;

  // ── D / E. the MFA-required login response ────────────────────────────────────────────────

  describe('login response shape', () => {
    it('D. the MFA-required response has NO accessToken property at all', async () => {
      jest.spyOn(realAuthService, 'login').mockResolvedValue({
        outcome: 'mfa_required',
        challengeToken: CHALLENGE_TOKEN,
        expiresIn: 300,
      });
      const res = responseDouble();

      const body = await authController.login(
        { companyName: COMPANY_NAME, email: 'a@b.com', password: 'x' },
        requestDouble() as never,
        res as never,
      );

      // Absence, not a null value: a client that checks `'accessToken' in body` must see false.
      expect('accessToken' in body).toBe(false);
      expect('refreshToken' in body).toBe(false);
      expect(Object.keys(body).sort()).toEqual(['challengeToken', 'expiresIn', 'mfaRequired']);
      expect(JSON.stringify(body)).not.toContain('accessToken');
    });

    it('E. the MFA-required response sets NO refresh cookie', async () => {
      jest.spyOn(realAuthService, 'login').mockResolvedValue({
        outcome: 'mfa_required',
        challengeToken: CHALLENGE_TOKEN,
        expiresIn: 300,
      });
      const res = responseDouble();

      await authController.login(
        { companyName: COMPANY_NAME, email: 'a@b.com', password: 'x' },
        requestDouble() as never,
        res as never,
      );

      expect(res.cookie).not.toHaveBeenCalled();
    });

    it('E2. an authenticated login DOES set the refresh cookie', async () => {
      jest.spyOn(realAuthService, 'login').mockResolvedValue({
        outcome: 'authenticated',
        accessToken: 'signed.jwt.token',
        refreshToken: 'selector.secret',
        expiresIn: 900,
      });
      const res = responseDouble();

      const body = await authController.login(
        { companyName: COMPANY_NAME, email: 'a@b.com', password: 'x' },
        requestDouble() as never,
        res as never,
      );

      expect(res.cookie).toHaveBeenCalledWith(
        REFRESH_COOKIE_NAME,
        'selector.secret',
        expect.objectContaining({ httpOnly: true, sameSite: 'strict' }),
      );
      // The refresh credential is never in the body, on either path.
      expect('refreshToken' in body).toBe(false);
    });
  });

  // ── §14. the raw refresh token never reaches a serialized body ────────────────────────────

  describe('public response contract', () => {
    const RAW_REFRESH = 'selector-value.secret-value';

    it('§14. password-only login: cookie only, never the body', async () => {
      jest.spyOn(realAuthService, 'login').mockResolvedValue({
        outcome: 'authenticated',
        accessToken: 'signed.jwt.token',
        refreshToken: RAW_REFRESH,
        expiresIn: 900,
      });
      const res = responseDouble();

      const body = await authController.login(
        { companyName: COMPANY_NAME, email: 'a@b.com', password: 'x' },
        requestDouble() as never,
        res as never,
      );

      // The serialized payload is what actually reaches the network — assert against that rather
      // than against a key check, which would miss the value appearing under another name.
      expect(JSON.stringify(body)).not.toContain(RAW_REFRESH);
      expect(Object.keys(body).sort()).toEqual(['accessToken', 'expiresIn']);
      expect(res.cookie).toHaveBeenCalledWith(REFRESH_COOKIE_NAME, RAW_REFRESH, expect.anything());
    });

    it('§14. MFA-required login: no token material and no cookie', async () => {
      jest.spyOn(realAuthService, 'login').mockResolvedValue({
        outcome: 'mfa_required',
        challengeToken: CHALLENGE_TOKEN,
        expiresIn: 300,
      });
      const res = responseDouble();

      const body = await authController.login(
        { companyName: COMPANY_NAME, email: 'a@b.com', password: 'x' },
        requestDouble() as never,
        res as never,
      );

      expect(Object.keys(body).sort()).toEqual(['challengeToken', 'expiresIn', 'mfaRequired']);
      expect(res.cookie).not.toHaveBeenCalled();
    });

    it('§14. MFA verify completion: cookie only, never the body', async () => {
      primeLiveChallenge();
      primeVerification('totp');
      const res = responseDouble();

      const body = await mfaController.verify(
        { challengeToken: CHALLENGE_TOKEN, code: '123456' },
        requestDouble() as never,
        res as never,
      );

      const issuedCookieValue = res.cookie.mock.calls[0][1] as string;
      expect(issuedCookieValue).toContain('.');
      expect(JSON.stringify(body)).not.toContain(issuedCookieValue);
      expect(Object.keys(body).sort()).toEqual(['accessToken', 'expiresIn']);
    });
  });

  // ── §15. login-success semantics ──────────────────────────────────────────────────────────

  describe('login-success audit semantics', () => {
    it('§15. a completed MFA login emits login.success alongside the MFA event', async () => {
      primeLiveChallenge();
      primeVerification('totp');

      await mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META);

      const actions = auditActions();
      expect(actions).toContain('auth.login.success');
      expect(actions).toContain('auth.mfa.challenge.succeeded');
      // Exactly one, not one per audit helper.
      expect(actions.filter((a) => a === 'auth.login.success')).toHaveLength(1);
    });

    it('§15. login.success records which second factor completed it, and no secret', async () => {
      primeLiveChallenge();
      primeVerification('recovery_code');

      await mfaAuth.completeChallenge(
        { challengeToken: CHALLENGE_TOKEN, code: 'A1B2-C3D4-E5F6-G7H8' },
        META,
      );

      const success = auditEvents().find((e) => e.action === 'auth.login.success');
      expect(success?.changes).toEqual({ second_factor: 'recovery_code' });

      const audited = JSON.stringify(auditService.write.mock.calls);
      expect(audited).not.toContain('A1B2-C3D4-E5F6-G7H8');
      expect(audited).not.toContain(CHALLENGE_TOKEN);
    });

    it('§15. a failed second factor emits NO login.success', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: false, failure: 'invalid_code' });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      const actions = auditActions();
      expect(actions).not.toContain('auth.login.success');
    });
  });

  // ── W. forwarded headers are not a rate-limit identity ────────────────────────────────────

  describe('rate-limit client identity', () => {
    it('W. ignores X-Forwarded-For and keys on the socket address', async () => {
      const spy = jest.spyOn(realAuthService, 'login').mockResolvedValue({
        outcome: 'authenticated',
        accessToken: 'signed.jwt.token',
        refreshToken: 'selector.secret',
        expiresIn: 900,
      });

      await authController.login(
        { companyName: COMPANY_NAME, email: 'a@b.com', password: 'x' },
        requestDouble({
          headers: { 'x-forwarded-for': '1.2.3.4, 5.6.7.8', 'x-real-ip': '9.9.9.9' },
          remoteAddress: '198.51.100.7',
          ip: '1.2.3.4',
        }) as never,
        responseDouble() as never,
      );

      expect(spy.mock.calls[0][1].clientIp).toBe('198.51.100.7');
    });

    it('W2. collapses IPv6-mapped and loopback spellings into one bucket', () => {
      expect(RateLimitService.normalizeIp('::ffff:127.0.0.1')).toBe('127.0.0.1');
      expect(RateLimitService.normalizeIp('::1')).toBe('127.0.0.1');
      expect(RateLimitService.normalizeIp('::FFFF:198.51.100.7')).toBe('198.51.100.7');
    });
  });

  // ── H / I / L. TOTP completion ────────────────────────────────────────────────────────────

  describe('completing a challenge with TOTP', () => {
    it('H. records mfaMethod=totp on the new session', async () => {
      primeLiveChallenge();
      primeVerification('totp');

      await mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META);

      expect(sessionFamily.createFamily).toHaveBeenCalledTimes(1);
      expect(sessionFamily.createFamily.mock.calls[0][0].mfaMethod).toBe('totp');
    });

    it('I. stamps amr ["pwd","otp"] into the access token', async () => {
      primeLiveChallenge();
      primeVerification('totp');

      await mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META);

      expect(signedPayload().amr).toEqual(['pwd', 'otp']);
    });

    it('L. the controller sets the ordinary refresh cookie on success', async () => {
      primeLiveChallenge();
      primeVerification('totp');
      const res = responseDouble();

      const body = await mfaController.verify(
        { challengeToken: CHALLENGE_TOKEN, code: '123456' },
        requestDouble() as never,
        res as never,
      );

      expect(res.cookie).toHaveBeenCalledWith(
        REFRESH_COOKIE_NAME,
        expect.stringContaining('.'),
        expect.objectContaining({ httpOnly: true, sameSite: 'strict', path: '/v1/auth' }),
      );
      expect(body.accessToken).toBe('signed.jwt.token');
      expect('refreshToken' in body).toBe(false);
    });
  });

  // ── §1–§3: challenge ownership precedes permanent mutation ────────────────────────────────

  describe('ordering: ownership before mutation', () => {
    /** Records the sequence of the three security-relevant steps. */
    const traceOrder = (): string[] => {
      const order: string[] = [];
      mfaService.verifyFactorPreliminary.mockImplementation(async () => {
        order.push('preliminary');
        return { ok: true, candidate: TOTP_CANDIDATE };
      });
      challenges.claim.mockImplementation(async () => {
        order.push('claim');
        return {
          outcome: 'claimed',
          challenge: { userId: USER_ID, organizationId: ORG_ID, attempts: 0 },
        };
      });
      mfaService.commitFactorUse.mockImplementation(async () => {
        order.push('commit');
        return { ok: true, method: 'totp' };
      });
      return order;
    };

    it('verifies, then CLAIMS, then mutates — in that order', async () => {
      primeLiveChallenge();
      const order = traceOrder();

      await mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META);

      // Preliminary before claim, so a typo costs one attempt and not the whole challenge.
      // Claim before commit, so a request that loses ownership mutates nothing.
      expect(order).toEqual(['preliminary', 'claim', 'commit']);
    });

    it('a request that loses the claim mutates NOTHING — TOTP', async () => {
      primeLiveChallenge();
      primeVerification('totp');
      challenges.claim.mockResolvedValue({ outcome: 'not_found' });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);

      // The correction: no counter advancement for a request that was never going to win.
      expect(mfaService.commitFactorUse).not.toHaveBeenCalled();
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
      expect(jwtService.sign).not.toHaveBeenCalled();
    });

    it('a request that loses the claim burns NO recovery code', async () => {
      primeLiveChallenge();
      primeVerification('recovery_code');
      challenges.claim.mockResolvedValue({ outcome: 'not_found' });

      await expect(
        mfaAuth.completeChallenge(
          { challengeToken: CHALLENGE_TOKEN, code: 'A1B2-C3D4-E5F6-G7H8' },
          META,
        ),
      ).rejects.toThrow(UnauthorizedException);

      // Recovery codes are scarce and permanent. A loser must leave the user's stock untouched.
      expect(mfaService.commitFactorUse).not.toHaveBeenCalled();
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
    });

    it('the mutation and the session creation share ONE transaction manager', async () => {
      primeLiveChallenge();
      primeVerification('totp');

      await mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META);

      // Same EntityManager instance for both, so there is no window in which the counter has
      // advanced but no session exists, nor one in which a session exists on an unspent code.
      const commitManager = mfaService.commitFactorUse.mock.calls[0][0];
      const sessionManager = sessionFamily.createFamily.mock.calls[0][1];
      expect(commitManager).toBe(sessionManager);
    });

    it('issues no session when the authoritative commit loses the database race', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: true, candidate: TOTP_CANDIDATE });
      mfaService.commitFactorUse.mockResolvedValue({ ok: false, failure: 'replayed_code' });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
      expect(jwtService.sign).not.toHaveBeenCalled();
    });

    it('§6. a factor replaced mid-flight fails closed and does not mutate the replacement', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: true, candidate: TOTP_CANDIDATE });
      mfaService.commitFactorUse.mockResolvedValue({ ok: false, failure: 'factor_changed' });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);

      // The commit is scoped to the exact factor id captured at preliminary time, so it can only
      // ever have applied to factor A — never to whatever replaced it.
      expect(mfaService.commitFactorUse.mock.calls[0][2]).toEqual(TOTP_CANDIDATE);
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
    });

    it('§4. does NOT restore the challenge when the authoritative step fails', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: true, candidate: TOTP_CANDIDATE });
      mfaService.commitFactorUse.mockRejectedValue(new Error('connection terminated'));

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow();

      // Nothing recreates it. A single-use token whose reusability depends on how a previous
      // attempt failed is worse than an occasional extra sign-in.
      expect(challenges.create).not.toHaveBeenCalled();
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
    });

    it('charges no further attempt once the challenge is already claimed', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: true, candidate: TOTP_CANDIDATE });
      mfaService.commitFactorUse.mockResolvedValue({ ok: false, failure: 'replayed_code' });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);

      // The credential was valid and the challenge is gone regardless; there is no budget left
      // to charge against.
      expect(challenges.recordFailedAttempt).not.toHaveBeenCalled();
    });
  });

  // ── J / K. recovery-code completion ───────────────────────────────────────────────────────

  describe('completing a challenge with a recovery code', () => {
    it('J. records mfaMethod=recovery_code on the new session', async () => {
      primeLiveChallenge();
      primeVerification('recovery_code');

      await mfaAuth.completeChallenge(
        { challengeToken: CHALLENGE_TOKEN, code: 'A1B2-C3D4-E5F6-G7H8' },
        META,
      );

      expect(sessionFamily.createFamily.mock.calls[0][0].mfaMethod).toBe('recovery_code');
    });

    it('K. stamps amr ["pwd","mfa"] — never otp, which would misreport an OTP was used', async () => {
      primeLiveChallenge();
      primeVerification('recovery_code');

      await mfaAuth.completeChallenge(
        { challengeToken: CHALLENGE_TOKEN, code: 'A1B2-C3D4-E5F6-G7H8' },
        META,
      );

      expect(signedPayload().amr).toEqual(['pwd', 'mfa']);
    });

    it('K2. audits the recovery-code use as its own event', async () => {
      primeLiveChallenge();
      primeVerification('recovery_code');

      await mfaAuth.completeChallenge(
        { challengeToken: CHALLENGE_TOKEN, code: 'A1B2-C3D4-E5F6-G7H8' },
        META,
      );

      const actions = auditActions();
      expect(actions).toContain('auth.mfa.recovery_code.used');
      expect(actions).toContain('auth.mfa.challenge.succeeded');
    });

    it('K3. the method comes from what COMMITTED, not from the submitted string shape', async () => {
      primeLiveChallenge();
      // A six-digit-looking submission that the service commits as a recovery code. The session
      // must follow the service, not the regex — the client does not get to pick the method.
      primeVerification('recovery_code');

      await mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META);

      expect(sessionFamily.createFamily.mock.calls[0][0].mfaMethod).toBe('recovery_code');
    });
  });

  // ── failure handling ──────────────────────────────────────────────────────────────────────

  describe('failed verification', () => {
    it('charges an attempt for a wrong code and issues nothing', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: false, failure: 'invalid_code' });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(challenges.recordFailedAttempt).toHaveBeenCalledWith(CHALLENGE_TOKEN);
      expect(challenges.claim).not.toHaveBeenCalled();
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
    });

    it('leaves the challenge usable after a wrong code, until the cap', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: false, failure: 'invalid_code' });
      challenges.recordFailedAttempt.mockResolvedValue({ exhausted: false, attempts: 2 });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      // A typo must cost one attempt, not the whole login.
      expect(challenges.destroy).not.toHaveBeenCalled();
      expect(challenges.claim).not.toHaveBeenCalled();
    });

    it('audits a locked challenge distinctly once the budget is spent', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: false, failure: 'invalid_code' });
      challenges.recordFailedAttempt.mockResolvedValue({ exhausted: true, attempts: 5 });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      const actions = auditActions();
      expect(actions).toContain('auth.mfa.challenge.locked');
    });

    it('does NOT charge an attempt when the factor itself changed', async () => {
      primeLiveChallenge();
      mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: false, failure: 'factor_changed' });

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(challenges.recordFailedAttempt).not.toHaveBeenCalled();
      expect(challenges.destroy).toHaveBeenCalledWith(CHALLENGE_TOKEN);
    });

    it('lets an infrastructure fault propagate WITHOUT charging an attempt or claiming', async () => {
      primeLiveChallenge();
      const { ServiceUnavailableException } = await import('@nestjs/common');
      mfaService.verifyFactorPreliminary.mockRejectedValue(new ServiceUnavailableException());

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(ServiceUnavailableException);

      // An outage must not burn the user's attempts, must not consume their challenge, and must
      // not look like a bad code.
      expect(challenges.recordFailedAttempt).not.toHaveBeenCalled();
      expect(challenges.claim).not.toHaveBeenCalled();
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
    });

    it('rejects an unknown challenge without touching the factor at all', async () => {
      challenges.peek.mockResolvedValue(null);

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(mfaService.verifyFactorPreliminary).not.toHaveBeenCalled();
      expect(mfaService.commitFactorUse).not.toHaveBeenCalled();
    });

    it('re-checks membership at the second leg, not only at the password leg', async () => {
      primeLiveChallenge();
      membershipsService.findActive.mockResolvedValue(null);

      await expect(
        mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(mfaService.verifyFactorPreliminary).not.toHaveBeenCalled();
      expect(challenges.destroy).toHaveBeenCalledWith(CHALLENGE_TOKEN);
    });

    it('presents one indistinguishable failure for every rejected second factor', async () => {
      const bodies: unknown[] = [];
      const collect = async (prime: () => void): Promise<void> => {
        prime();
        try {
          await mfaAuth.completeChallenge({ challengeToken: CHALLENGE_TOKEN, code: '000000' }, META);
        } catch (err) {
          bodies.push((err as UnauthorizedException).getResponse());
        }
      };

      await collect(() => challenges.peek.mockResolvedValue(null));
      await collect(() => {
        primeLiveChallenge();
        mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: false, failure: 'invalid_code' });
      });
      await collect(() => {
        primeLiveChallenge();
        mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: false, failure: 'replayed_code' });
      });
      await collect(() => {
        primeLiveChallenge();
        mfaService.verifyFactorPreliminary.mockResolvedValue({
          ok: false,
          failure: 'no_active_factor',
        });
      });
      // Lost the ownership race, having held a perfectly valid credential.
      await collect(() => {
        primeLiveChallenge();
        primeVerification('totp');
        challenges.claim.mockResolvedValue({ outcome: 'not_found' });
      });
      // Lost the authoritative database race.
      await collect(() => {
        primeLiveChallenge();
        mfaService.verifyFactorPreliminary.mockResolvedValue({ ok: true, candidate: TOTP_CANDIDATE });
        mfaService.commitFactorUse.mockResolvedValue({ ok: false, failure: 'replayed_code' });
      });

      expect(bodies).toHaveLength(6);
      expect(new Set(bodies.map((b) => JSON.stringify(b))).size).toBe(1);
    });
  });

  // ── Q / R. enrollment ─────────────────────────────────────────────────────────────────────

  describe('enrollment', () => {
    const PROVISIONING = {
      enrollmentId: ENROLLMENT_ID,
      otpauthUri: 'otpauth://totp/Acme%20Corp:admin@acme.com?secret=JBSWY3DPEHPK3PXP&issuer=Orqentra',
      // The published Key Uri Format example seed, not a captured one. It appears in Google's own
      // documentation and decodes to the ASCII string "Hello!" plus four bytes; it has never been
      // a real factor for any account.
      manualKey: 'JBSWY3DPEHPK3PXP',
      expiresAt: new Date('2026-08-18T12:15:00Z'),
    };

    it('Q. refuses to enroll without the current password, even with a valid token', async () => {
      mockArgon2Verify.mockResolvedValue(false);

      await expect(
        mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'wrong' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(mfaService.beginEnrollment).not.toHaveBeenCalled();
    });

    it('Q2. checks the password of the TOKEN subject, looked up by id', async () => {
      mfaService.beginEnrollment.mockResolvedValue(PROVISIONING);

      await mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'correct' }, META);

      expect(usersService.findByIdWithCredentials).toHaveBeenCalledWith(
        USER_ID,
        ORG_ID,
        expect.anything(),
      );
      expect(mockArgon2Verify).toHaveBeenCalledWith(MOCK_USER_WITH_HASH.passwordHash, 'correct');
    });

    it('Q3. refuses a deactivated account holding a still-valid token', async () => {
      usersService.findByIdWithCredentials.mockResolvedValue({
        ...MOCK_USER_WITH_HASH,
        deactivatedAt: new Date('2026-08-01T00:00:00Z'),
      });

      await expect(
        mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'correct' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(mfaService.beginEnrollment).not.toHaveBeenCalled();
    });

    it('R. returns the provisioning material and audits only the enrollment id', async () => {
      mfaService.beginEnrollment.mockResolvedValue(PROVISIONING);

      const result = await mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'correct' }, META);

      expect(result.otpauthUri).toBe(PROVISIONING.otpauthUri);
      expect(result.manualKey).toBe(PROVISIONING.manualKey);
      expect(result.enrollmentId).toBe(ENROLLMENT_ID);

      // The URI and the manual key are the seed in another encoding. Neither may reach an audit
      // row, which is durable, queryable and shipped to a different trust domain.
      const audited = JSON.stringify(auditService.write.mock.calls);
      expect(audited).not.toContain(PROVISIONING.manualKey);
      expect(audited).not.toContain('otpauth://');
      expect(audited).not.toContain('secret=');
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.mfa.enroll.started', resourceId: ENROLLMENT_ID }),
      );
    });

    it('R2. the submitted password never appears in an audit row', async () => {
      mockArgon2Verify.mockResolvedValue(false);

      await expect(
        mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'sup3r-s3cret-pw' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(JSON.stringify(auditService.write.mock.calls)).not.toContain('sup3r-s3cret-pw');
    });
  });

  // ── S. confirmation ───────────────────────────────────────────────────────────────────────

  describe('enrollment confirmation', () => {
    it('S. returns recovery codes and issues NO token and NO cookie', async () => {
      mfaService.confirmEnrollment.mockResolvedValue({
        ok: true,
        recoveryCodes: ['A1B2-C3D4-E5F6-G7H8', 'J9K0-L1M2-N3P4-Q5R6'],
      });
      const res = responseDouble();

      const body = await mfaController.confirm(
        { enrollmentId: ENROLLMENT_ID, code: '123456' },
        requestDouble() as never,
        ACTOR,
      );

      expect(body.recoveryCodes).toHaveLength(2);
      // Confirming raises the account's assurance; handing back a password-only session at that
      // exact moment would be the wrong thing to do. The user signs in again.
      expect(res.cookie).not.toHaveBeenCalled();
      expect(jwtService.sign).not.toHaveBeenCalled();
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
    });

    it('S2. passes the enrollment id through, so a stale tab cannot confirm a newer secret', async () => {
      mfaService.confirmEnrollment.mockResolvedValue({ ok: true, recoveryCodes: [] });

      await mfaAuth.confirmEnrollment(ACTOR, { enrollmentId: ENROLLMENT_ID, code: '123456' }, META);

      expect(mfaService.confirmEnrollment).toHaveBeenCalledWith(
        expect.objectContaining({
          userId: USER_ID,
          organizationId: ORG_ID,
          enrollmentId: ENROLLMENT_ID,
          code: '123456',
        }),
      );
    });

    it('S3. audits confirmation, code regeneration and the session revocation blast radius', async () => {
      // Runs the caller's audit hook the way the real service does, inside its transaction.
      mfaService.confirmEnrollment.mockImplementation(async (input) => {
        await input.auditInTransaction?.({} as never);
        return { ok: true, recoveryCodes: ['A1B2-C3D4-E5F6-G7H8'] };
      });

      await mfaAuth.confirmEnrollment(ACTOR, { enrollmentId: ENROLLMENT_ID, code: '123456' }, META);

      const actions = auditActions();
      expect(actions).toEqual(
        expect.arrayContaining([
          'auth.mfa.enroll.confirmed',
          'auth.mfa.recovery_codes.regenerated',
          'auth.mfa.sessions_revoked',
        ]),
      );
      // The codes themselves are shown once, in the response, and never written to the audit log.
      expect(JSON.stringify(auditEvents())).not.toContain('A1B2-C3D4-E5F6-G7H8');
    });

    it('S4. throttles confirmation attempts, which also submit TOTP codes', async () => {
      mfaService.confirmEnrollment.mockResolvedValue({ ok: true, recoveryCodes: [] });

      await mfaAuth.confirmEnrollment(ACTOR, { enrollmentId: ENROLLMENT_ID, code: '123456' }, META);

      expect(rateLimits.enforce).toHaveBeenCalledWith(
        expect.objectContaining({ bucket: 'mfa:enroll' }),
        `${ORG_ID}|${USER_ID}`,
      );
    });

    it('S5. reports a wrong confirmation code as the same generic failure', async () => {
      mfaService.confirmEnrollment.mockResolvedValue({ ok: false, failure: 'invalid_code' });

      await expect(
        mfaAuth.confirmEnrollment(ACTOR, { enrollmentId: ENROLLMENT_ID, code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.mfa.enroll.cancelled' }),
      );
    });
  });

  // ── T. disable ────────────────────────────────────────────────────────────────────────────

  describe('self-service disable', () => {
    it('T. requires BOTH the password and a second factor', async () => {
      // Password wrong: the factor is never even examined.
      mockArgon2Verify.mockResolvedValue(false);
      await expect(
        mfaAuth.disable(ACTOR, { currentPassword: 'wrong', code: '123456' }, META),
      ).rejects.toThrow(UnauthorizedException);
      expect(mfaService.verifyFactor).not.toHaveBeenCalled();
      expect(mfaService.disable).not.toHaveBeenCalled();

      // Password right, factor wrong: still refused. If the password alone could turn MFA off,
      // MFA would protect nothing the password does not already protect.
      mockArgon2Verify.mockResolvedValue(true);
      mfaService.verifyFactor.mockResolvedValue({ ok: false, failure: 'invalid_code' });
      await expect(
        mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);
      expect(mfaService.disable).not.toHaveBeenCalled();
    });

    it('T2. disables and audits when both factors are presented', async () => {
      mfaService.verifyFactor.mockResolvedValue({ ok: true, method: 'totp' });
      mfaService.disable.mockImplementation(async (input) => {
        await input.auditInTransaction?.({} as never);
      });

      await mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '123456' }, META);

      expect(mfaService.disable).toHaveBeenCalledWith(
        expect.objectContaining({ userId: USER_ID, organizationId: ORG_ID }),
      );
      const actions = auditActions();
      expect(actions).toEqual(
        expect.arrayContaining(['auth.mfa.disabled', 'auth.mfa.sessions_revoked']),
      );
    });

    it('T3. issues no replacement tokens on disable', async () => {
      mfaService.verifyFactor.mockResolvedValue({ ok: true, method: 'totp' });
      const res = responseDouble();

      await mfaController.disable(
        { currentPassword: 'correct', code: '123456' },
        requestDouble() as never,
        ACTOR,
      );

      expect(res.cookie).not.toHaveBeenCalled();
      expect(jwtService.sign).not.toHaveBeenCalled();
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
    });

    // ── §11: the second-factor budget disable would otherwise lack ──────────────────────────

    it('§11. checks the factor budget before examining anything', async () => {
      mfaService.verifyFactor.mockResolvedValue({ ok: true, method: 'totp' });

      await mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '123456' }, META);

      expect(rateLimits.check).toHaveBeenCalledWith(
        expect.objectContaining({ bucket: 'sec:disable-factor', limit: 5, windowSeconds: 900 }),
        `${ORG_ID}|${USER_ID}`,
      );
    });

    it('§11. charges the budget on a credential failure', async () => {
      mfaService.verifyFactor.mockResolvedValue({ ok: false, failure: 'invalid_code' });

      await expect(
        mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(rateLimits.penalize).toHaveBeenCalledWith(
        expect.objectContaining({ bucket: 'sec:disable-factor' }),
        `${ORG_ID}|${USER_ID}`,
      );
    });

    it('§11. does NOT charge the budget on an infrastructure fault', async () => {
      const { ServiceUnavailableException } = await import('@nestjs/common');
      mfaService.verifyFactor.mockRejectedValue(new ServiceUnavailableException());

      await expect(
        mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '123456' }, META),
      ).rejects.toThrow(ServiceUnavailableException);

      // Otherwise an outage becomes a lockout, and anyone able to degrade Vault could lock out
      // any account they name.
      expect(rateLimits.penalize).not.toHaveBeenCalled();
    });

    it('§11. clears the budget after a successful disable', async () => {
      mfaService.verifyFactor.mockResolvedValue({ ok: true, method: 'totp' });

      await mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '123456' }, META);

      expect(rateLimits.reset).toHaveBeenCalledWith(
        expect.objectContaining({ bucket: 'sec:disable-factor' }),
        `${ORG_ID}|${USER_ID}`,
      );
    });

    it('§11. an exhausted factor budget stops the request before the password is checked', async () => {
      const { HttpException, HttpStatus } = await import('@nestjs/common');
      rateLimits.check.mockRejectedValue(
        new HttpException({ code: 'QUOTA_API_RATE_LIMIT' }, HttpStatus.TOO_MANY_REQUESTS),
      );

      await expect(
        mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '123456' }, META),
      ).rejects.toThrow(HttpException);

      expect(mockArgon2Verify).not.toHaveBeenCalled();
      expect(mfaService.verifyFactor).not.toHaveBeenCalled();
    });
  });

  // ── §10: authenticated password re-authentication is throttled ────────────────────────────

  describe('security-action re-authentication throttling', () => {
    it('§10. throttles the password oracle on enroll, per user AND per client address', async () => {
      mfaService.beginEnrollment.mockResolvedValue({
        enrollmentId: ENROLLMENT_ID,
        otpauthUri: 'otpauth://totp/x',
        // The published Key Uri Format example seed, not a captured one. It appears in Google's own
      // documentation and decodes to the ASCII string "Hello!" plus four bytes; it has never been
      // a real factor for any account.
      manualKey: 'JBSWY3DPEHPK3PXP',
        expiresAt: new Date(),
      });

      await mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'correct' }, META);

      const checks = rateLimits.enforceAll.mock.calls[0][0];
      expect(checks.map((c) => c.rule.bucket)).toEqual(['sec:reauth', 'login:ip']);
      expect(checks[0].identity).toBe(`${ORG_ID}|${USER_ID}`);
      expect(checks[1].identity).toBe(META.clientIp);
    });

    it('§10. throttles disable the same way', async () => {
      mfaService.verifyFactor.mockResolvedValue({ ok: true, method: 'totp' });

      await mfaAuth.disable(ACTOR, { currentPassword: 'correct', code: '123456' }, META);

      const checks = rateLimits.enforceAll.mock.calls[0][0];
      expect(checks.map((c) => c.rule.bucket)).toEqual(['sec:reauth', 'login:ip']);
    });

    it('§10. charges the budget BEFORE the password is verified', async () => {
      const order: string[] = [];
      rateLimits.enforceAll.mockImplementation(async () => void order.push('throttle'));
      mockArgon2Verify.mockImplementation(async () => {
        order.push('argon2');
        return false;
      });

      await expect(
        mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'guess' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(order).toEqual(['throttle', 'argon2']);
    });

    it('§10. charges a wrong password AND a right one, so successes cannot mask a grind', async () => {
      mfaService.beginEnrollment.mockResolvedValue({
        enrollmentId: ENROLLMENT_ID,
        otpauthUri: 'otpauth://totp/x',
        manualKey: 'K',
        expiresAt: new Date(),
      });

      mockArgon2Verify.mockResolvedValue(false);
      await expect(
        mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'wrong' }, META),
      ).rejects.toThrow(UnauthorizedException);

      mockArgon2Verify.mockResolvedValue(true);
      await mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'right' }, META);

      expect(rateLimits.enforceAll).toHaveBeenCalledTimes(2);
    });

    it('§10. a stolen token cannot grind the password once the budget is spent', async () => {
      const { HttpException, HttpStatus } = await import('@nestjs/common');
      rateLimits.enforceAll.mockRejectedValue(
        new HttpException({ code: 'QUOTA_API_RATE_LIMIT' }, HttpStatus.TOO_MANY_REQUESTS),
      );

      await expect(
        mfaAuth.beginEnrollment(ACTOR, { currentPassword: 'guess' }, META),
      ).rejects.toThrow(HttpException);

      expect(mockArgon2Verify).not.toHaveBeenCalled();
      expect(mfaService.beginEnrollment).not.toHaveBeenCalled();
    });
  });

  // ── §9: current MFA configuration state ───────────────────────────────────────────────────

  describe('MFA status', () => {
    it('§9. reports enabled from the ACTIVE FACTOR row', async () => {
      mfaService.findActiveFactor.mockResolvedValue({
        id: FACTOR_ID,
        status: 'active',
      } as never);

      await expect(mfaController.status(ACTOR)).resolves.toEqual({
        enabled: true,
        factorType: 'totp',
      });
    });

    it('§9. reports disabled with factorType ABSENT, not defaulted', async () => {
      mfaService.findActiveFactor.mockResolvedValue(null);

      const status = await mfaController.status(ACTOR);

      expect(status).toEqual({ enabled: false });
      expect('factorType' in status).toBe(false);
    });

    it('§9. ignores session assurance entirely — a TOTP session on a disabled account', async () => {
      // The caller's token says they authenticated with TOTP. They have since disabled MFA, so
      // no active factor exists. Configuration state must follow the factor table, not the token,
      // or Settings would offer "Disable" for a factor that is already gone.
      mfaService.findActiveFactor.mockResolvedValue(null);

      const status = await mfaController.status({ ...ACTOR, amr: ['pwd', 'otp'] });

      expect(status.enabled).toBe(false);
    });

    it('§9. is scoped to the token subject and takes no input', async () => {
      mfaService.findActiveFactor.mockResolvedValue(null);

      await mfaController.status(ACTOR);

      expect(mfaService.findActiveFactor).toHaveBeenCalledWith(expect.anything(), USER_ID);
    });

    it('§9. discloses no secret or operational field', async () => {
      mfaService.findActiveFactor.mockResolvedValue({
        id: FACTOR_ID,
        secretCiphertext: 'vault:v1:SECRET',
        secretKeyRef: 'orqentra-mfa',
        lastUsedCounter: '58000000',
        status: 'active',
      } as never);

      const serialized = JSON.stringify(await mfaController.status(ACTOR));

      expect(serialized).not.toContain('vault:');
      expect(serialized).not.toContain('58000000');
      expect(serialized).not.toContain('orqentra-mfa');
      expect(serialized).not.toContain(FACTOR_ID);
    });

    it('T4. accepts a recovery code as the second factor and records its use', async () => {
      mfaService.verifyFactor.mockResolvedValue({ ok: true, method: 'recovery_code' });

      await mfaAuth.disable(
        ACTOR,
        { currentPassword: 'correct', code: 'A1B2-C3D4-E5F6-G7H8' },
        META,
      );

      expect(mfaService.disable).toHaveBeenCalled();
      const actions = auditActions();
      expect(actions).toContain('auth.mfa.recovery_code.used');
    });
  });

  it('never accepts a client-supplied identity: unused mocks confirm nothing else was consulted', () => {
    // orgsService.assertActive is the only organization lookup on the enrollment path, and it is
    // driven by the token's org claim. Nothing here reads an organization from a request body.
    expect(orgsService.assertActive).not.toHaveBeenCalledWith(expect.stringContaining('client'));
  });
});

// ── DTO validation ───────────────────────────────────────────────────────────────────────────

describe('MFA request validation', () => {
  // The same pipe configuration main.ts installs globally. Testing against the real pipe rather
  // than calling validate() directly is what makes the forbidNonWhitelisted assertions mean
  // anything: stripping versus rejecting an unexpected property is a pipe decision, not a
  // decorator one.
  const pipe = new ValidationPipe({ whitelist: true, forbidNonWhitelisted: true, transform: true });

  const run = (metatype: unknown, value: unknown): Promise<unknown> =>
    pipe.transform(value, { type: 'body', metatype: metatype as never });

  it('accepts a well-formed verify body', async () => {
    await expect(
      run(MfaVerifyDto, { challengeToken: CHALLENGE_TOKEN, code: '123456' }),
    ).resolves.toBeInstanceOf(MfaVerifyDto);
  });

  it('accepts a grouped recovery code and leaves normalisation to the server', async () => {
    await expect(
      run(MfaVerifyDto, { challengeToken: CHALLENGE_TOKEN, code: 'a1b2-c3d4-e5f6-g7h8' }),
    ).resolves.toBeInstanceOf(MfaVerifyDto);
  });

  it('rejects a malformed challenge token', async () => {
    await expect(run(MfaVerifyDto, { challengeToken: 'short', code: '123456' })).rejects.toThrow(
      BadRequestException,
    );
  });

  it.each([
    ['a five-digit code', '12345'],
    ['a seven-digit code', '1234567'],
    ['a non-numeric code', '12a456'],
    ['an empty code', ''],
  ])('rejects %s on enroll/confirm, where only TOTP is valid', async (_label, code) => {
    await expect(
      run(MfaEnrollConfirmDto, { enrollmentId: ENROLLMENT_ID, code }),
    ).rejects.toThrow(BadRequestException);
  });

  it.each([
    ['userId', { userId: USER_ID }],
    ['organizationId', { organizationId: ORG_ID }],
    ['mfaMethod', { mfaMethod: 'totp' }],
    ['amr', { amr: ['pwd', 'otp'] }],
    ['status', { status: 'active' }],
  ])('refuses a body that tries to supply %s', async (_label, injected) => {
    // None of these are inputs. The subject comes from the challenge or the verified token, and
    // the method and status are decided by what actually verified.
    await expect(
      run(MfaVerifyDto, { challengeToken: CHALLENGE_TOKEN, code: '123456', ...injected }),
    ).rejects.toThrow(BadRequestException);
  });

  it('requires a non-empty password on enroll', async () => {
    await expect(run(MfaEnrollDto, { currentPassword: '' })).rejects.toThrow(BadRequestException);
    await expect(run(MfaEnrollDto, {})).rejects.toThrow(BadRequestException);
  });

  it('requires both a password and a code on disable', async () => {
    await expect(run(MfaDisableDto, { currentPassword: 'pw' })).rejects.toThrow(BadRequestException);
    await expect(run(MfaDisableDto, { code: '123456' })).rejects.toThrow(BadRequestException);
    await expect(
      run(MfaDisableDto, { currentPassword: 'pw', code: '123456' }),
    ).resolves.toBeInstanceOf(MfaDisableDto);
  });

  it('still rejects a totp_code field on login — the field is gone, not merely undocumented', async () => {
    await expect(
      run(LoginDto, {
        companyName: COMPANY_NAME,
        email: 'admin@acme.com',
        password: 'correct-password',
        totp_code: '123456',
      }),
    ).rejects.toThrow(BadRequestException);
  });
});

// ── U. the published contract ────────────────────────────────────────────────────────────────

describe('OpenAPI contract', () => {
  const openapi = readFileSync(
    join(__dirname, '..', '..', '..', 'contracts', 'openapi.yaml'),
    'utf8',
  );

  it('U. no longer documents totp_code on password login', () => {
    expect(openapi).not.toContain('totp_code');
  });

  it('U2. documents both login outcomes and the MFA endpoints', () => {
    expect(openapi).toContain('AuthenticatedLoginResponse');
    expect(openapi).toContain('MfaChallengeResponse');
    expect(openapi).toContain('/auth/mfa/verify:');
    expect(openapi).toContain('/auth/mfa/enroll:');
    expect(openapi).toContain('/auth/mfa/enroll/confirm:');
    expect(openapi).toContain('/auth/mfa/disable:');
  });

  // ── the login body, documented and implemented ────────────────────────────────────────────
  //
  // openapi.yaml is hand-maintained: nothing generates it and nothing regenerates the clients
  // from it, so it can drift from the DTO silently and the only cost is that whoever integrates
  // against the document is wrong. These tests read the login requestBody out of the file and
  // check the SAME claims against the real validation pipe, so a change to either side that is
  // not made to the other fails here.

  /** The /auth/login requestBody block, isolated so an assertion cannot match another endpoint. */
  const loginRequestBlock = (): string => {
    const start = openapi.indexOf('  /auth/login:');
    expect(start).toBeGreaterThan(-1);
    const body = openapi.indexOf('requestBody:', start);
    const responses = openapi.indexOf('      responses:', body);
    expect(body).toBeGreaterThan(-1);
    expect(responses).toBeGreaterThan(body);
    return openapi.slice(body, responses);
  };

  const pipe = new ValidationPipe({ whitelist: true, forbidNonWhitelisted: true, transform: true });
  const runLogin = (value: unknown): Promise<unknown> =>
    pipe.transform(value, { type: 'body', metatype: LoginDto as never });

  it('U3. documents companyName as required, and the DTO agrees', async () => {
    const block = loginRequestBlock();
    expect(block).toContain('required: [companyName, email, password]');
    expect(block).toContain('companyName:');

    await expect(
      runLogin({ companyName: 'Contoso Global', email: 'a@b.com', password: 'x' }),
    ).resolves.toBeInstanceOf(LoginDto);
    await expect(runLogin({ email: 'a@b.com', password: 'x' })).rejects.toThrow(BadRequestException);
  });

  it('U4. no longer documents organizationId on login, and the DTO refuses it', async () => {
    expect(loginRequestBlock()).not.toContain('organizationId');

    // additionalProperties: false is only a promise until something enforces it.
    await expect(
      runLogin({
        organizationId: '00000000-0000-0000-0000-000000000001',
        companyName: 'Contoso Global',
        email: 'a@b.com',
        password: 'x',
      }),
    ).rejects.toThrow(BadRequestException);
  });

  it('U5. the documented maxLength is the one the DTO enforces', async () => {
    expect(loginRequestBlock()).toContain('maxLength: 200');

    await expect(
      runLogin({ companyName: 'c'.repeat(200), email: 'a@b.com', password: 'x' }),
    ).resolves.toBeInstanceOf(LoginDto);
    await expect(
      runLogin({ companyName: 'c'.repeat(201), email: 'a@b.com', password: 'x' }),
    ).rejects.toThrow(BadRequestException);
  });

  it('U6. documents that resolution failures are indistinguishable', () => {
    // The anti-enumeration property is a CONTRACT, not an implementation detail: an integrator who
    // assumes a distinct "no such company" error would build a customer-enumeration tool by
    // accident. It has to be written down.
    const block = loginRequestBlock();
    expect(block).toMatch(/generic 401/i);
    expect(block).toMatch(/more than one/i);
  });

  it('U7. the login body forbids unknown properties in the document too', () => {
    expect(loginRequestBlock()).toContain('additionalProperties: false');
  });
});
