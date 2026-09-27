import { UnauthorizedException } from '@nestjs/common';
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
import { RateLimitService } from '../src/redis/rate-limit.service.js';
import { base32Decode, totp, TOTP_STEP_SECONDS } from '../src/mfa/totp.js';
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
import { ensureFixtures } from './support/fixtures.js';

/**
 * RECOVERY-CODE LOGIN, proven end to end against real PostgreSQL and real Redis.
 *
 * <p>
 * The disposable smoke run reported a successful recovery login, but the database showed no
 * consumed code and no session recorded as `recovery_code`. Neither the backend services nor the
 * browser path reproduced a defect under test, so this suite exists to settle the question with
 * evidence rather than inference: a recovery login must leave a consumed code, a session carrying
 * the right assurance, and a token whose `amr` says so — all three, or it is not a pass.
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

/** The V018 seed organization's name - the key login resolves a tenant by. */
const COMPANY = 'Integration Test Org';
const ORG = '00000000-0000-0000-0000-000000000001';
const USER = '10000000-0000-0000-0000-000000000001';
const META = { ipAddress: '198.51.100.7', userAgent: 'Recovery/1.0', clientIp: '198.51.100.7' };
const ADMIN_PASSWORD = 'fail-closed-proof-password';
const ANALYST_PASSWORD = 'fail-closed-proof-analyst';

describeIfInfra('recovery-code login (real PostgreSQL + Redis)', () => {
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
  let recoveryCodes: RecoveryCodeService;
  let jwtService: JwtService;

  beforeAll(async () => {
    vault = new VaultStub();
    await vault.start();

    admin = await new DataSource({ type: 'postgres', url: ADMIN_CONN, entities: ENTITIES, synchronize: false, logging: false }).initialize();
    restricted = await new DataSource({ type: 'postgres', url: CONN, entities: ENTITIES, synchronize: false, logging: false, extra: { max: 10 } }).initialize();

    redis = new Redis({
      host: REDIS_HOST,
      port: Number(process.env.ORQENTRA_IAM_TEST_REDIS_PORT ?? 6380),
      password: process.env.ORQENTRA_IAM_TEST_REDIS_PASSWORD,
      enableOfflineQueue: false, maxRetriesPerRequest: 1,
    });

    const values: Record<string, unknown> = {
      JWT_EXPIRES_IN: 900, REFRESH_TOKEN_EXPIRES_DAYS: 7, REFRESH_IDLE_TIMEOUT_MINUTES: 720,
      MFA_CHALLENGE_TTL_SECONDS: 300, MFA_MAX_ATTEMPTS: 5,
      VAULT_MFA_KEY_NAME: 'orqentra-mfa-recovery-proof',
      VAULT_ADDR: vault.address, ORQENTRA_VAULT_IAM_TOKEN: 'stub',
    };
    const cfg = {
      get: (k: string, d?: unknown) => values[k] ?? d,
      getOrThrow: (k: string) => { const v = values[k]; if (v === undefined) throw new Error(k); return v; },
    } as unknown as ConfigService;

    tenantContext = new TenantContext(restricted);
    recoveryCodes = new RecoveryCodeService();
    mfa = new MfaService(tenantContext, new MfaSecretService(cfg), recoveryCodes, cfg);
    challenges = new MfaChallengeService(redis, cfg);

    const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
    jwtService = new JwtService({
      privateKey: privateKey.export({ type: 'pkcs1', format: 'pem' }).toString(),
      publicKey: publicKey.export({ type: 'spki', format: 'pem' }).toString(),
      signOptions: { algorithm: 'RS256', expiresIn: 900, issuer: 'recovery-proof' },
    });

    const users = new UsersService(restricted.getRepository(UserEntity));
    const memberships = new MembershipsService(restricted.getRepository(OrganizationMembershipEntity));
    const orgs = {
      assertActive: async (id: string) => admin.getRepository(OrganizationEntity).findOneByOrFail({ id }),
      resolveActiveByCompanyName: async (companyName: string) => {
        const normalized = normalizeCompanyName(companyName);
        const rows = await admin.getRepository(OrganizationEntity).find();
        const exact = rows.filter(
          (o) => o.deletedAt === null && normalizeCompanyName(o.name) === normalized,
        );
        return exact.length === 1 ? exact[0] : null;
      },
    } as unknown as OrganizationsService;
    const audit = new AuditService(tenantContext);
    const rateLimits = new RateLimitService(redis);

    authService = new AuthService(
      jwtService, cfg, users, orgs, new SessionFamilyRepository(restricted, tenantContext),
      memberships, audit, tenantContext, mfa, challenges, rateLimits,
    );

    // Structural refusal: these suites reset MFA state and overwrite fixture passwords, which
    // would destroy an operator's hand-driven browser session. Asks PostgreSQL what it is
    // actually attached to rather than trusting the connection string.
    await assertNotManualSmokeDatabase(admin);
    await assertNotManualSmokeDatabase(restricted);

    mfaAuth = new MfaAuthService(
      authService, mfa, challenges, rateLimits, users, memberships, orgs, audit, tenantContext,
    );

    // Self-provisioning, for the same reason as the audit suite: the automated disposable
    // database may be a fresh migration chain with none of development's seed users.
    await ensureFixtures(admin, ORG, USER);
  });

  afterAll(async () => {
    await redis?.quit().catch(() => undefined);
    await restricted?.destroy().catch(() => undefined);
    await admin?.destroy().catch(() => undefined);
    await vault?.stop();
  });

  beforeEach(async () => {
    // Known passwords on the DISPOSABLE copy only, so the fail-closed proofs can drive real
    // logins without the operator's credential ever entering the test.
    const fast = { type: argon2.argon2id, memoryCost: 8192, timeCost: 2, parallelism: 1 } as const;
    await admin.query('UPDATE users SET password_hash = $2 WHERE id = $1', [
      USER, await argon2.hash(ADMIN_PASSWORD, fast),
    ]);
    await admin.query('UPDATE users SET password_hash = $2 WHERE email = $1', [
      'analyst@integration-test.local', await argon2.hash(ANALYST_PASSWORD, fast),
    ]);
    await admin.query('DELETE FROM session_refresh_tokens');
    await admin.query('DELETE FROM user_sessions');
    await admin.query('DELETE FROM user_mfa_recovery_codes');
    await admin.query('DELETE FROM user_mfa_factors');
    await admin.query('UPDATE users SET mfa_enabled = false WHERE id = $1', [USER]);
    await redis.flushdb();
    vault.reset();
  });

  /** Enrolls a real TOTP factor and returns its seed plus the issued recovery codes. */
  const enroll = async (): Promise<{ seed: Buffer; codes: string[] }> => {
    const p = await mfa.beginEnrollment({
      userId: USER, organizationId: ORG, accountName: 'admin@integration-test.local',
    });
    const seed = base32Decode(p.manualKey);
    const confirmed = await mfa.confirmEnrollment({
      userId: USER, organizationId: ORG, enrollmentId: p.enrollmentId, code: totp(seed),
    });
    if (!confirmed.ok) throw new Error('enrollment did not confirm');
    // Exactly what the UI displays to the user: grouped, XXXX-XXXX-XXXX-XXXX.
    return { seed, codes: confirmed.recoveryCodes };
  };

  const issueChallenge = async (): Promise<string> => (await challenges.create(USER, ORG)).rawToken;

  const sessionRows = async (): Promise<Array<{ mfa_method: string | null }>> =>
    admin.query('SELECT mfa_method FROM user_sessions ORDER BY issued_at');

  const usedCodeCount = async (): Promise<number> => {
    const [r] = await admin.query(`
      SELECT count(*)::int AS c FROM user_mfa_recovery_codes
       WHERE used_at IS NOT NULL AND code_hash <> 'invalidated'`);
    return r.c as number;
  };

  const decode = (t: string): JwtPayload => jwtService.decode(t) as JwtPayload;

  // ── section 9 ─────────────────────────────────────────────────────────────────────────────

  it('section 9: a recovery login produces a consumed code, a recovery session AND ["pwd","mfa"]', async () => {
    const { codes } = await enroll();
    // Enrollment revokes sessions; start the count from clean.
    await admin.query('DELETE FROM session_refresh_tokens');
    await admin.query('DELETE FROM user_sessions');

    expect(await usedCodeCount()).toBe(0);

    // The code EXACTLY as the user sees and types it, grouping and all.
    const displayed = codes[0];
    expect(displayed).toMatch(/^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$/);

    const tokens = await mfaAuth.completeChallenge(
      { challengeToken: await issueChallenge(), code: displayed },
      META,
    );

    // A. exactly one newly consumed recovery record
    expect(await usedCodeCount()).toBe(1);

    // B. exactly one new session, recorded as recovery_code
    const sessions = await sessionRows();
    expect(sessions).toHaveLength(1);
    expect(sessions[0].mfa_method).toBe('recovery_code');

    // C. the token says so, and does NOT claim an OTP was used
    expect(decode(tokens.accessToken).amr).toEqual(['pwd', 'mfa']);
    expect(decode(tokens.accessToken).amr).not.toEqual(['pwd', 'otp']);
  });

  it('section 9: assurance survives refresh', async () => {
    const { codes } = await enroll();
    await admin.query('DELETE FROM session_refresh_tokens');
    await admin.query('DELETE FROM user_sessions');

    const tokens = await mfaAuth.completeChallenge(
      { challengeToken: await issueChallenge(), code: codes[0] }, META,
    );
    const refreshed = await authService.refresh(tokens.refreshToken, META);

    expect(decode(refreshed.accessToken).amr).toEqual(['pwd', 'mfa']);
  });

  // ── section 10 ────────────────────────────────────────────────────────────────────────────

  it('section 10: reusing the same code is rejected, creates no session, and does not move used_at', async () => {
    const { seed, codes } = await enroll();
    await admin.query('DELETE FROM session_refresh_tokens');
    await admin.query('DELETE FROM user_sessions');

    const code = codes[0];
    await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code }, META);

    const [{ used_at: firstUse }] = await admin.query(`
      SELECT used_at FROM user_mfa_recovery_codes
       WHERE used_at IS NOT NULL AND code_hash <> 'invalidated'`);
    const sessionsAfterFirst = (await sessionRows()).length;

    // Same code, fresh challenge.
    await expect(
      mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code }, META),
    ).rejects.toThrow(UnauthorizedException);

    expect(await usedCodeCount()).toBe(1);
    expect((await sessionRows()).length).toBe(sessionsAfterFirst);

    const [{ used_at: stillFirstUse }] = await admin.query(`
      SELECT used_at FROM user_mfa_recovery_codes
       WHERE used_at IS NOT NULL AND code_hash <> 'invalidated'`);
    expect(new Date(stillFirstUse).toISOString()).toBe(new Date(firstUse).toISOString());

    // And the account is not locked out: another factor still works.
    const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
    const recovered = await mfaAuth.completeChallenge(
      { challengeToken: await issueChallenge(), code: totp(seed, at) }, META,
    );
    expect(decode(recovered.accessToken).amr).toEqual(['pwd', 'otp']);
    expect((await sessionRows()).map((s) => s.mfa_method).sort()).toEqual(['recovery_code', 'totp']);
  });

  it('section 10: a DIFFERENT unused code from the same generation still works', async () => {
    const { codes } = await enroll();
    await admin.query('DELETE FROM session_refresh_tokens');
    await admin.query('DELETE FROM user_sessions');

    await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: codes[0] }, META);
    await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: codes[1] }, META);

    expect(await usedCodeCount()).toBe(2);
    expect((await sessionRows()).map((s) => s.mfa_method)).toEqual(['recovery_code', 'recovery_code']);
  });

  it('accepts the code however the user retypes it: lower case, spaces, or no grouping', async () => {
    const { codes } = await enroll();
    await admin.query('DELETE FROM session_refresh_tokens');
    await admin.query('DELETE FROM user_sessions');

    // A DIFFERENT code per variant, because each one is single-use. Normalisation is the
    // server's job, so a user who retypes from a note in lower case, or with spaces instead of
    // dashes, must still get in.
    const variants = [
      codes[0].toLowerCase(),        // as typed on a phone keyboard
      codes[1].replace(/-/g, ' '),   // spaces instead of dashes
      codes[2].replace(/-/g, ''),    // no grouping at all
    ];

    for (const variant of variants) {
      const tokens = await mfaAuth.completeChallenge(
        { challengeToken: await issueChallenge(), code: variant },
        META,
      );
      expect(decode(tokens.accessToken).amr).toEqual(['pwd', 'mfa']);
    }
    expect(await usedCodeCount()).toBe(3);
  });

  // ── audit evidence now actually lands ─────────────────────────────────────────────────────

  // ── fail-closed audit policy: a mandatory audit failure rolls the whole operation back ─────

  describe('mandatory audit is fail-closed for successful security-state changes', () => {
    /**
     * Forces the mandatory in-transaction audit INSERT to fail, exactly as a privilege or
     * connectivity fault would, while leaving every other statement alone.
     */
    const breakMandatoryAudit = (): jest.SpyInstance => {
      const real = AuditService.prototype.writeInTransaction;
      return jest
        .spyOn(AuditService.prototype, 'writeInTransaction')
        .mockImplementation(async function (this: AuditService) {
          void real;
          throw new Error('simulated audit_log write failure');
        });
    };

    afterEach(() => jest.restoreAllMocks());

    it('A. password-only login: no session is committed when the audit write fails', async () => {
      await admin.query('DELETE FROM session_refresh_tokens');
      await admin.query('DELETE FROM user_sessions');
      const spy = breakMandatoryAudit();

      await expect(
        authService.login(
          { companyName: COMPANY, email: 'analyst@integration-test.local', password: ANALYST_PASSWORD },
          META,
        ),
      ).rejects.toThrow();

      spy.mockRestore();
      // The whole transaction rolled back: an authenticated session with no evidence would be
      // exactly the outcome the policy forbids.
      expect((await sessionRows()).length).toBe(0);
    });

    it('B. TOTP login: no session, and last_used_counter is unchanged', async () => {
      const { seed } = await enroll();
      await admin.query('DELETE FROM session_refresh_tokens');
      await admin.query('DELETE FROM user_sessions');

      const [before] = await admin.query(
        `SELECT last_used_counter FROM user_mfa_factors WHERE user_id = $1 AND status='active'`, [USER]);

      const spy = breakMandatoryAudit();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      await expect(
        mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: totp(seed, at) }, META),
      ).rejects.toThrow();
      spy.mockRestore();

      const [after] = await admin.query(
        `SELECT last_used_counter FROM user_mfa_factors WHERE user_id = $1 AND status='active'`, [USER]);

      expect((await sessionRows()).length).toBe(0);
      // The credential was NOT spent on an authentication that left no record.
      expect(after.last_used_counter).toBe(before.last_used_counter);
    });

    it('C. recovery login: no session, and the recovery code remains unused', async () => {
      const { codes } = await enroll();
      await admin.query('DELETE FROM session_refresh_tokens');
      await admin.query('DELETE FROM user_sessions');

      const spy = breakMandatoryAudit();
      await expect(
        mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: codes[0] }, META),
      ).rejects.toThrow();
      spy.mockRestore();

      expect((await sessionRows()).length).toBe(0);
      // A scarce, permanent credential must not be burned by an audit outage.
      expect(await usedCodeCount()).toBe(0);

      // And it still works once audit is healthy again.
      await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: codes[0] }, META);
      expect(await usedCodeCount()).toBe(1);
    });

    it('D. enrollment confirmation: the factor activation rolls back', async () => {
      const p = await mfa.beginEnrollment({
        userId: USER, organizationId: ORG, accountName: 'admin@integration-test.local',
      });
      const seed = base32Decode(p.manualKey);

      const spy = breakMandatoryAudit();
      await expect(
        mfaAuth.confirmEnrollment(
          { sub: USER, org: ORG, role: 'admin', token_use: TokenUse.User },
          { enrollmentId: p.enrollmentId, code: totp(seed) },
          META,
        ),
      ).rejects.toThrow();
      spy.mockRestore();

      const [row] = await admin.query(
        `SELECT count(*)::int AS active FROM user_mfa_factors WHERE user_id=$1 AND status='active'`, [USER]);
      const [flag] = await admin.query(`SELECT mfa_enabled FROM users WHERE id=$1`, [USER]);
      const [codes] = await admin.query(
        `SELECT count(*)::int AS c FROM user_mfa_recovery_codes WHERE user_id=$1`, [USER]);

      // MFA must NOT be half-enabled: no active factor, no flag, no recovery generation.
      expect(row.active).toBe(0);
      expect(flag.mfa_enabled).toBe(false);
      expect(codes.c).toBe(0);
    });

    it('E. MFA disable: the security-state change rolls back', async () => {
      const { seed } = await enroll();
      const spy = breakMandatoryAudit();
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);

      await expect(
        mfaAuth.disable(
          { sub: USER, org: ORG, role: 'admin', token_use: TokenUse.User },
          { currentPassword: ADMIN_PASSWORD, code: totp(seed, at) },
          META,
        ),
      ).rejects.toThrow();
      spy.mockRestore();

      const [row] = await admin.query(
        `SELECT count(*)::int AS active FROM user_mfa_factors WHERE user_id=$1 AND status='active'`, [USER]);
      const [flag] = await admin.query(`SELECT mfa_enabled FROM users WHERE id=$1`, [USER]);

      // Still protected: an audit outage must not be a way to switch MFA off.
      expect(row.active).toBe(1);
      expect(flag.mfa_enabled).toBe(true);
    });

    it('F. the same operations DO persist their audit row when audit is healthy', async () => {
      const { codes } = await enroll();
      await admin.query('DELETE FROM session_refresh_tokens');
      await admin.query('DELETE FROM user_sessions');

      const [before] = await admin.query(
        `SELECT count(*)::int AS c FROM audit_log WHERE action='auth.login.success'`);
      await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: codes[0] }, META);
      const [after] = await admin.query(
        `SELECT count(*)::int AS c FROM audit_log WHERE action='auth.login.success'`);

      expect(after.c).toBe(before.c + 1);
      expect((await sessionRows()).length).toBe(1);
    });

    it('G. a DENIED authentication stays denied even when its failure audit cannot be written', async () => {
      const { seed } = await enroll();
      await admin.query('DELETE FROM session_refresh_tokens');
      await admin.query('DELETE FROM user_sessions');

      // Break the fire-and-forget path used for failure events.
      const spy = jest
        .spyOn(AuditService.prototype, 'writeAndWait')
        .mockRejectedValue(new Error('simulated audit_log write failure'));

      await expect(
        mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: '000000' }, META),
      ).rejects.toThrow(UnauthorizedException);
      await new Promise((r) => setTimeout(r, 300));
      spy.mockRestore();

      // The denial is preserved. Rolling it back would convert a rejection into a success, which
      // is strictly worse than a missing failure record — the opposite trade from the success path.
      expect((await sessionRows()).length).toBe(0);

      // And the account still works afterwards.
      const at = new Date(Date.now() + TOTP_STEP_SECONDS * 1000);
      await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: totp(seed, at) }, META);
      expect((await sessionRows()).length).toBe(1);
    });

    it('H. the restricted role still has INSERT and still lacks SELECT/UPDATE/DELETE', async () => {
      const [who] = (await restricted.query('SELECT current_user AS role')) as Array<{ role: string }>;
      const [p] = await admin.query(`
        SELECT has_table_privilege($1,'audit_log','INSERT') AS ins,
               has_table_privilege($1,'audit_log','SELECT') AS sel,
               has_table_privilege($1,'audit_log','UPDATE') AS upd,
               has_table_privilege($1,'audit_log','DELETE') AS del`, [who.role]);
      expect([p.ins, p.sel, p.upd, p.del]).toEqual([true, false, false, false]);
    });
  });

  // ── section 12: the stale users.mfa_enabled drift case ────────────────────────────────────

  describe('stale users.mfa_enabled drift (real data from the development database)', () => {
    // manager@integration-test.local carries mfa_enabled = true in the REAL development
    // database, with a NULL legacy secret and — before V034 — no factor table in existence at
    // all. The flag cannot possibly be backed by a factor, and the copy reproduced it faithfully.
    // The flag is deliberately NOT repaired before testing: the point is to prove the ACTIVE
    // FACTOR row is the authority and the flag is decoration.
    const DRIFTED_EMAIL = 'manager@integration-test.local';
    const DRIFT_PASSWORD = 'drift-case-password';
    let driftedUserId: string;

    beforeEach(async () => {
      const [row] = await admin.query('SELECT id, mfa_enabled FROM users WHERE email = $1', [DRIFTED_EMAIL]);
      driftedUserId = row.id as string;

      // A known password on the DISPOSABLE copy only, so the login can actually be attempted.
      // The flag itself is left exactly as the development database has it.
      await admin.query('UPDATE users SET password_hash = $2 WHERE id = $1', [
        driftedUserId,
        await argon2.hash(DRIFT_PASSWORD, { type: argon2.argon2id, memoryCost: 8192, timeCost: 2, parallelism: 1 }),
      ]);
      await admin.query('UPDATE users SET mfa_enabled = true WHERE id = $1', [driftedUserId]);
    });

    it('the flag really is set, and really is unbacked', async () => {
      const [row] = await admin.query(`
        SELECT u.mfa_enabled,
               (SELECT count(*)::int FROM user_mfa_factors f
                 WHERE f.user_id = u.id AND f.status = 'active') AS active_factors
          FROM users u WHERE u.id = $1`, [driftedUserId]);
      expect(row.mfa_enabled).toBe(true);
      expect(row.active_factors).toBe(0);
    });

    it('password login is NOT challenged, because no active factor exists', async () => {
      const result = await authService.login(
        { companyName: COMPANY, email: DRIFTED_EMAIL, password: DRIFT_PASSWORD },
        META,
      );

      // Trusting the flag here would demand a second factor the user cannot possibly produce —
      // a lockout caused purely by stale denormalised state.
      expect(result.outcome).toBe('authenticated');
      if (result.outcome !== 'authenticated') throw new Error('unreachable');
      expect(decode(result.accessToken).amr).toBeUndefined();
    });

    it('the session records password-only assurance', async () => {
      await authService.login(
        { companyName: COMPANY, email: DRIFTED_EMAIL, password: DRIFT_PASSWORD }, META,
      );
      const [row] = await admin.query(
        'SELECT mfa_method FROM user_sessions WHERE user_id = $1 ORDER BY issued_at DESC LIMIT 1',
        [driftedUserId]);
      expect(row.mfa_method).toBeNull();
    });

    it('GET /v1/auth/mfa/status reports enabled=false despite the flag', async () => {
      const status = await mfaAuth.status({
        sub: driftedUserId,
        org: ORG,
        role: 'manager',
        token_use: TokenUse.User,
      });

      // The endpoint reads the ACTIVE FACTOR row, never users.mfa_enabled.
      expect(status).toEqual({ enabled: false });
      expect('factorType' in status).toBe(false);
    });
  });

  it('a recovery login writes its audit trail (regression cover for the RETURNING defect)', async () => {
    const { codes } = await enroll();
    const before = await admin.query(
      `SELECT count(*)::int AS c FROM audit_log WHERE action = 'auth.mfa.recovery_code.used'`);

    await mfaAuth.completeChallenge({ challengeToken: await issueChallenge(), code: codes[0] }, META);
    // Audit writes are fire-and-forget; give them a moment to land.
    await new Promise((r) => setTimeout(r, 400));

    const after = await admin.query(
      `SELECT count(*)::int AS c FROM audit_log WHERE action = 'auth.mfa.recovery_code.used'`);
    expect(after[0].c).toBe(before[0].c + 1);
  });
});
