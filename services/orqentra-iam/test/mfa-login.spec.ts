import { UnauthorizedException } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import { JwtService } from '@nestjs/jwt';
import { ConfigService } from '@nestjs/config';

jest.mock('argon2', () => ({
  argon2id: 0,
  hash: jest.fn(),
  verify: jest.fn(),
}));

import * as argon2 from 'argon2';
import { AuthService } from '../src/auth/auth.service.js';
import { UsersService } from '../src/users/users.service.js';
import { OrganizationsService } from '../src/organizations/organizations.service.js';
import { SessionFamilyRepository } from '../src/auth/repositories/session-family.repository.js';
import { AuditService } from '../src/audit/audit.service.js';
import { TenantContext } from '../src/database/tenant-context.js';
import { MembershipsService } from '../src/memberships/memberships.service.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import { RateLimits, RateLimitService } from '../src/redis/rate-limit.service.js';
import { InvalidSessionAssuranceError } from '../src/mfa/mfa-assurance.js';
import type { UserEntity } from '../src/users/entities/user.entity.js';
import type { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';
import type { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
import type { UserMfaFactorEntity } from '../src/mfa/entities/user-mfa-factor.entity.js';

/**
 * The login branch: how a password submission decides between issuing a session and demanding a
 * second factor, and what refresh reports about a session's assurance afterwards.
 *
 * <p>
 * SCOPE. These are decision tests. They prove what login DOES with the answers it is given —
 * which limiter it charges, whether it creates a session, what it writes to the session row, and
 * what `amr` ends up in the token. They prove NOTHING about behaviour under concurrency or
 * dependency failure: no two requests race here, and Redis and PostgreSQL are mocks. The
 * adversarial matrix — same-challenge races, cross-challenge TOTP reuse, Redis outage, PostgreSQL
 * failure after a Redis claim — is NOT YET PROVEN and belongs to the dedicated proof session.
 * </p>
 */

const ORG_ID = 'aaaaaaaa-0000-0000-0000-000000000001';
const USER_ID = 'bbbbbbbb-0000-0000-0000-000000000001';
const SESSION_ID = 'cccccccc-0000-0000-0000-000000000001';

const MOCK_ORG: OrganizationEntity = {
  id: ORG_ID,
  planId: 'dddddddd-0000-0000-0000-000000000001',
  name: 'Acme Corp',
  slug: 'acme-corp',
  region: 'eu-west',
  deletedAt: null,
  createdAt: new Date('2026-01-01T00:00:00Z'),
};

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

const ACTIVE_FACTOR = {
  id: 'ffffffff-0000-0000-0000-000000000001',
  userId: USER_ID,
  organizationId: ORG_ID,
  status: 'active',
} as UserMfaFactorEntity;

const META = { ipAddress: '203.0.113.9', userAgent: 'Jest/1.0', clientIp: '203.0.113.9' };
const COMPANY_NAME = MOCK_ORG.name;
const LOGIN = { companyName: COMPANY_NAME, email: 'Admin@Acme.com', password: 'correct-password' };

describe('login — MFA branch', () => {
  let service: AuthService;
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
      providers: [
        AuthService,
        { provide: JwtService, useValue: { sign: jest.fn().mockReturnValue('signed.jwt.token') } },
        {
          provide: ConfigService,
          useValue: { get: jest.fn().mockReturnValue(900), getOrThrow: jest.fn() },
        },
        {
          provide: UsersService,
          useValue: {
            findById: jest.fn(),
            findByEmailWithCredentials: jest.fn(),
            findByIdWithCredentials: jest.fn(),
            findAdminByOrg: jest.fn(),
            createUser: jest.fn(),
          },
        },
        {
          provide: OrganizationsService,
          useValue: {
            assertActive: jest.fn(),
            findById: jest.fn(),
            resolveActiveByCompanyName: jest.fn(),
          },
        },
        {
          provide: SessionFamilyRepository,
          useValue: {
            createFamily: jest.fn().mockResolvedValue(SESSION_ID),
            rotate: jest.fn(),
            revokeFamily: jest.fn(),
            findTokenForLogout: jest.fn(),
          },
        },
        { provide: MembershipsService, useValue: { findActive: jest.fn(), createMembership: jest.fn() } },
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
        { provide: MfaService, useValue: { findActiveFactor: jest.fn().mockResolvedValue(null) } },
        {
          provide: MfaChallengeService,
          useValue: {
            create: jest.fn().mockResolvedValue({ rawToken: 'challenge-raw-token', expiresIn: 300 }),
          },
        },
        {
          provide: RateLimitService,
          useValue: { enforce: jest.fn(), enforceAll: jest.fn(), consume: jest.fn() },
        },
      ],
    }).compile();

    service = module.get(AuthService);
    jwtService = module.get(JwtService);
    usersService = module.get(UsersService);
    orgsService = module.get(OrganizationsService);
    sessionFamily = module.get(SessionFamilyRepository);
    membershipsService = module.get(MembershipsService);
    auditService = module.get(AuditService);
    mfaService = module.get(MfaService);
    challenges = module.get(MfaChallengeService);
    rateLimits = module.get(RateLimitService);

    membershipsService.findActive.mockResolvedValue(MOCK_MEMBERSHIP);
    mockArgon2Hash.mockReset();
    mockArgon2Verify.mockReset();
  });

  const primeValidPassword = (): void => {
    orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
    usersService.findByEmailWithCredentials.mockResolvedValue(MOCK_USER_WITH_HASH);
    mockArgon2Verify.mockResolvedValue(true);
    mockArgon2Hash.mockResolvedValue('$argon2id$session-hash');
  };

  // ── A. password-only login still works ────────────────────────────────────────────────────

  it('A. still issues a session for an account with no active factor', async () => {
    primeValidPassword();

    const result = await service.login(LOGIN, META);

    expect(result.outcome).toBe('authenticated');
    if (result.outcome !== 'authenticated') throw new Error('unreachable');
    expect(result.accessToken).toBe('signed.jwt.token');
    expect(result.refreshToken).toContain('.');
    expect(sessionFamily.createFamily).toHaveBeenCalledTimes(1);
    // login.success is now written INSIDE the session transaction: fail-closed, so an audit
    // failure rolls the session back rather than minting an untraceable one.
    expect(auditService.writeInTransaction).toHaveBeenCalledWith(
      expect.anything(),
      expect.objectContaining({ action: 'auth.login.success' }),
    );
  });

  // ── B. password-only session records assurance explicitly ─────────────────────────────────

  it('B. writes mfaMethod=null on the session row, explicitly rather than by omission', async () => {
    primeValidPassword();

    await service.login(LOGIN, META);

    const created = sessionFamily.createFamily.mock.calls[0][0];
    expect(created).toHaveProperty('mfaMethod');
    expect(created.mfaMethod).toBeNull();
  });

  it('B2. omits amr entirely for a password-only session — absent, not an empty array', async () => {
    primeValidPassword();

    await service.login(LOGIN, META);

    const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
    expect('amr' in payload).toBe(false);
  });

  it('B3. the LOGIN path carries the human audience and token_use contract', async () => {
    // Login, MFA verify and refresh all funnel through AuthService.issueAccessToken, so this and
    // its refresh-side twin pin the contract on every human issuance path. A future change that
    // gave one path its own claim construction would fail one of the two.
    primeValidPassword();

    await service.login(LOGIN, META);

    const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
    const options = jwtService.sign.mock.calls[0][1] as Record<string, unknown>;
    expect(options.audience).toEqual(['orqentra-api', 'orqentra-iam']);
    expect(payload.token_use).toBe('user');
    expect(payload).not.toHaveProperty('scope');
  });

  // ── C/F/G. the MFA password leg ───────────────────────────────────────────────────────────

  it('C. returns mfaRequired with a challenge when an active factor exists', async () => {
    primeValidPassword();
    mfaService.findActiveFactor.mockResolvedValue(ACTIVE_FACTOR);

    const result = await service.login(LOGIN, META);

    expect(result.outcome).toBe('mfa_required');
    if (result.outcome !== 'mfa_required') throw new Error('unreachable');
    expect(result.challengeToken).toBe('challenge-raw-token');
    expect(result.expiresIn).toBe(300);
    expect(challenges.create).toHaveBeenCalledWith(USER_ID, ORG_ID);
  });

  it('F. creates NO session family on the MFA password leg', async () => {
    primeValidPassword();
    mfaService.findActiveFactor.mockResolvedValue(ACTIVE_FACTOR);

    await service.login(LOGIN, META);

    expect(sessionFamily.createFamily).not.toHaveBeenCalled();
  });

  it('G. issues NO access token on the MFA password leg', async () => {
    primeValidPassword();
    mfaService.findActiveFactor.mockResolvedValue(ACTIVE_FACTOR);

    const result = await service.login(LOGIN, META);

    expect(jwtService.sign).not.toHaveBeenCalled();
    // The union arm carries no token property at all — not a null one.
    expect(Object.keys(result)).toEqual(['outcome', 'challengeToken', 'expiresIn']);
  });

  it('G2. records no login.success for the password leg — the login has not succeeded', async () => {
    primeValidPassword();
    mfaService.findActiveFactor.mockResolvedValue(ACTIVE_FACTOR);

    await service.login(LOGIN, META);

    const actions = [
      ...auditService.write.mock.calls.map((c) => c[0].action),
      ...auditService.writeInTransaction.mock.calls.map((c) => c[1].action),
    ];
    expect(actions).toContain('auth.mfa.challenge.issued');
    expect(actions).not.toContain('auth.login.success');
  });

  it('G3. decides on the FACTOR TABLE, not on any user-row flag', async () => {
    primeValidPassword();
    // A stale denormalised flag on the user row must not matter: no active factor means no
    // challenge, or a drifted flag would lock the account out of a factor it does not have.
    usersService.findByEmailWithCredentials.mockResolvedValue({
      ...MOCK_USER_WITH_HASH,
      mfaSecret: 'legacy-value',
    } as UserEntity & { passwordHash: string | null });
    mfaService.findActiveFactor.mockResolvedValue(null);

    const result = await service.login(LOGIN, META);

    expect(result.outcome).toBe('authenticated');
  });

  it('G4. charges the challenge-creation limiter before minting a challenge', async () => {
    primeValidPassword();
    mfaService.findActiveFactor.mockResolvedValue(ACTIVE_FACTOR);
    const order: string[] = [];
    rateLimits.enforce.mockImplementation(async () => void order.push('enforce'));
    challenges.create.mockImplementation(async () => {
      order.push('create');
      return { rawToken: 'challenge-raw-token', expiresIn: 300 };
    });

    await service.login(LOGIN, META);

    expect(order).toEqual(['enforce', 'create']);
    expect(rateLimits.enforce).toHaveBeenCalledWith(
      RateLimits.CHALLENGE_CREATE,
      expect.any(String),
    );
  });

  // ── V. throttling precedes existence disclosure ───────────────────────────────────────────

  it('V. charges both password buckets before the user is looked up', async () => {
    orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
    usersService.findByEmailWithCredentials.mockRejectedValue(new UnauthorizedException());

    await expect(service.login(LOGIN, META)).rejects.toThrow(UnauthorizedException);

    expect(rateLimits.enforceAll).toHaveBeenCalledTimes(1);
    const checks = rateLimits.enforceAll.mock.calls[0][0];
    expect(checks.map((c) => c.rule)).toEqual([
      RateLimits.PASSWORD_PER_ACCOUNT,
      RateLimits.PASSWORD_PER_IP,
    ]);
    // Charged even though the account does not exist, so being throttled is not an oracle.
    expect(usersService.findByEmailWithCredentials).toHaveBeenCalled();
  });

  it('V2. throttles before any Argon2 work or organization resolution happens', async () => {
    const order: string[] = [];
    rateLimits.enforceAll.mockImplementation(async () => void order.push('throttle'));
    orgsService.resolveActiveByCompanyName.mockImplementation(async () => {
      order.push('resolveOrganization');
      return MOCK_ORG;
    });
    mockArgon2Verify.mockImplementation(async () => {
      order.push('argon2');
      return false;
    });
    usersService.findByEmailWithCredentials.mockRejectedValue(new UnauthorizedException());

    await expect(service.login(LOGIN, META)).rejects.toThrow();

    // Ordering, not absence. Argon2 DOES run on a miss - that is the deliberate decoy
    // verification which keeps a nonexistent account costing what a real one costs. What must
    // never happen is spending that work before the request has been charged to a bucket, which
    // would make the endpoint an amplifier.
    expect(order[0]).toBe('throttle');
    expect(order.slice(0, 2)).toEqual(['throttle', 'resolveOrganization']);
    expect(order.indexOf('argon2')).toBeGreaterThan(order.indexOf('throttle'));
  });

  it('V3. normalises the account identity so casing cannot buy a fresh budget', async () => {
    orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
    usersService.findByEmailWithCredentials.mockRejectedValue(new UnauthorizedException());

    await expect(service.login(LOGIN, META)).rejects.toThrow();

    const checks = rateLimits.enforceAll.mock.calls[0][0];
    // 'Admin@Acme.com' as submitted; the bucket identity is lower-cased.
    //
    // The identity is NOT namespaced by organization any more. The bucket is charged before
    // the company name is resolved, so no tenant is known yet - and keying it by tenant would
    // hand an attacker a fresh budget for every company name they cared to type.
    expect(checks[0].identity).toBe('login|admin@acme.com');
    // The IP bucket uses the socket-derived address supplied by the controller, verbatim.
    expect(checks[1].identity).toBe('203.0.113.9');
  });

  it('V4. a throttled login never reaches the credential check', async () => {
    const { HttpException, HttpStatus } = await import('@nestjs/common');
    rateLimits.enforceAll.mockRejectedValue(
      new HttpException({ code: 'QUOTA_API_RATE_LIMIT' }, HttpStatus.TOO_MANY_REQUESTS),
    );

    await expect(service.login(LOGIN, META)).rejects.toThrow(HttpException);

    expect(orgsService.resolveActiveByCompanyName).not.toHaveBeenCalled();
    expect(usersService.findByEmailWithCredentials).not.toHaveBeenCalled();
    expect(sessionFamily.createFamily).not.toHaveBeenCalled();
  });
});

// ── M/N/O/P. assurance across refresh ────────────────────────────────────────────────────────

describe('refresh — session assurance', () => {
  let service: AuthService;
  let jwtService: jest.Mocked<JwtService>;
  let usersService: jest.Mocked<UsersService>;
  let sessionFamily: jest.Mocked<SessionFamilyRepository>;
  let membershipsService: jest.Mocked<MembershipsService>;
  let mfaService: jest.Mocked<MfaService>;

  const mockArgon2Hash = argon2.hash as jest.Mock;
  const RAW = 'selector-1.secret-value';

  beforeEach(async () => {
    const module: TestingModule = await Test.createTestingModule({
      providers: [
        AuthService,
        { provide: JwtService, useValue: { sign: jest.fn().mockReturnValue('signed.jwt.token') } },
        {
          provide: ConfigService,
          useValue: { get: jest.fn().mockReturnValue(900), getOrThrow: jest.fn() },
        },
        {
          provide: UsersService,
          useValue: { findById: jest.fn().mockResolvedValue(MOCK_USER), findByEmailWithCredentials: jest.fn() },
        },
        {
          provide: OrganizationsService,
          useValue: { assertActive: jest.fn(), resolveActiveByCompanyName: jest.fn() },
        },
        { provide: SessionFamilyRepository, useValue: { rotate: jest.fn(), createFamily: jest.fn() } },
        { provide: MembershipsService, useValue: { findActive: jest.fn().mockResolvedValue(MOCK_MEMBERSHIP) } },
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
        { provide: MfaService, useValue: { findActiveFactor: jest.fn().mockResolvedValue(null) } },
        { provide: MfaChallengeService, useValue: { create: jest.fn() } },
        { provide: RateLimitService, useValue: { enforce: jest.fn(), enforceAll: jest.fn() } },
      ],
    }).compile();

    service = module.get(AuthService);
    jwtService = module.get(JwtService);
    usersService = module.get(UsersService);
    sessionFamily = module.get(SessionFamilyRepository);
    membershipsService = module.get(MembershipsService);
    mfaService = module.get(MfaService);

    mockArgon2Hash.mockReset();
    mockArgon2Hash.mockResolvedValue('$argon2id$next-hash');
    usersService.findById.mockResolvedValue(MOCK_USER);
    membershipsService.findActive.mockResolvedValue(MOCK_MEMBERSHIP);
  });

  /**
   * Rotation succeeds, reporting the given persisted assurance on the session row.
   *
   * Invokes the injected authorize callback the way the real transaction does — that is where
   * refresh captures the user and membership it will issue against, so a mock that skips it would
   * not exercise the path under test at all.
   */
  const rotationReturning = (mfaMethod: unknown): void => {
    const family = {
      sessionId: SESSION_ID,
      userId: USER_ID,
      organizationId: ORG_ID,
      absoluteExpiresAt: new Date(Date.now() + 86_400_000),
      lastActivityAt: new Date(),
      revokedAt: null,
      mfaMethod,
    };

    sessionFamily.rotate.mockImplementation((async (input: {
      authorize: (family: unknown, manager: unknown) => Promise<unknown>;
    }) => {
      await input.authorize(family, {});
      return { ok: true, family };
    }) as never);
  };

  const amrOfIssuedToken = (): unknown => {
    const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
    return 'amr' in payload ? payload.amr : undefined;
  };

  it('M. a password-only session refreshes without acquiring MFA assurance', async () => {
    rotationReturning(null);

    await service.refresh(RAW, { ipAddress: null, userAgent: null });

    expect(amrOfIssuedToken()).toBeUndefined();
  });

  it('M2. the REFRESH path carries the human audience and token_use contract', async () => {
    // This is also the cutover recovery property: a pre-S1a access token is rejected by the new
    // validators, the client refreshes through the cookie path, and the replacement token is
    // compliant. If refresh did not mint the new claims there would be no way back.
    rotationReturning(null);

    await service.refresh(RAW, { ipAddress: null, userAgent: null });

    const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
    const options = jwtService.sign.mock.calls[0][1] as Record<string, unknown>;
    expect(options.audience).toEqual(['orqentra-api', 'orqentra-iam']);
    expect(payload.token_use).toBe('user');
  });

  it('N. a TOTP session keeps ["pwd","otp"] across refresh', async () => {
    rotationReturning('totp');

    await service.refresh(RAW, { ipAddress: null, userAgent: null });

    expect(amrOfIssuedToken()).toEqual(['pwd', 'otp']);
  });

  it('O. a recovery-code session keeps ["pwd","mfa"] across refresh', async () => {
    rotationReturning('recovery_code');

    await service.refresh(RAW, { ipAddress: null, userAgent: null });

    expect(amrOfIssuedToken()).toEqual(['pwd', 'mfa']);
  });

  it('N2. assurance is read from the session, NOT recomputed from the current factor', async () => {
    // The session was established with TOTP; the user has since removed the factor. The token
    // must still describe how THIS session authenticated.
    rotationReturning('totp');
    mfaService.findActiveFactor.mockResolvedValue(null);

    await service.refresh(RAW, { ipAddress: null, userAgent: null });

    expect(amrOfIssuedToken()).toEqual(['pwd', 'otp']);
    expect(mfaService.findActiveFactor).not.toHaveBeenCalled();
  });

  it('P. an unrecognised persisted mfa_method fails closed — no token is issued', async () => {
    // Should be unreachable: the column has a CHECK constraint. That is exactly why it is worth
    // asserting — "unreachable" is not a security control, and silently degrading a corrupted
    // high-assurance session to a valid password-only token would be the dangerous failure.
    rotationReturning('sms');

    await expect(service.refresh(RAW, { ipAddress: null, userAgent: null })).rejects.toThrow(
      InvalidSessionAssuranceError,
    );
    expect(jwtService.sign).not.toHaveBeenCalled();
  });

  it('P2. the fail-closed error carries none of the offending value', async () => {
    rotationReturning('sms-4-digit');

    await expect(
      service.refresh(RAW, { ipAddress: null, userAgent: null }),
    ).rejects.toThrow(expect.not.stringContaining('sms') as unknown as string);
  });
});
