import { UnauthorizedException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { JwtService } from '@nestjs/jwt';
import { DataSource } from 'typeorm';
import Redis from 'ioredis';
import { generateKeyPairSync } from 'crypto';
import * as argon2 from 'argon2';

import { AuthService } from '../src/auth/auth.service.js';
import { SessionFamilyRepository } from '../src/auth/repositories/session-family.repository.js';
import { TenantContext } from '../src/database/tenant-context.js';
import { AuditService } from '../src/audit/audit.service.js';
import { UsersService } from '../src/users/users.service.js';
import { OrganizationsService } from '../src/organizations/organizations.service.js';
import { OrganizationsRepository } from '../src/organizations/organizations.repository.js';
import { MembershipsService } from '../src/memberships/memberships.service.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaSecretService } from '../src/mfa/mfa-secret.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import { RecoveryCodeService } from '../src/mfa/recovery-code.service.js';
import { RateLimitService } from '../src/redis/rate-limit.service.js';
import { UserEntity } from '../src/users/entities/user.entity.js';
import { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';
import { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
import { UserSessionEntity } from '../src/auth/entities/user-session.entity.js';
import { SessionRefreshTokenEntity } from '../src/auth/entities/session-refresh-token.entity.js';
import { AuditLogEntity } from '../src/audit/audit-log.entity.js';
import { UserMfaFactorEntity } from '../src/mfa/entities/user-mfa-factor.entity.js';
import { UserMfaRecoveryCodeEntity } from '../src/mfa/entities/user-mfa-recovery-code.entity.js';
import { VaultStub } from './support/vault-stub.js';
import { assertNotManualSmokeDatabase } from './support/manual-smoke-guard.js';

/**
 * AMBIGUOUS COMPANY NAMES, proven against real PostgreSQL.
 *
 * <p>
 * Login stopped asking for a tenant UUID and started asking for a company name. Nothing in the
 * schema prevents two ACTIVE organizations from holding names that normalize to the same key —
 * there is no unique index on the name, and adding one is not authorized here — so the resolver
 * has to be the thing that refuses.
 * </p>
 *
 * <p>
 * The refusal has to be a GENERIC 401. "That name is ambiguous" would confirm to an unauthenticated
 * stranger that a company banks here, and would turn the login form into a directory. The cost is
 * that a genuinely ambiguous pair locks BOTH tenants out until an operator renames one, which is
 * why the rename path now refuses to create the collision in the first place.
 * </p>
 *
 * <p>
 * These tests use the REAL OrganizationsService and OrganizationsRepository against a real
 * database. A double would only prove that a double behaves as written; the property under test
 * lives in the SQL pre-filter and the authoritative re-check working together.
 * </p>
 */

const CONN = process.env.ORQENTRA_IAM_TEST_DB_CONNSTRING;
const ADMIN_CONN = process.env.ORQENTRA_IAM_TEST_ADMIN_CONNSTRING;
const REDIS_HOST = process.env.ORQENTRA_IAM_TEST_REDIS_HOST;
const describeIfInfra = CONN && ADMIN_CONN && REDIS_HOST ? describe : describe.skip;

const ENTITIES = [
  OrganizationEntity, UserEntity, UserSessionEntity, AuditLogEntity,
  OrganizationMembershipEntity, SessionRefreshTokenEntity,
  UserMfaFactorEntity, UserMfaRecoveryCodeEntity,
];

// Two spellings of ONE key. The second differs only in case and spacing, which is exactly what
// normalization is meant to see through - and therefore exactly what makes the pair ambiguous.
const NAME_PRIMARY = 'Ambiguity Proof Holdings';
const NAME_TWIN = '  ambiguity   PROOF   holdings  ';
const NAME_UNIQUE = 'Ambiguity Proof Solo';

const ORG_PRIMARY = '0e0e0e0e-0000-4000-8000-00000000aa11';
const ORG_TWIN = '0e0e0e0e-0000-4000-8000-00000000aa22';
const ORG_SOLO = '0e0e0e0e-0000-4000-8000-00000000aa33';
const USER_PRIMARY = '0f0f0f0f-0000-4000-8000-00000000aa11';
const USER_SOLO = '0f0f0f0f-0000-4000-8000-00000000aa33';

const PASSWORD = 'ambiguity-proof-password';
const META = { ipAddress: '198.51.100.23', userAgent: 'Ambiguity/1.0', clientIp: '198.51.100.23' };
const FAST_ARGON2 = { type: argon2.argon2id, memoryCost: 8192, timeCost: 2, parallelism: 1 } as const;

describeIfInfra('company-name login with ambiguous organizations (real PostgreSQL)', () => {
  jest.setTimeout(180_000);

  let admin: DataSource;
  let restricted: DataSource;
  let redis: Redis;
  let vault: VaultStub;
  let authService: AuthService;
  let orgsService: OrganizationsService;

  const seedOrg = async (id: string, name: string, slug: string) => {
    await admin.query(
      `INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
       SELECT $1,$2,$3,'UTC','eu-west', p.id FROM tenant_plans p WHERE p.plan_code = 'starter'
       ON CONFLICT (id) DO UPDATE SET name = EXCLUDED.name, deleted_at = NULL`,
      [id, name, slug],
    );
  };

  const seedUser = async (id: string, org: string, email: string, hash: string) => {
    await admin.query(
      `INSERT INTO users (id, organization_id, email, password_hash, role, mfa_enabled)
       VALUES ($1,$2,$3,$4,'admin',false) ON CONFLICT (id) DO NOTHING`,
      [id, org, email, hash],
    );
    await admin.query(
      `INSERT INTO organization_memberships (user_id, organization_id, role)
       VALUES ($1,$2,'admin') ON CONFLICT DO NOTHING`,
      [id, org],
    );
  };

  beforeAll(async () => {
    vault = new VaultStub();
    await vault.start();

    admin = await new DataSource({
      type: 'postgres', url: ADMIN_CONN, entities: ENTITIES, synchronize: false, logging: false,
    }).initialize();
    restricted = await new DataSource({
      type: 'postgres', url: CONN, entities: ENTITIES, synchronize: false, logging: false,
      extra: { max: 10 },
    }).initialize();

    await assertNotManualSmokeDatabase(admin);
    await assertNotManualSmokeDatabase(restricted);

    redis = new Redis({
      host: REDIS_HOST,
      port: Number(process.env.ORQENTRA_IAM_TEST_REDIS_PORT ?? 6380),
      password: process.env.ORQENTRA_IAM_TEST_REDIS_PASSWORD,
      enableOfflineQueue: false, maxRetriesPerRequest: 1,
    });

    const values: Record<string, unknown> = {
      JWT_EXPIRES_IN: 900, REFRESH_TOKEN_EXPIRES_DAYS: 7, REFRESH_IDLE_TIMEOUT_MINUTES: 720,
      MFA_CHALLENGE_TTL_SECONDS: 300, MFA_MAX_ATTEMPTS: 5,
      VAULT_MFA_KEY_NAME: 'orqentra-mfa-ambiguity-proof',
      VAULT_ADDR: vault.address, ORQENTRA_VAULT_IAM_TOKEN: 'stub',
    };
    const cfg = {
      get: (k: string, d?: unknown) => values[k] ?? d,
      getOrThrow: (k: string) => { const v = values[k]; if (v === undefined) throw new Error(k); return v; },
    } as unknown as ConfigService;

    const tenantContext = new TenantContext(restricted);
    const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
    const jwtService = new JwtService({
      privateKey: privateKey.export({ type: 'pkcs1', format: 'pem' }).toString(),
      publicKey: publicKey.export({ type: 'spki', format: 'pem' }).toString(),
      signOptions: { algorithm: 'RS256', expiresIn: 900, issuer: 'ambiguity-proof' },
    });

    // The REAL resolver, over the REAL repository. That is the point of this suite.
    orgsService = new OrganizationsService(
      new OrganizationsRepository(admin.getRepository(OrganizationEntity)),
    );

    authService = new AuthService(
      jwtService, cfg,
      new UsersService(restricted.getRepository(UserEntity)),
      orgsService,
      new SessionFamilyRepository(restricted, tenantContext),
      new MembershipsService(restricted.getRepository(OrganizationMembershipEntity)),
      new AuditService(tenantContext),
      tenantContext,
      new MfaService(tenantContext, new MfaSecretService(cfg), new RecoveryCodeService(), cfg),
      new MfaChallengeService(redis, cfg),
      new RateLimitService(redis),
    );

    const hash = await argon2.hash(PASSWORD, FAST_ARGON2);
    await seedOrg(ORG_PRIMARY, NAME_PRIMARY, 'ambiguity-proof-primary');
    await seedOrg(ORG_SOLO, NAME_UNIQUE, 'ambiguity-proof-solo');
    await seedUser(USER_PRIMARY, ORG_PRIMARY, 'ambiguity@orqentra.local', hash);
    await seedUser(USER_SOLO, ORG_SOLO, 'solo@orqentra.local', hash);
  });

  afterAll(async () => {
    const ids = [ORG_PRIMARY, ORG_TWIN, ORG_SOLO];
    await admin?.query('DELETE FROM organization_memberships WHERE organization_id = ANY($1)', [ids]);
    await admin?.query('DELETE FROM audit_log WHERE organization_id = ANY($1)', [ids]);
    await admin?.query('DELETE FROM user_sessions WHERE organization_id = ANY($1)', [ids]);
    await admin?.query('DELETE FROM users WHERE organization_id = ANY($1)', [ids]);
    await admin?.query('DELETE FROM organizations WHERE id = ANY($1)', [ids]);
    await redis?.quit();
    await restricted?.destroy();
    await admin?.destroy();
    await vault?.stop();
  });

  beforeEach(async () => {
    // The twin exists only for the tests that ask for it.
    await admin.query('DELETE FROM organizations WHERE id = $1', [ORG_TWIN]);
  });

  const addTwin = () => seedOrg(ORG_TWIN, NAME_TWIN, 'ambiguity-proof-twin');

  it('resolves a uniquely-named organization', async () => {
    const org = await orgsService.resolveActiveByCompanyName(NAME_PRIMARY);
    expect(org?.id).toBe(ORG_PRIMARY);
  });

  it('refuses to resolve once a second ACTIVE organization shares the normalized name', async () => {
    await addTwin();
    await expect(orgsService.resolveActiveByCompanyName(NAME_PRIMARY)).resolves.toBeNull();
  });

  it('refuses whichever spelling is submitted, not merely the stored one', async () => {
    await addTwin();
    for (const spelling of [NAME_PRIMARY, NAME_TWIN, 'AMBIGUITY PROOF HOLDINGS']) {
      await expect(orgsService.resolveActiveByCompanyName(spelling)).resolves.toBeNull();
    }
  });

  it('a SOFT-DELETED twin creates no ambiguity', async () => {
    // deleted_at is the difference between "two companies" and "one company and a tombstone".
    await addTwin();
    await admin.query('UPDATE organizations SET deleted_at = NOW() WHERE id = $1', [ORG_TWIN]);

    const org = await orgsService.resolveActiveByCompanyName(NAME_PRIMARY);
    expect(org?.id).toBe(ORG_PRIMARY);
  });

  it('login succeeds with correct credentials while the name is unambiguous', async () => {
    // The CONTROL for the test below. Without it, a 401 there would prove nothing: it could just
    // as easily mean the fixture password was wrong.
    const result = await authService.login(
      { companyName: NAME_PRIMARY, email: 'ambiguity@orqentra.local', password: PASSWORD },
      META,
    );
    expect('accessToken' in result || 'mfaRequired' in result).toBe(true);
  });

  it('the SAME correct credentials are refused once the name becomes ambiguous', async () => {
    await addTwin();

    await expect(
      authService.login(
        { companyName: NAME_PRIMARY, email: 'ambiguity@orqentra.local', password: PASSWORD },
        META,
      ),
    ).rejects.toThrow(UnauthorizedException);
  });

  it('the refusal is indistinguishable from a wrong password', async () => {
    await addTwin();

    const ambiguous = await authService
      .login({ companyName: NAME_PRIMARY, email: 'ambiguity@orqentra.local', password: PASSWORD }, META)
      .catch((e: UnauthorizedException) => e);
    const wrongPassword = await authService
      .login({ companyName: NAME_UNIQUE, email: 'solo@orqentra.local', password: 'not-the-password' }, META)
      .catch((e: UnauthorizedException) => e);

    // Same status, same code, same message. An attacker learns nothing about which of the two
    // situations they are in, and nothing about whether the company exists at all.
    expect((ambiguous as UnauthorizedException).getStatus())
      .toBe((wrongPassword as UnauthorizedException).getStatus());
    expect((ambiguous as UnauthorizedException).getResponse())
      .toEqual((wrongPassword as UnauthorizedException).getResponse());
  });

  it('the refusal names no organization and never says "ambiguous"', async () => {
    await addTwin();

    const err = await authService
      .login({ companyName: NAME_PRIMARY, email: 'ambiguity@orqentra.local', password: PASSWORD }, META)
      .catch((e: UnauthorizedException) => e);

    const serialized = JSON.stringify((err as UnauthorizedException).getResponse()).toLowerCase();
    expect(serialized).not.toContain(ORG_PRIMARY);
    expect(serialized).not.toContain(ORG_TWIN);
    expect(serialized).not.toContain('ambiguous');
    expect(serialized).not.toContain('holdings');
  });

  it('creates no session when the name is ambiguous', async () => {
    await addTwin();

    const before = await admin.query(
      'SELECT count(*)::int AS n FROM user_sessions WHERE organization_id = $1', [ORG_PRIMARY]);
    await authService
      .login({ companyName: NAME_PRIMARY, email: 'ambiguity@orqentra.local', password: PASSWORD }, META)
      .catch(() => undefined);
    const after = await admin.query(
      'SELECT count(*)::int AS n FROM user_sessions WHERE organization_id = $1', [ORG_PRIMARY]);

    expect(after[0].n).toBe(before[0].n);
  });

  it('login recovers as soon as the collision is resolved', async () => {
    // The lockout is not permanent state: it is a function of the data. Renaming one of the two
    // organizations restores both. This is what makes the generic 401 an acceptable trade.
    await addTwin();
    await expect(
      authService.login(
        { companyName: NAME_PRIMARY, email: 'ambiguity@orqentra.local', password: PASSWORD }, META),
    ).rejects.toThrow(UnauthorizedException);

    await admin.query('UPDATE organizations SET name = $2 WHERE id = $1',
      [ORG_TWIN, 'Ambiguity Proof Renamed']);

    const result = await authService.login(
      { companyName: NAME_PRIMARY, email: 'ambiguity@orqentra.local', password: PASSWORD }, META);
    expect('accessToken' in result || 'mfaRequired' in result).toBe(true);
  });
});
