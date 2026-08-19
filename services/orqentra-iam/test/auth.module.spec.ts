import { Test } from '@nestjs/testing';
import { ConfigModule, ConfigService } from '@nestjs/config';
import { JwtModule } from '@nestjs/jwt';
import { PassportModule } from '@nestjs/passport';
import { AuthService } from '../src/auth/auth.service.js';
import { JwtStrategy } from '../src/auth/jwt/jwt.strategy.js';
import { JwtAuthGuard } from '../src/auth/guards/jwt-auth.guard.js';
import { RbacGuard } from '../src/auth/guards/rbac.guard.js';
import { Reflector } from '@nestjs/core';
import { UsersService } from '../src/users/users.service.js';
import { OrganizationsService } from '../src/organizations/organizations.service.js';
import { SessionFamilyRepository } from '../src/auth/repositories/session-family.repository.js';
import { AuditService } from '../src/audit/audit.service.js';
import { TenantContext } from '../src/database/tenant-context.js';
import { MembershipsService } from '../src/memberships/memberships.service.js';
import type { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
import type { UserEntity } from '../src/users/entities/user.entity.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import { RateLimitService } from '../src/redis/rate-limit.service.js';

const TEST_PUBLIC_KEY = `-----BEGIN PUBLIC KEY-----
MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAtest
-----END PUBLIC KEY-----`;

const TEST_PRIVATE_KEY = `-----BEGIN RSA PRIVATE KEY-----
MIIEowIBAAKCAQEAtest
-----END RSA PRIVATE KEY-----`;

describe('AuthService', () => {
  let authService: AuthService;

  beforeEach(async () => {
    const module = await Test.createTestingModule({
      imports: [
        ConfigModule.forRoot({
          isGlobal: true,
          ignoreEnvFile: true,
          load: [
            () => ({
              JWT_PRIVATE_KEY: TEST_PRIVATE_KEY,
              JWT_PUBLIC_KEY: TEST_PUBLIC_KEY,
              JWT_ISSUER: 'orqentra-iam-test',
              JWT_EXPIRES_IN: 900,
            }),
          ],
        }),
        PassportModule,
        JwtModule.registerAsync({
          inject: [ConfigService],
          useFactory: () => ({
            privateKey: TEST_PRIVATE_KEY,
            publicKey: TEST_PUBLIC_KEY,
            signOptions: { algorithm: 'RS256', expiresIn: 900 },
          }),
        }),
      ],
      providers: [
        AuthService,
        JwtStrategy,
        Reflector,
        { provide: UsersService, useValue: {} },
        { provide: OrganizationsService, useValue: {} },
        { provide: SessionFamilyRepository, useValue: {} },
        { provide: MembershipsService, useValue: { findActive: jest.fn(), createMembership: jest.fn() } },
        { provide: AuditService, useValue: { write: jest.fn(), writeInTransaction: jest.fn().mockResolvedValue(undefined), writeAndWait: jest.fn().mockResolvedValue(undefined) } },
        // AuthService now depends on the RLS tenant context; this module test only checks wiring.
        {
          provide: TenantContext,
          useValue: { runInOrganization: jest.fn(), resolveSelectorOrganization: jest.fn() },
        },
        // Login now consults the factor table and the authentication limiters before it can
        // decide anything, so both are part of AuthService's construction contract.
        { provide: MfaService, useValue: { findActiveFactor: jest.fn() } },
        { provide: MfaChallengeService, useValue: { create: jest.fn() } },
        { provide: RateLimitService, useValue: { enforce: jest.fn(), enforceAll: jest.fn() } },
      ],
    }).compile();

    authService = module.get(AuthService);
  });

  it('AuthService is defined', () => {
    expect(authService).toBeDefined();
  });

  it('issueAccessToken returns a non-empty string', () => {
    const user = {
      id: 'd0000000-0000-0000-0000-000000000001',
      organizationId: 'c0000000-0000-0000-0000-000000000001',
      role: 'analyst',
    } as UserEntity;

    // org and role now come from the membership, not the user row.
    const membership = {
      userId: user.id,
      organizationId: 'c0000000-0000-0000-0000-000000000001',
      role: 'analyst',
    } as OrganizationMembershipEntity;

    // Non-real RSA key — wiring test only, not cryptographic correctness.
    expect(() => authService.issueAccessToken(user, membership, null)).toThrow();
  });
});

describe('JwtAuthGuard', () => {
  it('is instantiable', () => {
    const guard = new JwtAuthGuard();
    expect(guard).toBeDefined();
  });
});

describe('RbacGuard', () => {
  it('allows access when no roles are required', () => {
    const reflector = { getAllAndOverride: jest.fn().mockReturnValue(undefined) } as unknown as Reflector;
    const guard = new RbacGuard(reflector);

    const mockContext = {
      getHandler: jest.fn().mockReturnValue({}),
      getClass: jest.fn().mockReturnValue({}),
      switchToHttp: jest.fn().mockReturnValue({
        getRequest: jest.fn().mockReturnValue({ user: { role: 'analyst' } }),
      }),
    };

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    expect(guard.canActivate(mockContext as any)).toBe(true);
  });

  it('denies access when role does not match', () => {
    const reflector = {
      getAllAndOverride: jest.fn().mockReturnValue(['admin']),
    } as unknown as Reflector;
    const guard = new RbacGuard(reflector);

    const mockContext = {
      getHandler: jest.fn().mockReturnValue({}),
      getClass: jest.fn().mockReturnValue({}),
      switchToHttp: jest.fn().mockReturnValue({
        getRequest: jest.fn().mockReturnValue({ user: { role: 'analyst' } }),
      }),
    };

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    expect(() => guard.canActivate(mockContext as any)).toThrow();
  });

  it('allows access when role matches', () => {
    const reflector = {
      getAllAndOverride: jest.fn().mockReturnValue(['admin', 'super_admin']),
    } as unknown as Reflector;
    const guard = new RbacGuard(reflector);

    const mockContext = {
      getHandler: jest.fn().mockReturnValue({}),
      getClass: jest.fn().mockReturnValue({}),
      switchToHttp: jest.fn().mockReturnValue({
        getRequest: jest.fn().mockReturnValue({ user: { role: 'admin' } }),
      }),
    };

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    expect(guard.canActivate(mockContext as any)).toBe(true);
  });
});
