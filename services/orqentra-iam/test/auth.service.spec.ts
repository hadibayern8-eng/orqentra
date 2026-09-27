import { ConflictException, NotFoundException, UnauthorizedException } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import { JwtService } from '@nestjs/jwt';
import { ConfigService } from '@nestjs/config';

// Mock argon2 before importing AuthService so the import resolves to the mock.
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
import type { UserEntity } from '../src/users/entities/user.entity.js';
import type { UserSessionEntity } from '../src/auth/entities/user-session.entity.js';
import type { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';
import { MembershipsService } from '../src/memberships/memberships.service.js';
import type { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import { RateLimitService } from '../src/redis/rate-limit.service.js';

const ORG_ID = 'aaaaaaaa-0000-0000-0000-000000000001';
// Login now selects the tenant by display name; the UUID stays the internal identity.
const COMPANY_NAME = 'Acme Corp';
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

// Membership is now the authority for org + role. users.organizationId / users.role remain
// populated but are no longer what the token is built from.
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

const MOCK_SESSION: UserSessionEntity = {
  id: SESSION_ID,
  userId: USER_ID,
  organizationId: ORG_ID,
  // Legacy column, retained nullable by V032 and unused by current code.
  refreshTokenHash: null,
  // Password-only session. Explicit rather than defaulted: the type deliberately forces every
  // construction site to state how the session was authenticated.
  mfaMethod: null,
  issuedAt: new Date('2026-01-01T00:00:00Z'),
  expiresAt: new Date(Date.now() + 86_400_000 * 7),
  absoluteExpiresAt: new Date(Date.now() + 86_400_000 * 7),
  lastActivityAt: new Date(),
  revokedAt: null,
  revokedReason: null,
  ipAddress: '127.0.0.1',
  userAgent: 'Jest/1.0',
};

describe('AuthService', () => {
  let service: AuthService;
  let jwtService: jest.Mocked<JwtService>;
  let configService: jest.Mocked<ConfigService>;
  let usersService: jest.Mocked<UsersService>;
  let orgsService: jest.Mocked<OrganizationsService>;
  let sessionFamily: jest.Mocked<SessionFamilyRepository>;
  let membershipsService: jest.Mocked<MembershipsService>;
  let auditService: jest.Mocked<AuditService>;
  let tenantContext: jest.Mocked<TenantContext>;

  const mockArgon2Hash = argon2.hash as jest.Mock;
  const mockArgon2Verify = argon2.verify as jest.Mock;

  beforeEach(async () => {
    const module: TestingModule = await Test.createTestingModule({
      providers: [
        AuthService,
        {
          provide: JwtService,
          useValue: { sign: jest.fn().mockReturnValue('signed.jwt.token') },
        },
        {
          provide: ConfigService,
          useValue: { get: jest.fn().mockReturnValue(900), getOrThrow: jest.fn() },
        },
        {
          provide: UsersService,
          useValue: {
            findById: jest.fn(),
            findByEmail: jest.fn(),
            findByEmailWithCredentials: jest.fn(),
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
            createFamily: jest.fn(),
            rotate: jest.fn(),
            revokeFamily: jest.fn(),
            findTokenForLogout: jest.fn(),
          },
        },
        {
          provide: MembershipsService,
          useValue: { findActive: jest.fn(), createMembership: jest.fn() },
        },
        {
          provide: AuditService,
          useValue: { write: jest.fn(), writeInTransaction: jest.fn().mockResolvedValue(undefined), writeAndWait: jest.fn().mockResolvedValue(undefined) },
        },
        {
          // The tenant context is what makes the RLS-scoped work happen on one connection. Here
          // it simply runs the callback with a stub EntityManager: these are unit tests of
          // AuthService's decisions, and the real RLS behaviour is proven separately by
          // scripts/test-iam-rls-harness.ps1 against a restricted PostgreSQL role.
          provide: TenantContext,
          useValue: {
            runInOrganization: jest.fn(
              async (_org: string, work: (m: unknown) => Promise<unknown>) => work({}),
            ),
            resolveSelectorOrganization: jest.fn(),
          },
        },
        {
          // MFA requirement is read from the FACTOR table. The default here is "no factor", so
          // every pre-existing test continues to exercise the password-only path; the MFA branch
          // is opted into explicitly by the tests that mean to.
          provide: MfaService,
          useValue: { findActiveFactor: jest.fn().mockResolvedValue(null) },
        },
        {
          provide: MfaChallengeService,
          useValue: { create: jest.fn() },
        },
        {
          // Real Redis is not in play here; what matters is that login CALLS the limiter, and
          // with which identities. The bucket arithmetic itself is Redis's job.
          provide: RateLimitService,
          useValue: { enforce: jest.fn(), enforceAll: jest.fn(), consume: jest.fn() },
        },
      ],
    }).compile();

    service = module.get(AuthService);
    jwtService = module.get(JwtService);
    configService = module.get(ConfigService);
    usersService = module.get(UsersService);
    orgsService = module.get(OrganizationsService);
    sessionFamily = module.get(SessionFamilyRepository);
    membershipsService = module.get(MembershipsService);
    auditService = module.get(AuditService);
    tenantContext = module.get(TenantContext);

    // Default: the user has a valid active membership. Tests exercising membership failure
    // override this explicitly.
    membershipsService.findActive.mockResolvedValue(MOCK_MEMBERSHIP);

    mockArgon2Hash.mockReset();
    mockArgon2Verify.mockReset();
  });

  // ─── registerOrgAdmin ────────────────────────────────────────────────────

  describe('registerOrgAdmin', () => {
    it('creates an admin user and writes an audit entry', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findAdminByOrg.mockResolvedValue(null);
      mockArgon2Hash.mockResolvedValue('$argon2id$hashed-password');
      usersService.createUser.mockResolvedValue(MOCK_USER);

      const result = await service.registerOrgAdmin({
        organizationId: ORG_ID,
        email: 'admin@acme.com',
        password: 'strongpassword123',
      });

      expect(result).toEqual({ userId: USER_ID, email: 'admin@acme.com' });
      // Second argument is the transaction's EntityManager: users and organization_memberships
      // are both under RLS, so registration now runs inside one tenant-scoped transaction.
      expect(usersService.createUser).toHaveBeenCalledWith(
        {
          organizationId: ORG_ID,
          email: 'admin@acme.com',
          passwordHash: '$argon2id$hashed-password',
          role: 'admin',
        },
        expect.anything(),
      );
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.register.org_admin', organizationId: ORG_ID }),
      );
    });

    it('throws ConflictException when org already has an admin and writes audit entry', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findAdminByOrg.mockResolvedValue(MOCK_USER);

      await expect(
        service.registerOrgAdmin({ organizationId: ORG_ID, email: 'other@acme.com', password: 'strongpassword123' }),
      ).rejects.toThrow(ConflictException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({
          action: 'auth.register.failure',
          organizationId: ORG_ID,
          changes: { reason: 'admin_already_exists' },
        }),
      );
    });

    it('propagates NotFoundException when org does not exist and writes audit entry', async () => {
      orgsService.assertActive.mockRejectedValue(new NotFoundException('org not found'));

      await expect(
        service.registerOrgAdmin({ organizationId: ORG_ID, email: 'admin@acme.com', password: 'strongpassword123' }),
      ).rejects.toThrow(NotFoundException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({
          action: 'auth.register.failure',
          organizationId: ORG_ID,
          changes: { reason: 'org_not_found_or_suspended' },
        }),
      );
    });
  });

  // ─── login ───────────────────────────────────────────────────────────────

  describe('login', () => {
    // clientIp is the rate-limit identity and is separate from ipAddress on purpose: one is
    // descriptive, the other decides whose bucket an attempt is charged to.
    const META = { ipAddress: '127.0.0.1', userAgent: 'Jest/1.0', clientIp: '127.0.0.1' };

    it('returns access and refresh tokens on valid credentials', async () => {
      orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue(MOCK_USER_WITH_HASH);
      mockArgon2Verify.mockResolvedValue(true);
      mockArgon2Hash.mockResolvedValue('$argon2id$session-hash');
      sessionFamily.createFamily.mockResolvedValue(SESSION_ID);

      const result = await service.login(
        { companyName: COMPANY_NAME, email: 'admin@acme.com', password: 'correct-password' },
        META,
      );

      // The union must be narrowed before any token field is readable — which is the property
      // the discriminated result exists to give the compiler.
      if (result.outcome !== 'authenticated') throw new Error('expected an authenticated login');

      expect(result.accessToken).toBe('signed.jwt.token');
      // Format is {selector}.{secret}. The selector is its own random value, NOT the session
      // id as in the pre-V032 model, so the token no longer discloses the session identifier.
      const [selector, secret] = result.refreshToken.split('.');
      expect(selector).toMatch(/^[0-9a-f-]{36}$/);
      expect(selector).not.toBe(SESSION_ID);
      expect(secret).toHaveLength(64); // 32 CSPRNG bytes, hex-encoded
      expect(result.expiresIn).toBe(900);
      // Mandatory and in-transaction since the fail-closed audit policy.
      expect(auditService.writeInTransaction).toHaveBeenCalledWith(
        expect.anything(),
        expect.objectContaining({ action: 'auth.login.success', organizationId: ORG_ID }),
      );
    });

    it('throws UnauthorizedException for wrong password', async () => {
      orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue(MOCK_USER_WITH_HASH);
      mockArgon2Verify.mockResolvedValue(false);

      await expect(
        service.login({ companyName: COMPANY_NAME, email: 'admin@acme.com', password: 'wrong' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.failure', changes: { reason: 'wrong_password' } }),
      );
    });

    it('throws UnauthorizedException when user does not exist', async () => {
      orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockRejectedValue(new UnauthorizedException());

      await expect(
        service.login({ companyName: COMPANY_NAME, email: 'ghost@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.failure', changes: { reason: 'user_not_found' } }),
      );
    });

    it('throws UnauthorizedException for deactivated user', async () => {
      orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue({
        ...MOCK_USER_WITH_HASH,
        deactivatedAt: new Date('2026-03-01T00:00:00Z'),
      });

      await expect(
        service.login({ companyName: COMPANY_NAME, email: 'admin@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.failure', changes: { reason: 'account_deactivated' } }),
      );
    });

    /**
     * REWRITTEN for company-name login. This used to assert that an unknown organization produced
     * a NotFoundException — which was the enumeration defect, not the desired behaviour: a 404
     * distinguishable from the credential 401 lets a caller ask "is this company a tenant?" and
     * read the answer off the status code. With a guessable company name that is a customer
     * directory, so an unresolvable company now fails exactly like a wrong password.
     */
    it('a company that does not resolve fails as generic invalid credentials', async () => {
      orgsService.resolveActiveByCompanyName.mockResolvedValue(null);

      await expect(
        service.login({ companyName: 'No Such Company', email: 'admin@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);
    });

    it('an ambiguous company name is refused, never resolved to a first match', async () => {
      // The resolver returns null for 2+ matches; login must not distinguish that from anything else.
      orgsService.resolveActiveByCompanyName.mockResolvedValue(null);

      await expect(
        service.login({ companyName: COMPANY_NAME, email: 'admin@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);
      expect(usersService.findByEmailWithCredentials).not.toHaveBeenCalled();
      expect(jwtService.sign).not.toHaveBeenCalled();
    });

    it('throws UnauthorizedException for SSO-only account (no password hash)', async () => {
      orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue({ ...MOCK_USER, passwordHash: null });

      await expect(
        service.login({ companyName: COMPANY_NAME, email: 'admin@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ changes: { reason: 'sso_only_account' } }),
      );
    });
  });

  // ─── refresh ─────────────────────────────────────────────────────────────

  // ─── refresh / logout (wiring only) ──────────────────────────────────────
  //
  // Replay detection, concurrency, expiry and family revocation are NOT unit-tested here.
  // They are properties of a real transaction with real row locks, and a mocked repository
  // would only assert that the mock was called. They are proven against real PostgreSQL in
  // test/session-family.integration.spec.ts.

  describe('refresh', () => {
    // clientIp is the rate-limit identity and is separate from ipAddress on purpose: one is
    // descriptive, the other decides whose bucket an attempt is charged to.
    const META = { ipAddress: '127.0.0.1', userAgent: 'Jest/1.0', clientIp: '127.0.0.1' };
    const RAW = 'sel-1.secret-value';

    it('issues a new access token and a rotated refresh token on success', async () => {
      sessionFamily.rotate.mockImplementation(async (input: any) => {
        // Exercise the injected authorize callback the way the real transaction does.
        await input.authorize({
          sessionId: SESSION_ID,
          userId: USER_ID,
          organizationId: ORG_ID,
          absoluteExpiresAt: new Date(Date.now() + 86_400_000),
          mfaMethod: null,
          lastActivityAt: new Date(),
          revokedAt: null,
        });
        return {
          ok: true,
          family: { sessionId: SESSION_ID, userId: USER_ID, organizationId: ORG_ID,
                    absoluteExpiresAt: new Date(), lastActivityAt: new Date(), revokedAt: null,
                    // Password-only session: refresh must not invent MFA assurance for it.
                    mfaMethod: null },
        };
      });
      usersService.findById.mockResolvedValue(MOCK_USER);
      mockArgon2Hash.mockResolvedValue('$argon2id$next-hash');

      const result = await service.refresh(RAW, META);

      expect(result.accessToken).toBe('signed.jwt.token');
      // Rotated: the returned refresh token is not the one presented.
      expect(result.refreshToken).not.toBe(RAW);
      expect(result.refreshToken).toContain('.');
    });

    it('rejects a malformed token without touching the database', async () => {
      await expect(service.refresh('nodot', META)).rejects.toThrow(UnauthorizedException);
      expect(sessionFamily.rotate).not.toHaveBeenCalled();
    });

    it('writes a replay_detected audit event when rotation reports a replay', async () => {
      mockArgon2Hash.mockResolvedValue('$argon2id$next-hash');
      sessionFamily.rotate.mockResolvedValue({
        ok: false, failure: 'token_replayed', sessionId: SESSION_ID, organizationId: ORG_ID,
      } as any);

      await expect(service.refresh(RAW, META)).rejects.toThrow(UnauthorizedException);
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.token.replay_detected' }),
      );
    });

    it('writes refresh_denied - not replay - for ordinary failures', async () => {
      mockArgon2Hash.mockResolvedValue('$argon2id$next-hash');
      sessionFamily.rotate.mockResolvedValue({
        ok: false, failure: 'idle_expired', sessionId: SESSION_ID, organizationId: ORG_ID,
      } as any);

      await expect(service.refresh(RAW, META)).rejects.toThrow(UnauthorizedException);
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.token.refresh_denied' }),
      );
    });
  });

  describe('logout', () => {
    const RAW = 'sel-1.secret-value';

    beforeEach(() => {
      // Logout starts from a bare selector too, so it goes through the same bootstrap resolver
      // as refresh: no organization, no RLS context, nothing found.
      tenantContext.resolveSelectorOrganization.mockResolvedValue(ORG_ID);
    });

    it('revokes the whole family, not just the presented token', async () => {
      sessionFamily.findTokenForLogout.mockResolvedValue({
        selector: 'sel-1', sessionId: SESSION_ID, organizationId: ORG_ID,
        tokenHash: '$argon2id$hash', consumedAt: null, revokedAt: null,
      });
      mockArgon2Verify.mockResolvedValue(true);

      await service.logout(RAW, ORG_ID);

      expect(sessionFamily.revokeFamily).toHaveBeenCalledWith(
        SESSION_ID,
        'logout',
        expect.anything(),
      );
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.logout' }),
      );
    });

    it('silently rejects a cross-org logout without leaking session existence', async () => {
      sessionFamily.findTokenForLogout.mockResolvedValue({
        selector: 'sel-1', sessionId: SESSION_ID, organizationId: ORG_ID,
        tokenHash: '$argon2id$hash', consumedAt: null, revokedAt: null,
      });

      await expect(service.logout(RAW, 'different-org-id')).resolves.toBeUndefined();
      expect(sessionFamily.revokeFamily).not.toHaveBeenCalled();
    });

    it('succeeds silently for an unknown token', async () => {
      sessionFamily.findTokenForLogout.mockResolvedValue(null);
      await expect(service.logout(RAW, ORG_ID)).resolves.toBeUndefined();
      expect(sessionFamily.revokeFamily).not.toHaveBeenCalled();
    });

    it('succeeds silently for a malformed token', async () => {
      await expect(service.logout('badtoken', ORG_ID)).resolves.toBeUndefined();
      expect(sessionFamily.findTokenForLogout).not.toHaveBeenCalled();
    });
  });
  describe('issueAccessToken', () => {
    it('signs a JWT with sub, org, and role claims', () => {
      service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

      // objectContaining, not an exact match: jti is a fresh UUID on every issuance.
      expect(jwtService.sign).toHaveBeenCalledWith(
        expect.objectContaining({ sub: USER_ID, org: ORG_ID, role: 'admin' }),
        expect.objectContaining({ expiresIn: 900 }),
      );
      const claims = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(typeof claims.jti).toBe('string');
    });

    // ── Audience and principal class ────────────────────────────────────────
    //
    // These two claims are what stop an orqentra-ingest service token authenticating at a human
    // resource server. orqentra-api's fallback authorization policy admits ANY authenticated
    // principal, so "it would fail a role check later" was never true: without an audience the
    // token reaches every endpoint that carries no explicit authorization attribute.
    describe('audience and token_use', () => {
      const audienceOf = (): unknown => {
        const options = jwtService.sign.mock.calls[0][1] as Record<string, unknown>;
        return options.audience;
      };

      it('addresses the token to BOTH human resource servers, in order', () => {
        service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

        // Ordered exact comparison, not arrayContaining: a widened audience must fail here.
        expect(audienceOf()).toEqual(['orqentra-api', 'orqentra-iam']);
      });

      it('names each audience exactly once', () => {
        service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

        const aud = audienceOf() as string[];
        expect(new Set(aud).size).toBe(aud.length);
      });

      it('uses case-sensitive service identities', () => {
        service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

        // A validator comparing exact strings rejects any other spelling, so a capitalised
        // variant here would silently break every resource server.
        const aud = audienceOf() as string[];
        for (const value of aud) expect(value).toBe(value.toLowerCase());
        expect(aud).not.toContain('Orqentra-Api');
      });

      it('carries the audience in the SIGN OPTIONS, never as a payload claim', () => {
        service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

        // jsonwebtoken refuses a payload that sets aud when options.audience is also given, and
        // putting it in signOptions on the shared JwtModule would leak the human audience onto
        // the service-principal path. Per-call options are the only correct place.
        const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
        expect(payload).not.toHaveProperty('aud');
      });

      it('marks the principal class as the exact lowercase literal "user"', () => {
        service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

        const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
        expect(payload.token_use).toBe('user');
      });

      it('carries no service scope', () => {
        service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

        // Human authority is `role` plus each resource server's policy handlers. A scope claim
        // here would create a second authorization vocabulary for the same principal.
        const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
        expect(payload).not.toHaveProperty('scope');
      });

      // The three human issuance paths all funnel through issueAccessToken, so proving the
      // contract for a login-sourced and a session-sourced token covers login, MFA verify and
      // refresh without asserting the same thing three times against three mocks.
      it.each([['login'], ['session']] as const)(
        'applies the identical contract on the %s issuance path',
        (source) => {
          service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null, source);

          const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
          expect(audienceOf()).toEqual(['orqentra-api', 'orqentra-iam']);
          expect(payload.token_use).toBe('user');
        },
      );
    });

    // orqentra-iam is the ONLY token issuer. Downstream services (orqentra-api)
    // consume platform_role from the signed token and never re-derive it.
    it('omits platform_role entirely for an ordinary user', () => {
      service.issueAccessToken(MOCK_USER, MOCK_MEMBERSHIP, null);

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload).not.toHaveProperty('platform_role');
    });

    it('emits platform_role=super_admin for a platform operator', () => {
      service.issueAccessToken({ ...MOCK_USER, platformRole: 'super_admin' }, MOCK_MEMBERSHIP, null);

      expect(jwtService.sign).toHaveBeenCalledWith(
        expect.objectContaining({
          sub: USER_ID, org: ORG_ID, role: 'admin', platform_role: 'super_admin',
        }),
        expect.objectContaining({ expiresIn: 900 }),
      );
    });

    it('leaves existing org/sub/role claims unchanged when platform_role is added', () => {
      service.issueAccessToken({ ...MOCK_USER, platformRole: 'super_admin' }, MOCK_MEMBERSHIP, null);

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.sub).toBe(USER_ID);
      expect(payload.org).toBe(ORG_ID);
      expect(payload.role).toBe('admin');
    });

    it('sources org and role from the membership, not the legacy user columns', () => {
      // The user row claims a DIFFERENT organization and role. If either legacy column
      // leaked into the token this assertion fails.
      service.issueAccessToken(
        { ...MOCK_USER, organizationId: 'ffffffff-0000-0000-0000-00000000dead', role: 'employee' },
        { ...MOCK_MEMBERSHIP, organizationId: ORG_ID, role: 'manager' },
        null,
      );

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.org).toBe(ORG_ID);
      expect(payload.role).toBe('manager');
      expect(payload.org).not.toBe('ffffffff-0000-0000-0000-00000000dead');
      expect(payload.role).not.toBe('employee');
    });

    it('does not treat the organization role super_admin as a platform role', () => {
      // The ORGANIZATION role is now carried by the membership; only users.platform_role
      // grants platform access. An org-level super_admin must not become a platform operator.
      service.issueAccessToken(
        { ...MOCK_USER, role: 'super_admin', platformRole: null },
        { ...MOCK_MEMBERSHIP, role: 'super_admin' },
        null,
      );

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.role).toBe('super_admin');
      expect(payload).not.toHaveProperty('platform_role');
    });
  });

  // ─── Membership authority (IAM Batch A) ───────────────────────────────────

  describe('membership authority', () => {
    // clientIp is the rate-limit identity and is separate from ipAddress on purpose: one is
    // descriptive, the other decides whose bucket an attempt is charged to.
    const META = { ipAddress: '127.0.0.1', userAgent: 'Jest/1.0', clientIp: '127.0.0.1' };
    const LOGIN = { companyName: COMPANY_NAME, email: 'admin@acme.com', password: 'correct-password' };

    const primeValidPassword = () => {
      orgsService.resolveActiveByCompanyName.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue(MOCK_USER_WITH_HASH);
      mockArgon2Verify.mockResolvedValue(true);
      mockArgon2Hash.mockResolvedValue('$argon2id$session-hash');
      sessionFamily.createFamily.mockResolvedValue(SESSION_ID);
    };

    it('logs in when an active membership exists for the selected organization', async () => {
      primeValidPassword();
      membershipsService.findActive.mockResolvedValue(MOCK_MEMBERSHIP);

      await expect(service.login(LOGIN, META)).resolves.toMatchObject({
        accessToken: 'signed.jwt.token',
      });
      expect(membershipsService.findActive).toHaveBeenCalledWith(USER_ID, ORG_ID, expect.anything());
    });

    // The core of this batch: a correct password is NOT sufficient. The organization on the
    // request is a selector, and only a membership row turns it into authority.
    it('denies login when the selected organization has no membership', async () => {
      primeValidPassword();
      membershipsService.findActive.mockResolvedValue(null);

      await expect(service.login(LOGIN, META)).rejects.toThrow(UnauthorizedException);
      expect(sessionFamily.createFamily).not.toHaveBeenCalled();
      expect(jwtService.sign).not.toHaveBeenCalled();
    });

    it('treats legacy users.organization_id alone as insufficient', async () => {
      // The user row still points at ORG_ID, exactly as before this batch. Without a
      // membership that must no longer authenticate.
      primeValidPassword();
      usersService.findByEmailWithCredentials.mockResolvedValue({
        ...MOCK_USER_WITH_HASH,
        organizationId: ORG_ID,
        role: 'admin',
      });
      membershipsService.findActive.mockResolvedValue(null);

      await expect(service.login(LOGIN, META)).rejects.toThrow(UnauthorizedException);
    });

    it('issues the membership role when it differs from the legacy users.role', async () => {
      primeValidPassword();
      usersService.findByEmailWithCredentials.mockResolvedValue({
        ...MOCK_USER_WITH_HASH,
        role: 'employee', // stale legacy value
      });
      membershipsService.findActive.mockResolvedValue({ ...MOCK_MEMBERSHIP, role: 'manager' });

      await service.login(LOGIN, META);

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.role).toBe('manager');
    });

    it('cannot obtain another organization\'s claims by naming it at login', async () => {
      const OTHER_ORG: OrganizationEntity = { ...MOCK_ORG, id: 'aaaaaaaa-0000-0000-0000-0000000000ff', name: 'Other Corp' };
      primeValidPassword();
      // The named company resolves — but the user holds no membership in it.
      orgsService.resolveActiveByCompanyName.mockResolvedValue(OTHER_ORG);
      membershipsService.findActive.mockResolvedValue(null);

      await expect(
        service.login({ ...LOGIN, companyName: 'Other Corp' }, META),
      ).rejects.toThrow(UnauthorizedException);
      expect(jwtService.sign).not.toHaveBeenCalled();
      // Membership was checked against the RESOLVED organization, not the one the user belongs to.
      expect(membershipsService.findActive).toHaveBeenCalledWith(USER_ID, OTHER_ORG.id, expect.anything());
    });

    it('creates the membership during org-admin registration', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findAdminByOrg.mockResolvedValue(null);
      mockArgon2Hash.mockResolvedValue('$argon2id$password-hash');
      usersService.createUser.mockResolvedValue(MOCK_USER);
      membershipsService.createMembership.mockResolvedValue(MOCK_MEMBERSHIP);

      await service.registerOrgAdmin({
        organizationId: ORG_ID,
        email: 'admin@acme.com',
        password: 'a-strong-password',
      });

      // Without this the newly registered admin could never log in.
      expect(membershipsService.createMembership).toHaveBeenCalledWith(USER_ID, ORG_ID, 'admin', expect.anything());
    });
  });

  // ─── Refresh re-checks current authority (IAM Batch A) ────────────────────

});