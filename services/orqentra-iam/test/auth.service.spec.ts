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
import { UserSessionsRepository } from '../src/auth/repositories/user-sessions.repository.js';
import { AuditService } from '../src/audit/audit.service.js';
import type { UserEntity } from '../src/users/entities/user.entity.js';
import type { UserSessionEntity } from '../src/auth/entities/user-session.entity.js';
import type { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';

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

const MOCK_SESSION: UserSessionEntity = {
  id: SESSION_ID,
  userId: USER_ID,
  organizationId: ORG_ID,
  refreshTokenHash: '$argon2id$v=19$m=65536,t=3,p=1$session-hash',
  issuedAt: new Date('2026-01-01T00:00:00Z'),
  expiresAt: new Date(Date.now() + 86_400_000 * 7),
  revokedAt: null,
  ipAddress: '127.0.0.1',
  userAgent: 'Jest/1.0',
};

describe('AuthService', () => {
  let service: AuthService;
  let jwtService: jest.Mocked<JwtService>;
  let configService: jest.Mocked<ConfigService>;
  let usersService: jest.Mocked<UsersService>;
  let orgsService: jest.Mocked<OrganizationsService>;
  let sessionsRepo: jest.Mocked<UserSessionsRepository>;
  let auditService: jest.Mocked<AuditService>;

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
          useValue: { assertActive: jest.fn(), findById: jest.fn() },
        },
        {
          provide: UserSessionsRepository,
          useValue: {
            create: jest.fn(),
            findActiveById: jest.fn(),
            revoke: jest.fn(),
          },
        },
        {
          provide: AuditService,
          useValue: { write: jest.fn() },
        },
      ],
    }).compile();

    service = module.get(AuthService);
    jwtService = module.get(JwtService);
    configService = module.get(ConfigService);
    usersService = module.get(UsersService);
    orgsService = module.get(OrganizationsService);
    sessionsRepo = module.get(UserSessionsRepository);
    auditService = module.get(AuditService);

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
      expect(usersService.createUser).toHaveBeenCalledWith({
        organizationId: ORG_ID,
        email: 'admin@acme.com',
        passwordHash: '$argon2id$hashed-password',
        role: 'admin',
      });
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
    const META = { ipAddress: '127.0.0.1', userAgent: 'Jest/1.0' };

    it('returns access and refresh tokens on valid credentials', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue(MOCK_USER_WITH_HASH);
      mockArgon2Verify.mockResolvedValue(true);
      mockArgon2Hash.mockResolvedValue('$argon2id$session-hash');
      sessionsRepo.create.mockResolvedValue({ ...MOCK_SESSION, id: SESSION_ID });

      const result = await service.login(
        { organizationId: ORG_ID, email: 'admin@acme.com', password: 'correct-password' },
        META,
      );

      expect(result.accessToken).toBe('signed.jwt.token');
      expect(result.refreshToken).toMatch(new RegExp(`^${SESSION_ID}\\.`));
      expect(result.expiresIn).toBe(900);
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.success', organizationId: ORG_ID }),
      );
    });

    it('throws UnauthorizedException for wrong password', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue(MOCK_USER_WITH_HASH);
      mockArgon2Verify.mockResolvedValue(false);

      await expect(
        service.login({ organizationId: ORG_ID, email: 'admin@acme.com', password: 'wrong' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.failure', changes: { reason: 'wrong_password' } }),
      );
    });

    it('throws UnauthorizedException when user does not exist', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockRejectedValue(new UnauthorizedException());

      await expect(
        service.login({ organizationId: ORG_ID, email: 'ghost@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.failure', changes: { reason: 'user_not_found' } }),
      );
    });

    it('throws UnauthorizedException for deactivated user', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue({
        ...MOCK_USER_WITH_HASH,
        deactivatedAt: new Date('2026-03-01T00:00:00Z'),
      });

      await expect(
        service.login({ organizationId: ORG_ID, email: 'admin@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.failure', changes: { reason: 'account_deactivated' } }),
      );
    });

    it('enforces org isolation — login to wrong org fails via org check', async () => {
      const OTHER_ORG = 'ffffffff-0000-0000-0000-000000000099';
      orgsService.assertActive.mockRejectedValue(new NotFoundException('org not found'));

      await expect(
        service.login({ organizationId: OTHER_ORG, email: 'admin@acme.com', password: 'any' }, META),
      ).rejects.toThrow(NotFoundException);
    });

    it('throws UnauthorizedException for SSO-only account (no password hash)', async () => {
      orgsService.assertActive.mockResolvedValue(MOCK_ORG);
      usersService.findByEmailWithCredentials.mockResolvedValue({ ...MOCK_USER, passwordHash: null });

      await expect(
        service.login({ organizationId: ORG_ID, email: 'admin@acme.com', password: 'any' }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ changes: { reason: 'sso_only_account' } }),
      );
    });
  });

  // ─── refresh ─────────────────────────────────────────────────────────────

  describe('refresh', () => {
    const META = { ipAddress: '127.0.0.1', userAgent: 'Jest/1.0' };
    const RAW_TOKEN = `${SESSION_ID}.rawsecret123`;

    it('rotates the session and returns new tokens', async () => {
      sessionsRepo.findActiveById.mockResolvedValue(MOCK_SESSION);
      mockArgon2Verify.mockResolvedValue(true);
      usersService.findById.mockResolvedValue(MOCK_USER);
      sessionsRepo.revoke.mockResolvedValue();
      mockArgon2Hash.mockResolvedValue('$argon2id$new-session-hash');
      const NEW_SESSION_ID = 'eeeeeeee-0000-0000-0000-000000000001';
      sessionsRepo.create.mockResolvedValue({ ...MOCK_SESSION, id: NEW_SESSION_ID });

      const result = await service.refresh(RAW_TOKEN, META);

      expect(result.accessToken).toBe('signed.jwt.token');
      expect(result.refreshToken).toMatch(new RegExp(`^${NEW_SESSION_ID}\\.`));
      expect(sessionsRepo.revoke).toHaveBeenCalledWith(SESSION_ID);
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.token.refreshed' }),
      );
    });

    it('throws UnauthorizedException for malformed token (no dot)', async () => {
      await expect(service.refresh('notokenformat', META)).rejects.toThrow(UnauthorizedException);
    });

    it('throws UnauthorizedException when session is not found (expired/revoked)', async () => {
      sessionsRepo.findActiveById.mockResolvedValue(null);

      await expect(service.refresh(RAW_TOKEN, META)).rejects.toThrow(UnauthorizedException);
    });

    it('throws UnauthorizedException when hash verification fails', async () => {
      sessionsRepo.findActiveById.mockResolvedValue(MOCK_SESSION);
      mockArgon2Verify.mockResolvedValue(false);

      await expect(service.refresh(RAW_TOKEN, META)).rejects.toThrow(UnauthorizedException);

      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.login.failure' }),
      );
    });
  });

  // ─── logout ──────────────────────────────────────────────────────────────

  describe('logout', () => {
    const RAW_TOKEN = `${SESSION_ID}.rawsecret123`;

    it('revokes the session and writes an audit entry', async () => {
      sessionsRepo.findActiveById.mockResolvedValue(MOCK_SESSION);
      mockArgon2Verify.mockResolvedValue(true);
      sessionsRepo.revoke.mockResolvedValue();

      await service.logout(RAW_TOKEN, ORG_ID);

      expect(sessionsRepo.revoke).toHaveBeenCalledWith(SESSION_ID);
      expect(auditService.write).toHaveBeenCalledWith(
        expect.objectContaining({ action: 'auth.logout', organizationId: ORG_ID }),
      );
    });

    it('succeeds silently when session does not exist', async () => {
      sessionsRepo.findActiveById.mockResolvedValue(null);

      await expect(service.logout(RAW_TOKEN, ORG_ID)).resolves.toBeUndefined();
      expect(sessionsRepo.revoke).not.toHaveBeenCalled();
    });

    it('silently rejects cross-org logout attempt without leaking session existence', async () => {
      sessionsRepo.findActiveById.mockResolvedValue(MOCK_SESSION);

      await expect(service.logout(RAW_TOKEN, 'different-org-id')).resolves.toBeUndefined();
      expect(sessionsRepo.revoke).not.toHaveBeenCalled();
    });

    it('succeeds silently for malformed token', async () => {
      await expect(service.logout('badtoken', ORG_ID)).resolves.toBeUndefined();
      expect(sessionsRepo.findActiveById).not.toHaveBeenCalled();
    });
  });

  // ─── issueAccessToken ─────────────────────────────────────────────────────

  describe('issueAccessToken', () => {
    it('signs a JWT with sub, org, and role claims', () => {
      service.issueAccessToken(MOCK_USER);

      expect(jwtService.sign).toHaveBeenCalledWith(
        { sub: USER_ID, org: ORG_ID, role: 'admin' },
        expect.objectContaining({ expiresIn: 900 }),
      );
    });

    // orqentra-iam is the ONLY token issuer. Downstream services (orqentra-api)
    // consume platform_role from the signed token and never re-derive it.
    it('omits platform_role entirely for an ordinary user', () => {
      service.issueAccessToken(MOCK_USER);

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload).not.toHaveProperty('platform_role');
    });

    it('emits platform_role=super_admin for a platform operator', () => {
      service.issueAccessToken({ ...MOCK_USER, platformRole: 'super_admin' });

      expect(jwtService.sign).toHaveBeenCalledWith(
        { sub: USER_ID, org: ORG_ID, role: 'admin', platform_role: 'super_admin' },
        expect.objectContaining({ expiresIn: 900 }),
      );
    });

    it('leaves existing org/sub/role claims unchanged when platform_role is added', () => {
      service.issueAccessToken({ ...MOCK_USER, platformRole: 'super_admin' });

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.sub).toBe(USER_ID);
      expect(payload.org).toBe(ORG_ID);
      expect(payload.role).toBe('admin');
    });

    it('does not treat the organization role super_admin as a platform role', () => {
      // users.role is per-organization; only users.platform_role grants platform access.
      service.issueAccessToken({ ...MOCK_USER, role: 'super_admin', platformRole: null });

      const payload = jwtService.sign.mock.calls[0][0] as Record<string, unknown>;
      expect(payload.role).toBe('super_admin');
      expect(payload).not.toHaveProperty('platform_role');
    });
  });
});
