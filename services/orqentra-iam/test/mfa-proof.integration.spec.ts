import { HttpException, ServiceUnavailableException, UnauthorizedException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { JwtService } from '@nestjs/jwt';
import { DataSource } from 'typeorm';
import Redis from 'ioredis';
import { generateKeyPairSync } from 'crypto';
import * as argon2 from 'argon2';

import { AuthService } from '../src/auth/auth.service.js';
import { MfaAuthService } from '../src/auth/mfa-auth.service.js';
import { SessionFamilyRepository } from '../src/auth/repositories/session-family.repository.js';
import { TenantContext } from '../src/database/tenant-context.js';
import { AuditService } from '../src/audit/audit.service.js';
import { UsersService } from '../src/users/users.service.js';
import { OrganizationsService } from '../src/organizations/organizations.service.js';
import { normalizeCompanyName } from '../src/common/company-name.js';
import { MembershipsService } from '../src/memberships/memberships.service.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaSecretService } from '../src/mfa/mfa-secret.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import { RecoveryCodeService } from '../src/mfa/recovery-code.service.js';
import { RateLimits, RateLimitService } from '../src/redis/rate-limit.service.js';
import { InvalidSessionAssuranceError } from '../src/mfa/mfa-assurance.js';
import { base32Decode, totp, totpCounterFor, TOTP_STEP_SECONDS } from '../src/mfa/totp.js';
import { UserEntity } from '../src/users/entities/user.entity.js';
import { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';
import { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
import { UserSessionEntity } from '../src/auth/entities/user-session.entity.js';
import { SessionRefreshTokenEntity } from '../src/auth/entities/session-refresh-token.entity.js';
import { AuditLogEntity } from '../src/audit/audit-log.entity.js';
import { UserMfaFactorEntity } from '../src/mfa/entities/user-mfa-factor.entity.js';
import { UserMfaRecoveryCodeEntity } from '../src/mfa/entities/user-mfa-recovery-code.entity.js';
import { VaultStub } from './support/vault-stub.js';
import type { JwtPayload } from '../src/auth/jwt/jwt-payload.interface.js';
import { TokenUse } from '../src/auth/jwt/jwt-payload.interface.js';
import { assertNotManualSmokeDatabase } from './support/manual-smoke-guard.js';

/**
 * STAGE B ADVERSARIAL PROOFS — real PostgreSQL, real Redis, stubbed Vault.
 *
 * <p>
 * Everything here is a property of concurrency, row locks, atomic Redis scripts and transaction
 * boundaries. A mocked repository can assert only that a mock was called; it cannot demonstrate
 * that two simultaneous requests produce exactly one session. These therefore run against a
 * DISPOSABLE database provisioned by scripts/test-mfa-proof-harness.ps1, using the RESTRICTED
 * runtime role so row-level security genuinely applies, plus an isolated Redis logical database.
 * </p>
 *
 * <p>
 * Without that infrastructure the suite SKIPS rather than passing silently.
 * </p>
 */

const CONN = process.env.ORQENTRA_IAM_TEST_DB_CONNSTRING;
const ADMIN_CONN = process.env.ORQENTRA_IAM_TEST_ADMIN_CONNSTRING;
const REDIS_HOST = process.env.ORQENTRA_IAM_TEST_REDIS_HOST;
const REDIS_PORT = process.env.ORQENTRA_IAM_TEST_REDIS_PORT;
const REDIS_DB = process.env.ORQENTRA_IAM_TEST_REDIS_DB;
const REDIS_PASSWORD = process.env.ORQENTRA_IAM_TEST_REDIS_PASSWORD;

const describeIfInfra = CONN && ADMIN_CONN && REDIS_HOST ? describe : describe.skip;

/** The seeded organization's name - the key login resolves a tenant by. */
const COMPANY = 'Proof Org';
const ORG = '0c0c0c0c-0000-4000-8000-00000000fa11';
const ORG_B = '0c0c0c0c-0000-4000-8000-00000000fb22';
const USER = '0d0d0d0d-0000-4000-8000-00000000fa11';
const PASSWORD = 'proof-password-value';

const ENTITIES = [
  OrganizationEntity,
  UserEntity,
  UserSessionEntity,
  AuditLogEntity,
  OrganizationMembershipEntity,
  SessionRefreshTokenEntity,
  UserMfaFactorEntity,
  UserMfaRecoveryCodeEntity,
];

/** Fast Argon2. These prove session and factor LOGIC, not password-hardening cost. */
const FAST_ARGON2 = { type: argon2.argon2id, memoryCost: 8192, timeCost: 2, parallelism: 1 } as const;

describeIfInfra('Stage B MFA adversarial proofs (real PostgreSQL + Redis)', () => {
  jest.setTimeout(180_000);

  let admin: DataSource;
  let restricted: DataSource;
  let redis: Redis;
  let vault: VaultStub;

  let tenantContext: TenantContext;
  let mfa: MfaService;
  let mfaAuth: MfaAuthService;
  let authService: AuthService;
  let challenges: MfaChallengeService;
  let rateLimits: RateLimitService;
  let recoveryCodes: RecoveryCodeService;
  let jwtService: JwtService;
  let audit: { write: jest.Mock; writeInTransaction: jest.Mock; writeAndWait: jest.Mock };

  const META = { ipAddress: '198.51.100.7', userAgent: 'Proof/1.0', clientIp: '198.51.100.7' };
  // A VALID authenticated caller, so it carries token_use exactly as a real minted token does.
  const ACTOR: JwtPayload = { sub: USER, org: ORG, role: 'admin', token_use: TokenUse.User };

  /** Config the real services read. */
  const config = (overrides: Record<string, unknown> = {}): ConfigService => {
    const values: Record<string, unknown> = {
      JWT_EXPIRES_IN: 900,
      REFRESH_TOKEN_EXPIRES_DAYS: 7,
      REFRESH_IDLE_TIMEOUT_MINUTES: 720,
      MFA_CHALLENGE_TTL_SECONDS: 300,
      MFA_MAX_ATTEMPTS: 5,
      VAULT_MFA_KEY_NAME: 'orqentra-mfa-proof',
      ...overrides,
    };
    return {
      get: (key: string, fallback?: unknown) => values[key] ?? fallback,
      getOrThrow: (key: string) => {
        const v = values[key];
        if (v === undefined) throw new Error(`missing ${key}`);
        return v;
      },
    } as unknown as ConfigService;
  };

  let vaultConfigValues: Record<string, unknown>;

  beforeAll(async () => {
    vault = new VaultStub();
    await vault.start();

    admin = await new DataSource({
      type: 'postgres',
      url: ADMIN_CONN,
      entities: ENTITIES,
      synchronize: false,
      logging: false,
    }).initialize();

    restricted = await new DataSource({
      type: 'postgres',
      url: CONN,
      entities: ENTITIES,
      synchronize: false,
      logging: false,
      // Several proofs run two requests at once and each needs its own connection to hold its
      // own transaction; a single-connection pool would serialise them and quietly turn every
      // concurrency proof into a sequential one.
      extra: { max: 12 },
    }).initialize();

    redis = new Redis({
      host: REDIS_HOST,
      port: Number(REDIS_PORT ?? 6379),
      password: REDIS_PASSWORD,
      db: Number(REDIS_DB ?? 15),
      enableOfflineQueue: false,
      maxRetriesPerRequest: 1,
    });

    // Fixtures through the ADMIN connection: the restricted role deliberately cannot create
    // organizations, and a fixture should be built with unrestricted eyes.
    await admin.query(
      `INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
       SELECT $1,'Proof Org','proof-org','UTC','eu-west', p.id FROM tenant_plans p
        WHERE p.plan_code = 'starter'
       ON CONFLICT (id) DO NOTHING`,
      [ORG],
    );
    await admin.query(
      `INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
       SELECT $1,'Proof Org B','proof-org-b','UTC','us-east', p.id FROM tenant_plans p
        WHERE p.plan_code = 'starter'
       ON CONFLICT (id) DO NOTHING`,
      [ORG_B],
    );

    const passwordHash = await argon2.hash(PASSWORD, FAST_ARGON2);
    await admin.query(
      `INSERT INTO users (id, organization_id, email, password_hash, role, mfa_enabled)
       VALUES ($1,$2,'proof@orqentra.local',$3,'admin',false)
       ON CONFLICT (id) DO NOTHING`,
      [USER, ORG, passwordHash],
    );
    await admin.query(
      `INSERT INTO organization_memberships (user_id, organization_id, role)
       VALUES ($1,$2,'admin') ON CONFLICT DO NOTHING`,
      [USER, ORG],
    );

    vaultConfigValues = {
      VAULT_ADDR: vault.address,
      ORQENTRA_VAULT_IAM_TOKEN: 'proof-stub-token',
    };

    const cfg = config(vaultConfigValues);

    tenantContext = new TenantContext(restricted);
    // writeInTransaction is now MANDATORY on the success paths — the fail-closed audit policy
    // means a missing implementation here would throw and roll back every authentication.
    audit = {
      write: jest.fn(),
      writeInTransaction: jest.fn().mockResolvedValue(undefined),
      writeAndWait: jest.fn().mockResolvedValue(undefined),
    };

    const secrets = new MfaSecretService(cfg);
    recoveryCodes = new RecoveryCodeService();
    mfa = new MfaService(tenantContext, secrets, recoveryCodes, cfg);
    challenges = new MfaChallengeService(redis, cfg);
    rateLimits = new RateLimitService(redis);

    const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
    jwtService = new JwtService({
      privateKey: privateKey.export({ type: 'pkcs1', format: 'pem' }).toString(),
      publicKey: publicKey.export({ type: 'spki', format: 'pem' }).toString(),
      signOptions: { algorithm: 'RS256', expiresIn: 900, issuer: 'orqentra-iam-proof' },
    });

    const users = new UsersService(restricted.getRepository(UserEntity));
    const memberships = new MembershipsService(
      restricted.getRepository(OrganizationMembershipEntity),
    );
    const orgs = {
      assertActive: async (id: string) =>
        (await admin.getRepository(OrganizationEntity).findOneByOrFail({ id })) as OrganizationEntity,
      resolveActiveByCompanyName: async (companyName: string) => {
        const normalized = normalizeCompanyName(companyName);
        const rows = await admin.getRepository(OrganizationEntity).find();
        const exact = rows.filter(
          (o) => o.deletedAt === null && normalizeCompanyName(o.name) === normalized,
        );
        return exact.length === 1 ? exact[0] : null;
      },
      findById: async (id: string) =>
        (await admin.getRepository(OrganizationEntity).findOneByOrFail({ id })) as OrganizationEntity,
    } as unknown as OrganizationsService;

    const sessionFamily = new SessionFamilyRepository(restricted, tenantContext);

    authService = new AuthService(
      jwtService,
      cfg,
      users,
      orgs,
      sessionFamily,
      memberships,
      audit as unknown as AuditService,
      tenantContext,
      mfa,
      challenges,
      rateLimits,
    );


    // Structural refusal: these suites reset MFA state and overwrite fixture passwords, which
    // would destroy an operator's hand-driven browser session. Asks PostgreSQL what it is
    // actually attached to rather than trusting the connection string.
    await assertNotManualSmokeDatabase(admin);
    await assertNotManualSmokeDatabase(restricted);

    mfaAuth = new MfaAuthService(
      authService,
      mfa,
      challenges,
      rateLimits,
      users,
      memberships,
      orgs,
      audit as unknown as AuditService,
      tenantContext,
    );
  });

  afterAll(async () => {
    await redis?.quit().catch(() => undefined);
    await restricted?.destroy().catch(() => undefined);
    await admin?.destroy().catch(() => undefined);
    await vault?.stop();
  });

  // ── helpers ────────────────────────────────────────────────────────────────────────────────

  /** Wipes MFA and session state between proofs, leaving org/user/membership in place. */
  const resetState = async (): Promise<void> => {
    await admin.query(`DELETE FROM session_refresh_tokens`);
    await admin.query(`DELETE FROM user_sessions`);
    await admin.query(`DELETE FROM user_mfa_recovery_codes`);
    await admin.query(`DELETE FROM user_mfa_factors`);
    await admin.query(`UPDATE users SET mfa_enabled = false WHERE id = $1`, [USER]);
    await redis.flushdb();
    audit.write.mockClear();
    vault.reset();
  };

  beforeEach(resetState);

  /** Enrolls and activates a TOTP factor, returning its seed. */
  const enrollActiveTotp = async (): Promise<Buffer> => {
    const provisioning = await mfa.beginEnrollment({
      userId: USER,
      organizationId: ORG,
      accountName: 'proof@orqentra.local',
      organizationName: 'Proof Org',
    });
    const seed = base32Decode(provisioning.manualKey);

    const confirmed = await mfa.confirmEnrollment({
      userId: USER,
      organizationId: ORG,
      enrollmentId: provisioning.enrollmentId,
      code: totp(seed),
    });
    expect(confirmed.ok).toBe(true);
    return seed;
  };

  const issueChallenge = async (): Promise<string> =>
    (await challenges.create(USER, ORG)).rawToken;

  const factorRow = async (): Promise<{ id: string; status: string; last_used_counter: string | null }> => {
    const [row] = await admin.query(
      `SELECT id, status, last_used_counter FROM user_mfa_factors
        WHERE user_id = $1 AND status = 'active'`,
      [USER],
    );
    return row;
  };

  const sessionCount = async (): Promise<number> => {
    const [{ count }] = await admin.query(`SELECT count(*)::int AS count FROM user_sessions`);
    return count;
  };

  const refreshTokenCount = async (): Promise<number> => {
    const [{ count }] = await admin.query(
      `SELECT count(*)::int AS count FROM session_refresh_tokens`,
    );
    return count;
  };

  const usedRecoveryCount = async (): Promise<number> => {
    const [{ count }] = await admin.query(
      `SELECT count(*)::int AS count FROM user_mfa_recovery_codes
        WHERE user_id = $1 AND used_at IS NOT NULL AND code_hash <> 'invalidated'`,
      [USER],
    );
    return count;
  };

  const decode = (token: string): JwtPayload => jwtService.decode(token) as JwtPayload;

  const settle = async <T>(work: Array<Promise<T>>): Promise<PromiseSettledResult<T>[]> =>
    Promise.allSettled(work);

  /**
   * How many of a batch of concurrent attempts succeeded.
   *
   * Deliberately reduces to a COUNT before asserting. Asserting on the settled results directly
   * makes Jest print the whole array on failure — which, for these proofs, means dumping signed
   * access tokens and raw refresh tokens into the test log. They are ephemeral and belong to a
   * disposable database, but authentication material should not be routinely echoed regardless,
   * and a count is the thing under test anyway.
   */
  const fulfilledCount = (results: PromiseSettledResult<unknown>[]): number =>
    results.filter((r) => r.status === 'fulfilled').length;

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §19 PROOF A — SAME CHALLENGE
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof A — same challenge, two simultaneous valid requests', () => {
    it('TOTP: exactly one session, and the LOSER advances no counter', async () => {
      const seed = await enrollActiveTotp();
      const before = await factorRow();
      const token = await issueChallenge();

      // The enrollment confirm already consumed the current counter, so step forward to a code
      // that is genuinely acceptable.
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      const code = totp(seed, at);

      const results = await settle([
        mfaAuth.completeChallenge({ challengeToken: token, code }, META),
        mfaAuth.completeChallenge({ challengeToken: token, code }, META),
      ]);

      const winners = results.filter((r) => r.status === 'fulfilled');
      const losers = results.filter((r) => r.status === 'rejected');
      expect(winners).toHaveLength(1);
      expect(losers).toHaveLength(1);
      expect((losers[0] as PromiseRejectedResult).reason).toBeInstanceOf(UnauthorizedException);

      expect(await sessionCount()).toBe(1);
      expect(await refreshTokenCount()).toBe(1);

      // The counter moved exactly once, by the winner.
      const after = await factorRow();
      expect(after.last_used_counter).toBe(String(totpCounterFor(at)));
      expect(after.last_used_counter).not.toBe(before.last_used_counter);
    });

    it('recovery: exactly one session, and the LOSER burns no code', async () => {
      await enrollActiveTotp();
      const codes = await admin
        .query(`SELECT id FROM user_mfa_recovery_codes WHERE user_id = $1`, [USER])
        .then((r: unknown[]) => r);
      expect(codes).toHaveLength(10);

      // Re-issue a generation whose plaintext this test knows.
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      const plaintext = issued.codes[0];

      const token = await issueChallenge();

      const results = await settle([
        mfaAuth.completeChallenge({ challengeToken: token, code: plaintext }, META),
        mfaAuth.completeChallenge({ challengeToken: token, code: plaintext }, META),
      ]);

      expect(fulfilledCount(results)).toBe(1);
      expect(await sessionCount()).toBe(1);

      // The correction's whole point: a request that never owned the challenge must not have
      // spent one of the user's ten permanent codes.
      expect(await usedRecoveryCount()).toBe(1);
    });

    it('five simultaneous requests still yield exactly one session', async () => {
      const seed = await enrollActiveTotp();
      const token = await issueChallenge();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      const code = totp(seed, at);

      const results = await settle(
        Array.from({ length: 5 }, () =>
          mfaAuth.completeChallenge({ challengeToken: token, code }, META),
        ),
      );

      expect(fulfilledCount(results)).toBe(1);
      expect(await sessionCount()).toBe(1);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §20 PROOF B — CROSS-CHALLENGE, SAME TOTP
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof B — two challenges, same TOTP counter', () => {
    it('both challenges may be claimed, but PostgreSQL permits one session', async () => {
      const seed = await enrollActiveTotp();
      const tokenA = await issueChallenge();
      const tokenB = await issueChallenge();
      expect(tokenA).not.toBe(tokenB);

      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      const code = totp(seed, at);

      const results = await settle([
        mfaAuth.completeChallenge({ challengeToken: tokenA, code }, META),
        mfaAuth.completeChallenge({ challengeToken: tokenB, code }, META),
      ]);

      // Redis single-use protects each challenge INDIVIDUALLY, so both claims succeed. The
      // monotonic counter in PostgreSQL is the global authority that still allows only one.
      expect(fulfilledCount(results)).toBe(1);
      expect(await sessionCount()).toBe(1);
      expect((await factorRow()).last_used_counter).toBe(String(totpCounterFor(at)));

      // Both challenges are gone: the loser's was claimed before its transaction failed.
      expect(await challenges.peek(tokenA)).toBeNull();
      expect(await challenges.peek(tokenB)).toBeNull();
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §21 PROOF C — MONOTONIC REPLAY
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof C — monotonic counter', () => {
    it('an older in-window counter is denied AFTER a newer one is accepted', async () => {
      const seed = await enrollActiveTotp();

      const newer = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      const older = new Date(Date.now());
      expect(totpCounterFor(older)).toBe(totpCounterFor(newer) - 1);

      // Accept the newer counter.
      const first = await issueChallenge();
      await mfaAuth.completeChallenge({ challengeToken: first, code: totp(seed, newer) }, META);
      const accepted = (await factorRow()).last_used_counter;
      expect(accepted).toBe(String(totpCounterFor(newer)));

      // The older code is still inside the ±1 acceptance window, and must nonetheless be denied.
      const second = await issueChallenge();
      await expect(
        mfaAuth.completeChallenge({ challengeToken: second, code: totp(seed, older) }, META),
      ).rejects.toThrow(UnauthorizedException);

      // Denied by the replay rule, not by a shape or window check: the preliminary phase reports
      // 'replayed_code' precisely when the code still matches but the counter is not ahead.
      const preliminary = await mfa.verifyFactorPreliminary({
        userId: USER,
        organizationId: ORG,
        code: totp(seed, older),
      });
      expect(preliminary).toEqual({ ok: false, failure: 'replayed_code' });

      expect((await factorRow()).last_used_counter).toBe(accepted);
      expect(await sessionCount()).toBe(1);
    });

    it('the same code presented twice in a row is denied the second time', async () => {
      const seed = await enrollActiveTotp();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      const code = totp(seed, at);

      await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code }, META);
      await expect(
        mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(await sessionCount()).toBe(1);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §22 PROOF D — FACTOR REPLACEMENT RACE
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof D — factor replaced between verification and commit', () => {
    it('fails closed, and does not mutate the replacement factor', async () => {
      const seedA = await enrollActiveTotp();
      const factorA = await factorRow();

      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      const token = await issueChallenge();

      // Phase one against factor A.
      const preliminary = await mfa.verifyFactorPreliminary({
        userId: USER,
        organizationId: ORG,
        code: totp(seedA, at),
      });
      if (!preliminary.ok) throw new Error('expected preliminary verification to succeed');

      // A replaces itself while the request is in flight, exactly as a re-enrollment would.
      await admin.query(
        `UPDATE user_mfa_factors
            SET status='revoked', revoked_at=now(), revoked_reason='replaced'
          WHERE id = $1`,
        [factorA.id],
      );
      const [factorB] = await admin.query(
        `INSERT INTO user_mfa_factors
           (user_id, organization_id, secret_ciphertext, secret_key_ref, status, confirmed_at)
         VALUES ($1,$2,'vault:v1:replacement','orqentra-mfa-proof','active', now())
         RETURNING id, last_used_counter`,
        [USER, ORG],
      );

      const claim = await challenges.claim(token);
      expect(claim.outcome).toBe('claimed');

      const committed = await tenantContext.runInOrganization(ORG, (m) =>
        mfa.commitFactorUse(m, USER, preliminary.candidate),
      );

      expect(committed).toEqual({ ok: false, failure: 'factor_changed' });

      // The replacement is untouched: the commit is scoped to the exact factor id captured in
      // phase one, so it can never land on a factor the user did not authenticate against.
      const [afterB] = await admin.query(
        `SELECT last_used_counter, last_used_at FROM user_mfa_factors WHERE id = $1`,
        [factorB.id],
      );
      expect(afterB.last_used_counter).toBeNull();
      expect(afterB.last_used_at).toBeNull();
      expect(await sessionCount()).toBe(0);
    });

    it('the whole request path fails closed when the factor is revoked mid-flight', async () => {
      const seed = await enrollActiveTotp();
      const token = await issueChallenge();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);

      // Revoke before the request runs; the preliminary read finds no active factor.
      await admin.query(
        `UPDATE user_mfa_factors SET status='revoked', revoked_at=now(),
                revoked_reason='user_disabled' WHERE user_id = $1 AND status='active'`,
        [USER],
      );

      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code: totp(seed, at) }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(await sessionCount()).toBe(0);
      // A dead challenge is destroyed rather than left guessable for the rest of its TTL.
      expect(await challenges.peek(token)).toBeNull();
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §23 PROOF E — RECOVERY CODE CONCURRENT REUSE
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof E — one recovery code, two independent challenges', () => {
    it('exactly one used_at transition and one session', async () => {
      await enrollActiveTotp();
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      const code = issued.codes[3];

      const tokenA = await issueChallenge();
      const tokenB = await issueChallenge();

      const results = await settle([
        mfaAuth.completeChallenge({ challengeToken: tokenA, code }, META),
        mfaAuth.completeChallenge({ challengeToken: tokenB, code }, META),
      ]);

      expect(fulfilledCount(results)).toBe(1);
      expect(await usedRecoveryCount()).toBe(1);
      expect(await sessionCount()).toBe(1);
    });

    it('a consumed code cannot be presented again later', async () => {
      await enrollActiveTotp();
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      const code = issued.codes[0];

      await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code }, META);
      await expect(
        mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(await usedRecoveryCount()).toBe(1);
      expect(await sessionCount()).toBe(1);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §24 PROOF F — RECOVERY GENERATION RACE
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof F — recovery generations', () => {
    it('regeneration makes the previous generation fail immediately', async () => {
      await enrollActiveTotp();
      const genN = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      const staleCode = genN.codes[0];

      const genNext = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      expect(genNext.generation).toBe(genN.generation + 1);

      // Unused, never consumed, and now worthless.
      await expect(
        mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: staleCode }, META),
      ).rejects.toThrow(UnauthorizedException);

      expect(await usedRecoveryCount()).toBe(0);
      expect(await sessionCount()).toBe(0);

      // A code from the CURRENT generation still works.
      await mfaAuth.completeChallenge(
        { challengeToken: await issueChallenge(), code: genNext.codes[0] },
        META,
      );
      expect(await sessionCount()).toBe(1);
    });

    it('concurrent regeneration leaves ONE unambiguous current generation', async () => {
      await enrollActiveTotp();

      const results = await settle([
        tenantContext.runInOrganization(ORG, (m) => recoveryCodes.issueGeneration(m, USER, ORG)),
        tenantContext.runInOrganization(ORG, (m) => recoveryCodes.issueGeneration(m, USER, ORG)),
        tenantContext.runInOrganization(ORG, (m) => recoveryCodes.issueGeneration(m, USER, ORG)),
      ]);

      const succeeded = results.filter((r) => r.status === 'fulfilled');
      expect(succeeded.length).toBeGreaterThanOrEqual(1);

      const [{ max, distinct }] = await admin.query(
        `SELECT MAX(generation) AS max, count(DISTINCT generation) AS distinct
           FROM user_mfa_recovery_codes WHERE user_id = $1`,
        [USER],
      );

      // Whatever interleaving occurred, exactly one generation is the highest and it is the only
      // one that can authenticate.
      const current = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.currentGeneration(m, USER),
      );
      expect(current).toBe(Number(max));
      expect(Number(distinct)).toBeGreaterThanOrEqual(1);

      // Only codes in the current generation verify.
      const inCurrent = succeeded
        .map((r) => (r as PromiseFulfilledResult<{ codes: string[]; generation: number }>).value)
        .filter((g) => g.generation === current);
      if (inCurrent.length > 0) {
        const candidate = await tenantContext.runInOrganization(ORG, (m) =>
          recoveryCodes.findVerifiedCandidate(m, USER, inCurrent[0].codes[0]),
        );
        expect(candidate).not.toBeNull();
      }
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §25 PROOF G — VAULT FAILURE ACCOUNTING
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof G — Vault failure accounting', () => {
    it.each([
      ['sealed (503)', 'sealed' as const],
      ['permission denied (403)', 'denied' as const],
      ['malformed response', 'malformed' as const],
    ])('%s: fails closed, no session, no attempt charged', async (_label, mode) => {
      const seed = await enrollActiveTotp();
      const token = await issueChallenge();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);

      vault.mode = mode;

      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code: totp(seed, at) }, META),
      ).rejects.toThrow(ServiceUnavailableException);

      expect(await sessionCount()).toBe(0);

      // The user's attempt budget is untouched — an outage is not a wrong code.
      const state = await challenges.peek(token);
      expect(state?.attempts).toBe(0);

      // And it is not recorded as a credential failure.
      const actions = audit.write.mock.calls.map((c) => c[0].action);
      expect(actions).not.toContain('auth.mfa.challenge.failed');
      expect(actions).not.toContain('auth.mfa.challenge.locked');
    });

    it('a Vault timeout fails closed and leaves the challenge usable', async () => {
      const seed = await enrollActiveTotp();
      const token = await issueChallenge();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);

      vault.mode = 'hang';

      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code: totp(seed, at) }, META),
      ).rejects.toThrow(ServiceUnavailableException);

      expect(await sessionCount()).toBe(0);
      expect((await challenges.peek(token))?.attempts).toBe(0);
    }, 30_000);

    it('an unusable ciphertext at enrollment creates NO factor row', async () => {
      vault.mode = 'bad_ciphertext';

      await expect(
        mfa.beginEnrollment({
          userId: USER,
          organizationId: ORG,
          accountName: 'proof@orqentra.local',
        }),
      ).rejects.toThrow(ServiceUnavailableException);

      const [{ count }] = await admin.query(
        `SELECT count(*)::int AS count FROM user_mfa_factors WHERE user_id = $1`,
        [USER],
      );
      expect(count).toBe(0);
    });

    it('Vault is never consulted for a recovery code', async () => {
      await enrollActiveTotp();
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );

      vault.reset();
      await mfaAuth.completeChallenge(
        { challengeToken: await issueChallenge(), code: issued.codes[0] },
        META,
      );

      // Recovery codes are Argon2id verifiers in PostgreSQL; a Vault outage must not stop the
      // one credential a user reaches for when their authenticator is unavailable.
      expect(vault.calls.decrypt).toBe(0);
      expect(await sessionCount()).toBe(1);
    });

    it('a recovery code still works while Vault is sealed', async () => {
      await enrollActiveTotp();
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );

      vault.mode = 'sealed';
      await mfaAuth.completeChallenge(
        { challengeToken: await issueChallenge(), code: issued.codes[0] },
        META,
      );
      expect(await sessionCount()).toBe(1);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §26 PROOF H — REDIS OUTAGE
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof H — Redis outage fails closed', () => {
    let dead: Redis;
    let deadChallenges: MfaChallengeService;
    let deadLimits: RateLimitService;
    let deadAuth: AuthService;

    beforeAll(async () => {
      // A port nothing listens on, with the offline queue disabled so commands reject rather
      // than being buffered and replayed later.
      dead = new Redis({
        host: '127.0.0.1',
        port: 6399,
        enableOfflineQueue: false,
        maxRetriesPerRequest: 1,
        lazyConnect: true,
        retryStrategy: () => null,
      });
      dead.on('error', () => undefined);
      await dead.connect().catch(() => undefined);

      const cfg = config(vaultConfigValues);
      deadChallenges = new MfaChallengeService(dead, cfg);
      deadLimits = new RateLimitService(dead);

      const users = new UsersService(restricted.getRepository(UserEntity));
      const memberships = new MembershipsService(
        restricted.getRepository(OrganizationMembershipEntity),
      );
      const orgs = {
        assertActive: async (id: string) =>
          admin.getRepository(OrganizationEntity).findOneByOrFail({ id }),
        resolveActiveByCompanyName: async (companyName: string) => {
          const normalized = normalizeCompanyName(companyName);
          const rows = await admin.getRepository(OrganizationEntity).find();
          const exact = rows.filter(
            (o) => o.deletedAt === null && normalizeCompanyName(o.name) === normalized,
          );
          return exact.length === 1 ? exact[0] : null;
        },
      } as unknown as OrganizationsService;

      deadAuth = new AuthService(
        jwtService,
        cfg,
        users,
        orgs,
        new SessionFamilyRepository(restricted, tenantContext),
        memberships,
        audit as unknown as AuditService,
        tenantContext,
        mfa,
        deadChallenges,
        deadLimits,
      );
    });

    afterAll(async () => {
      dead?.disconnect();
    });

    it('the password rate limiter raises rather than admitting the request', async () => {
      await expect(
        deadAuth.login({ companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD }, META),
      ).rejects.toThrow(ServiceUnavailableException);

      // Fails BEFORE any session could be created: no unthrottled fallback.
      expect(await sessionCount()).toBe(0);
    });

    it('challenge creation raises rather than skipping the second factor', async () => {
      await expect(deadChallenges.create(USER, ORG)).rejects.toThrow(ServiceUnavailableException);
    });

    it('challenge verification raises rather than proceeding unchallenged', async () => {
      await expect(deadChallenges.peek('x'.repeat(43))).rejects.toThrow(ServiceUnavailableException);
      await expect(deadChallenges.claim('x'.repeat(43))).rejects.toThrow(ServiceUnavailableException);
      await expect(deadChallenges.recordFailedAttempt('x'.repeat(43))).rejects.toThrow(
        ServiceUnavailableException,
      );
    });

    it('the security-action and disable-factor budgets raise rather than allowing unlimited attempts', async () => {
      await expect(
        deadLimits.enforce(RateLimits.SECURITY_ACTION_REAUTH, 'identity'),
      ).rejects.toThrow(ServiceUnavailableException);
      await expect(deadLimits.check(RateLimits.DISABLE_FACTOR, 'identity')).rejects.toThrow(
        ServiceUnavailableException,
      );
    });

    it('an MFA-enabled login cannot degrade to password-only when Redis is down', async () => {
      await enrollActiveTotp();

      await expect(
        deadAuth.login({ companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD }, META),
      ).rejects.toThrow(ServiceUnavailableException);

      // The dangerous outcome would be an authenticated session with no second factor.
      expect(await sessionCount()).toBe(0);
      expect(await refreshTokenCount()).toBe(0);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §27 PROOF I — POSTGRESQL FAILURE AFTER THE CLAIM
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof I — database failure after the challenge is claimed', () => {
    it('challenge stays consumed, mutation rolls back, no session, no retry', async () => {
      const seed = await enrollActiveTotp();
      const before = await factorRow();
      const token = await issueChallenge();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);

      // Fail INSIDE the authoritative transaction, after the counter update has been issued.
      const spy = jest
        .spyOn(authService, 'issueAuthenticatedSession')
        .mockRejectedValueOnce(new Error('connection terminated unexpectedly'));

      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code: totp(seed, at) }, META),
      ).rejects.toThrow('connection terminated');
      spy.mockRestore();

      // Rolled back with the transaction: the counter did not move.
      expect((await factorRow()).last_used_counter).toBe(before.last_used_counter);
      expect(await sessionCount()).toBe(0);
      expect(await refreshTokenCount()).toBe(0);

      // The challenge is gone and is NOT recreated — a single-use token whose reusability
      // depends on how a previous attempt failed would be worse than an extra sign-in.
      expect(await challenges.peek(token)).toBeNull();
      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code: totp(seed, at) }, META),
      ).rejects.toThrow(UnauthorizedException);

      // A fresh password login still works, and the code is still unspent.
      const fresh = await issueChallenge();
      await mfaAuth.completeChallenge({ challengeToken: fresh, code: totp(seed, at) }, META);
      expect(await sessionCount()).toBe(1);
    });

    it('a recovery code is NOT consumed when the transaction fails', async () => {
      await enrollActiveTotp();
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      const code = issued.codes[0];
      const token = await issueChallenge();

      const spy = jest
        .spyOn(authService, 'issueAuthenticatedSession')
        .mockRejectedValueOnce(new Error('connection terminated unexpectedly'));
      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code }, META),
      ).rejects.toThrow('connection terminated');
      spy.mockRestore();

      // used_at rolled back with everything else, so the code survives to be used properly.
      expect(await usedRecoveryCount()).toBe(0);
      expect(await sessionCount()).toBe(0);

      await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code }, META);
      expect(await usedRecoveryCount()).toBe(1);
      expect(await sessionCount()).toBe(1);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §28 PROOF J — THE PASSWORD LEG WRITES NOTHING
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof J — password leg of an MFA account', () => {
    it('creates zero sessions and zero refresh tokens, and issues no token', async () => {
      await enrollActiveTotp();
      // Enrollment revokes sessions; start from a clean count.
      await admin.query(`DELETE FROM session_refresh_tokens`);
      await admin.query(`DELETE FROM user_sessions`);

      const result = await authService.login(
        { companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD },
        META,
      );

      expect(result.outcome).toBe('mfa_required');
      if (result.outcome !== 'mfa_required') throw new Error('unreachable');

      // Actual database state, not a mock assertion.
      expect(await sessionCount()).toBe(0);
      expect(await refreshTokenCount()).toBe(0);

      // No access token anywhere in the result.
      expect(Object.keys(result)).toEqual(['outcome', 'challengeToken', 'expiresIn']);
      expect(JSON.stringify(result)).not.toContain('eyJ');
    });

    it('a password-only account still writes exactly one session', async () => {
      const result = await authService.login(
        { companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD },
        META,
      );

      expect(result.outcome).toBe('authenticated');
      expect(await sessionCount()).toBe(1);
      expect(await refreshTokenCount()).toBe(1);
    });

    it('a wrong password on an MFA account issues no challenge at all', async () => {
      await enrollActiveTotp();

      await expect(
        authService.login(
          { companyName: COMPANY, email: 'proof@orqentra.local', password: 'wrong' },
          META,
        ),
      ).rejects.toThrow(UnauthorizedException);

      const keys = await redis.keys('mfa:challenge:*');
      expect(keys).toHaveLength(0);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §29 PROOFS K–N — ASSURANCE WITH REAL SESSION PERSISTENCE
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proofs K–N — assurance across login and refresh', () => {
    const storedMfaMethod = async (): Promise<string | null> => {
      const [row] = await admin.query(
        `SELECT mfa_method FROM user_sessions ORDER BY issued_at DESC LIMIT 1`,
      );
      return row?.mfa_method ?? null;
    };

    it('TOTP: login and refresh both report ["pwd","otp"]', async () => {
      const seed = await enrollActiveTotp();
      await admin.query(`DELETE FROM session_refresh_tokens`);
      await admin.query(`DELETE FROM user_sessions`);

      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      const tokens = await mfaAuth.completeChallenge(
        { challengeToken: await issueChallenge(), code: totp(seed, at) },
        META,
      );

      expect(await storedMfaMethod()).toBe('totp');
      expect(decode(tokens.accessToken).amr).toEqual(['pwd', 'otp']);

      const refreshed = await authService.refresh(tokens.refreshToken, META);
      expect(decode(refreshed.accessToken).amr).toEqual(['pwd', 'otp']);
    });

    it('recovery: login and refresh both report ["pwd","mfa"]', async () => {
      await enrollActiveTotp();
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      await admin.query(`DELETE FROM session_refresh_tokens`);
      await admin.query(`DELETE FROM user_sessions`);

      const tokens = await mfaAuth.completeChallenge(
        { challengeToken: await issueChallenge(), code: issued.codes[0] },
        META,
      );

      expect(await storedMfaMethod()).toBe('recovery_code');
      expect(decode(tokens.accessToken).amr).toEqual(['pwd', 'mfa']);

      const refreshed = await authService.refresh(tokens.refreshToken, META);
      // Not 'otp' — a recovery code is not an OTP, and saying so would mislead any policy that
      // keys on a time-based authenticator having been used.
      expect(decode(refreshed.accessToken).amr).toEqual(['pwd', 'mfa']);
    });

    it('password-only: no amr at login, and none after refresh', async () => {
      const result = await authService.login(
        { companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD },
        META,
      );
      if (result.outcome !== 'authenticated') throw new Error('unreachable');

      expect(await storedMfaMethod()).toBeNull();
      expect(decode(result.accessToken).amr).toBeUndefined();

      const refreshed = await authService.refresh(result.refreshToken, META);
      expect(decode(refreshed.accessToken).amr).toBeUndefined();
    });

    it('a corrupted persisted mfa_method fails closed — no JWT is issued', async () => {
      const result = await authService.login(
        { companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD },
        META,
      );
      if (result.outcome !== 'authenticated') throw new Error('unreachable');

      // The CHECK constraint makes this unreachable through the application, so corrupt it the
      // only way it could actually happen: privileged direct SQL, with the constraint dropped.
      await admin.query(`ALTER TABLE user_sessions DROP CONSTRAINT user_sessions_mfa_method_check`);
      try {
        await admin.query(`UPDATE user_sessions SET mfa_method = 'sms'`);

        await expect(authService.refresh(result.refreshToken, META)).rejects.toThrow(
          InvalidSessionAssuranceError,
        );
      } finally {
        await admin.query(`UPDATE user_sessions SET mfa_method = NULL`);
        await admin.query(
          `ALTER TABLE user_sessions ADD CONSTRAINT user_sessions_mfa_method_check
             CHECK (mfa_method IS NULL OR mfa_method IN ('totp','recovery_code'))`,
        );
      }
    });

    it('the CHECK constraint rejects an invented assurance value', async () => {
      await expect(
        admin.query(
          `INSERT INTO user_sessions (user_id, organization_id, expires_at, absolute_expires_at,
                                      last_activity_at, mfa_method)
           VALUES ($1,$2, now()+interval '1 day', now()+interval '1 day', now(), 'sms')`,
          [USER, ORG],
        ),
      ).rejects.toThrow(/user_sessions_mfa_method_check/);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §30 PROOF O — EXISTENCE-RESISTANT RATE LIMITING
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof O — the limiter cannot be used as an existence oracle', () => {
    const bucketKeys = async (): Promise<string[]> => redis.keys('ratelimit:*');

    it('unknown account, wrong password and real account all charge the same buckets', async () => {
      const counts: number[] = [];

      const attempt = async (email: string, password: string): Promise<void> => {
        await redis.flushdb();
        await authService
          .login({ companyName: COMPANY, email, password }, META)
          .catch(() => undefined);
        counts.push((await bucketKeys()).length);
      };

      await attempt('ghost@orqentra.local', 'anything');
      await attempt('proof@orqentra.local', 'wrong-password');
      await attempt('proof@orqentra.local', PASSWORD);

      // Two buckets charged every time: per-account and per-IP. An observer who can watch the
      // limiter learns nothing about which of the three cases occurred.
      expect(counts).toEqual([2, 2, 2]);
    });

    it('Redis keys contain no email address and no organization id', async () => {
      await redis.flushdb();
      await authService
        .login({ companyName: COMPANY, email: 'proof@orqentra.local', password: 'wrong' }, META)
        .catch(() => undefined);

      const keys = await bucketKeys();
      expect(keys.length).toBeGreaterThan(0);
      for (const key of keys) {
        expect(key).not.toContain('proof@orqentra.local');
        expect(key).not.toContain('orqentra.local');
        expect(key).not.toContain(ORG);
        // ratelimit:<bucket>:<sha256 hex>
        expect(key).toMatch(/^ratelimit:[a-z:-]+:[0-9a-f]{64}$/);
      }
    });

    it('casing and whitespace cannot buy a fresh budget', async () => {
      await redis.flushdb();
      for (const email of ['proof@orqentra.local', 'PROOF@Orqentra.LOCAL', '  proof@orqentra.local  ']) {
        await authService
          .login({ companyName: COMPANY, email, password: 'wrong' }, META)
          .catch(() => undefined);
      }

      const accountKeys = (await bucketKeys()).filter((k) => k.startsWith('ratelimit:login:acct:'));
      expect(accountKeys).toHaveLength(1);
      expect(await redis.get(accountKeys[0])).toBe('3');
    });

    it('exhausting the account budget throttles before the password is checked', async () => {
      await redis.flushdb();
      const attempts = RateLimits.PASSWORD_PER_ACCOUNT.limit;

      for (let i = 0; i < attempts; i += 1) {
        await authService
          .login({ companyName: COMPANY, email: 'proof@orqentra.local', password: 'wrong' }, META)
          .catch(() => undefined);
      }

      // The next one is refused as throttled — including with the CORRECT password, which is what
      // makes it a real bound rather than a nuisance.
      await expect(
        authService.login(
          { companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD },
          META,
        ),
      ).rejects.toThrow(HttpException);

      expect(await sessionCount()).toBe(0);
    });

    it('one account being throttled does not exempt the address from its own budget', async () => {
      await redis.flushdb();
      for (let i = 0; i < RateLimits.PASSWORD_PER_ACCOUNT.limit + 3; i += 1) {
        await authService
          .login({ companyName: COMPANY, email: 'proof@orqentra.local', password: 'wrong' }, META)
          .catch(() => undefined);
      }

      const ipKeys = (await bucketKeys()).filter((k) => k.startsWith('ratelimit:login:ip:'));
      expect(ipKeys).toHaveLength(1);
      // Every attempt charged the IP bucket, including the ones the account bucket rejected.
      expect(Number(await redis.get(ipKeys[0]))).toBe(RateLimits.PASSWORD_PER_ACCOUNT.limit + 3);
    });

    it('authenticated password re-authentication is bounded too', async () => {
      await redis.flushdb();

      for (let i = 0; i < RateLimits.SECURITY_ACTION_REAUTH.limit; i += 1) {
        await mfaAuth
          .beginEnrollment(ACTOR, { currentPassword: 'wrong' }, META)
          .catch(() => undefined);
      }

      // A stolen token is no longer an unlimited password oracle.
      await expect(
        mfaAuth.beginEnrollment(ACTOR, { currentPassword: PASSWORD }, META),
      ).rejects.toThrow(HttpException);
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // §31 PROOF P — X-FORWARDED-FOR
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('Proof P — forwarded headers cannot choose a bucket', () => {
    it('varying X-Forwarded-For from one socket keeps ONE bucket', async () => {
      await redis.flushdb();

      // The controller derives clientIp from the socket; a spoofed header never reaches it. This
      // simulates three requests from the same socket carrying different forwarded values.
      const socketIp = '198.51.100.7';
      for (const spoofed of ['1.2.3.4', '5.6.7.8', '9.10.11.12']) {
        await authService
          .login(
            { companyName: COMPANY, email: 'proof@orqentra.local', password: 'wrong' },
            { ipAddress: spoofed, userAgent: 'Proof/1.0', clientIp: socketIp },
          )
          .catch(() => undefined);
      }

      const ipKeys = (await redis.keys('ratelimit:login:ip:*'));
      expect(ipKeys).toHaveLength(1);
      expect(await redis.get(ipKeys[0])).toBe('3');
    });

    it('genuinely different socket addresses DO get their own buckets', async () => {
      await redis.flushdb();

      for (const socketIp of ['198.51.100.7', '198.51.100.8']) {
        await authService
          .login(
            { companyName: COMPANY, email: 'proof@orqentra.local', password: 'wrong' },
            { ipAddress: socketIp, userAgent: 'Proof/1.0', clientIp: socketIp },
          )
          .catch(() => undefined);
      }

      expect(await redis.keys('ratelimit:login:ip:*')).toHaveLength(2);
    });

    it('IPv6-mapped and plain spellings of one address share a bucket', async () => {
      await redis.flushdb();

      for (const raw of ['::ffff:198.51.100.7', '198.51.100.7', '::FFFF:198.51.100.7']) {
        await authService
          .login(
            { companyName: COMPANY, email: 'proof@orqentra.local', password: 'wrong' },
            { ipAddress: raw, userAgent: 'Proof/1.0', clientIp: RateLimitService.normalizeIp(raw) },
          )
          .catch(() => undefined);
      }

      const ipKeys = await redis.keys('ratelimit:login:ip:*');
      expect(ipKeys).toHaveLength(1);
      expect(await redis.get(ipKeys[0])).toBe('3');
    });
  });

  // ══════════════════════════════════════════════════════════════════════════════════════════
  // Challenge budget, tenant isolation, and status consistency
  // ══════════════════════════════════════════════════════════════════════════════════════════

  describe('challenge attempt budget', () => {
    it('five wrong codes destroy the challenge; the sixth finds nothing', async () => {
      await enrollActiveTotp();
      const token = await issueChallenge();

      for (let i = 0; i < 5; i += 1) {
        await expect(
          mfaAuth.completeChallenge({ challengeToken: token, code: '000000' }, META),
        ).rejects.toThrow(UnauthorizedException);
      }

      expect(await challenges.peek(token)).toBeNull();
      const actions = audit.write.mock.calls.map((c) => c[0].action);
      expect(actions).toContain('auth.mfa.challenge.locked');
      expect(await sessionCount()).toBe(0);
    });

    it('failed attempts do NOT extend the challenge TTL', async () => {
      await enrollActiveTotp();
      const token = await issueChallenge();

      const before = await redis.ttl(
        (await redis.keys('mfa:challenge:*'))[0],
      );
      await new Promise((r) => setTimeout(r, 1100));
      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      const after = await redis.ttl((await redis.keys('mfa:challenge:*'))[0]);
      // Strictly decreasing: a fixed window, not one a guesser can keep alive.
      expect(after).toBeLessThan(before);
    });

    it('a valid code still works after some failures, within the budget', async () => {
      const seed = await enrollActiveTotp();
      const token = await issueChallenge();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);

      await expect(
        mfaAuth.completeChallenge({ challengeToken: token, code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);

      await mfaAuth.completeChallenge({ challengeToken: token, code: totp(seed, at) }, META);
      expect(await sessionCount()).toBe(1);
    });
  });

  describe('tenant isolation of MFA state', () => {
    it('a factor is invisible from another organization\'s RLS context', async () => {
      await enrollActiveTotp();

      const visibleInOwnTenant = await tenantContext.runInOrganization(ORG, (m) =>
        mfa.findActiveFactor(m, USER),
      );
      expect(visibleInOwnTenant).not.toBeNull();

      const visibleElsewhere = await tenantContext.runInOrganization(ORG_B, (m) =>
        mfa.findActiveFactor(m, USER),
      );
      expect(visibleElsewhere).toBeNull();
    });

    it('recovery codes are invisible from another tenant', async () => {
      await enrollActiveTotp();

      const generation = await tenantContext.runInOrganization(ORG_B, (m) =>
        recoveryCodes.currentGeneration(m, USER),
      );
      expect(generation).toBeNull();
    });

    it('the restricted role cannot read the ciphertext without a tenant context', async () => {
      await enrollActiveTotp();

      // No context set: FORCE ROW LEVEL SECURITY means the policy evaluates against an empty
      // setting and matches nothing.
      const rows = await restricted.query(`SELECT id FROM user_mfa_factors`);
      expect(rows).toHaveLength(0);
    });
  });

  describe('status source consistency (§9)', () => {
    it('the active factor and the denormalised flag agree after enrollment', async () => {
      await enrollActiveTotp();

      const status = await mfaAuth.status(ACTOR);
      const [{ mfa_enabled }] = await admin.query(
        `SELECT mfa_enabled FROM users WHERE id = $1`,
        [USER],
      );

      expect(status).toEqual({ enabled: true, factorType: 'totp' });
      expect(mfa_enabled).toBe(true);
    });

    it('both agree after disable', async () => {
      const seed = await enrollActiveTotp();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);

      await mfaAuth.disable(ACTOR, { currentPassword: PASSWORD, code: totp(seed, at) }, META);

      const status = await mfaAuth.status(ACTOR);
      const [{ mfa_enabled }] = await admin.query(
        `SELECT mfa_enabled FROM users WHERE id = $1`,
        [USER],
      );

      expect(status).toEqual({ enabled: false });
      expect(mfa_enabled).toBe(false);
    });

    it('status follows the FACTOR TABLE when the flag has drifted', async () => {
      // Force the two out of step the only way that can happen: direct privileged SQL. The flag
      // says MFA is on; no active factor exists. Status must follow the factor.
      await admin.query(`UPDATE users SET mfa_enabled = true WHERE id = $1`, [USER]);

      expect(await mfaAuth.status(ACTOR)).toEqual({ enabled: false });

      // And login must NOT demand a second factor the user cannot produce.
      const result = await authService.login(
        { companyName: COMPANY, email: 'proof@orqentra.local', password: PASSWORD },
        META,
      );
      expect(result.outcome).toBe('authenticated');
    });

    it('disable revokes sessions and invalidates every recovery code', async () => {
      const seed = await enrollActiveTotp();

      // The login leg uses a RECOVERY code so it does not advance the TOTP counter. The window is
      // ±1 step, so two distinct TOTP codes cannot both be used without real time passing: a
      // second code one step further out (C+2) is outside the acceptance window and would be
      // rejected for that reason rather than for the reason under test.
      const issued = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.issueGeneration(m, USER, ORG),
      );
      const tokens = await mfaAuth.completeChallenge(
        { challengeToken: await issueChallenge(), code: issued.codes[0] },
        META,
      );

      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      await mfaAuth.disable(ACTOR, { currentPassword: PASSWORD, code: totp(seed, at) }, META);

      // The session that made the request is dead too.
      await expect(authService.refresh(tokens.refreshToken, META)).rejects.toThrow(
        UnauthorizedException,
      );

      const [{ revoked }] = await admin.query(
        `SELECT count(*)::int AS revoked FROM user_sessions
          WHERE revoked_reason = 'mfa_state_changed'`,
      );
      expect(revoked).toBeGreaterThan(0);

      const generation = await tenantContext.runInOrganization(ORG, (m) =>
        recoveryCodes.currentGeneration(m, USER),
      );
      const [{ usable }] = await admin.query(
        `SELECT count(*)::int AS usable FROM user_mfa_recovery_codes
          WHERE user_id = $1 AND generation = $2 AND used_at IS NULL AND code_hash <> 'invalidated'`,
        [USER, generation],
      );
      expect(usable).toBe(0);
    });
  });
});
