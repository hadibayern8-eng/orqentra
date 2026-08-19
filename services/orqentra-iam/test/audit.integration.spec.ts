import { DataSource } from 'typeorm';
import { AuditService } from '../src/audit/audit.service.js';
import { TenantContext } from '../src/database/tenant-context.js';
import { AuditLogEntity } from '../src/audit/audit-log.entity.js';
import { UserEntity } from '../src/users/entities/user.entity.js';
import { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';
import { OrganizationMembershipEntity } from '../src/memberships/entities/organization-membership.entity.js';
import { UserSessionEntity } from '../src/auth/entities/user-session.entity.js';
import { SessionRefreshTokenEntity } from '../src/auth/entities/session-refresh-token.entity.js';
import { UserMfaFactorEntity } from '../src/mfa/entities/user-mfa-factor.entity.js';
import { UserMfaRecoveryCodeEntity } from '../src/mfa/entities/user-mfa-recovery-code.entity.js';
import { assertNotManualSmokeDatabase } from './support/manual-smoke-guard.js';
import { ensureFixtures } from './support/fixtures.js';

/**
 * AUDIT PERSISTENCE against real PostgreSQL as the real restricted runtime role.
 *
 * <h3>Why this suite exists</h3>
 * <p>
 * Audit writes failed silently for an entire batch. `AuditLogEntity` has a generated primary key
 * and a `@CreateDateColumn`, so TypeORM's `save()` emitted `INSERT ... RETURNING "id",
 * "created_at"`; RETURNING requires SELECT privilege on those columns, and `orqentra_iam` holds
 * INSERT and nothing else on `audit_log` by design. Every write raised "permission denied" into a
 * catch() that swallowed it.
 * </p>
 *
 * <p>
 * No mocked repository could have caught that: the mock returns whatever the author expects, and
 * the privilege boundary only exists in the database. These tests therefore run as the ACTUAL
 * restricted role against a disposable V034 database.
 * </p>
 */

const CONN = process.env.ORQENTRA_IAM_TEST_DB_CONNSTRING;
const ADMIN_CONN = process.env.ORQENTRA_IAM_TEST_ADMIN_CONNSTRING;
const describeIfDb = CONN && ADMIN_CONN ? describe : describe.skip;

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

describeIfDb('audit persistence (real PostgreSQL, restricted role)', () => {
  jest.setTimeout(60_000);

  let restricted: DataSource;
  let admin: DataSource;
  let audit: AuditService;
  /**
   * The role the RESTRICTED connection is actually running as.
   *
   * Read from the connection rather than hardcoded: the disposable-database harness grants to a
   * substituted role name so it never touches the live `orqentra_iam` role, and a literal name
   * here asserted about a role the tests were not using.
   */
  let runtimeRole: string;

  const ORG = '00000000-0000-0000-0000-000000000001';
  const USER = '10000000-0000-0000-0000-000000000001';

  beforeAll(async () => {
    restricted = await new DataSource({
      type: 'postgres', url: CONN, entities: ENTITIES, synchronize: false, logging: false,
    }).initialize();
    admin = await new DataSource({
      type: 'postgres', url: ADMIN_CONN, entities: ENTITIES, synchronize: false, logging: false,
    }).initialize();


    // Structural refusal: these suites reset MFA state and overwrite fixture passwords, which
    // would destroy an operator's hand-driven browser session. Asks PostgreSQL what it is
    // actually attached to rather than trusting the connection string.
    await assertNotManualSmokeDatabase(admin);
    await assertNotManualSmokeDatabase(restricted);

    const [who] = (await restricted.query('SELECT current_user AS role')) as Array<{ role: string }>;
    runtimeRole = who.role;

    audit = new AuditService(new TenantContext(restricted));

    // Self-provisioning. The automated disposable database may be a FRESH migration chain rather
    // than a copy of development, so the suite cannot assume the development seed users exist.
    await ensureFixtures(admin, ORG, USER);
  });

  afterAll(async () => {
    await restricted?.destroy().catch(() => undefined);
    await admin?.destroy().catch(() => undefined);
  });

  /** Reads the trail with UNRESTRICTED eyes — the runtime role deliberately cannot. */
  const rowsFor = async (action: string): Promise<Array<Record<string, unknown>>> =>
    admin.query(`SELECT * FROM audit_log WHERE action = $1 ORDER BY created_at DESC`, [action]);

  const countFor = async (action: string): Promise<number> => {
    const [r] = await admin.query(`SELECT count(*)::int AS c FROM audit_log WHERE action = $1`, [action]);
    return r.c as number;
  };

  // ── the privilege posture that caused the defect ──────────────────────────────────────────

  describe('privilege posture (section 16 target)', () => {
    const privilege = async (type: string): Promise<boolean> => {
      const [r] = await admin.query(
        `SELECT has_table_privilege($1, 'audit_log', $2) AS ok`, [runtimeRole, type]);
      return r.ok as boolean;
    };

    it('INSERT = YES', async () => expect(await privilege('INSERT')).toBe(true));
    it('SELECT = NO', async () => expect(await privilege('SELECT')).toBe(false));
    it('UPDATE = NO', async () => expect(await privilege('UPDATE')).toBe(false));
    it('DELETE = NO', async () => expect(await privilege('DELETE')).toBe(false));

    it('the runtime role genuinely cannot read the trail it writes', async () => {
      // Immutability and non-readability enforced by privilege, not convention.
      await expect(restricted.query('SELECT count(*) FROM audit_log')).rejects.toThrow(
        /permission denied/i,
      );
    });
  });

  // ── the regression itself ─────────────────────────────────────────────────────────────────

  describe('the RETURNING regression', () => {
    it('a bare INSERT succeeds as the restricted role', async () => {
      await expect(
        restricted.transaction(async (m) => {
          await TenantContext.applyTo(m, ORG);
          await m.query(
            `INSERT INTO audit_log (organization_id, action, resource_type, resource_id)
             VALUES ($1,'audit.probe.plain','user','probe')`, [ORG]);
        }),
      ).resolves.not.toThrow();
    });

    it('the SAME INSERT with RETURNING is denied — the exact defect', async () => {
      // This is what repository.save() emitted, and why every audit write failed.
      await expect(
        restricted.transaction(async (m) => {
          await TenantContext.applyTo(m, ORG);
          await m.query(
            `INSERT INTO audit_log (organization_id, action, resource_type, resource_id)
             VALUES ($1,'audit.probe.returning','user','probe') RETURNING id`, [ORG]);
        }),
      ).rejects.toThrow(/permission denied/i);
    });

    it('AuditService issues no RETURNING clause, and the write lands', async () => {
      // Captures the SQL that actually reaches PostgreSQL rather than trusting an API name —
      // section 2 is explicit that the generated SQL must be proven, not assumed.
      const statements: string[] = [];
      const logged = new DataSource({
        type: 'postgres',
        url: CONN,
        entities: ENTITIES,
        synchronize: false,
        logging: ['query'],
        logger: {
          logQuery: (query: string) => void statements.push(query),
          logQueryError: () => undefined,
          logQuerySlow: () => undefined,
          logSchemaBuild: () => undefined,
          logMigration: () => undefined,
          log: () => undefined,
        } as never,
      });
      await logged.initialize();

      try {
        const loggedAudit = new AuditService(new TenantContext(logged));
        const before = await countFor('auth.login.success');

        await loggedAudit.writeAndWait({
          organizationId: ORG, action: 'auth.login.success',
          resourceType: 'user', resourceId: USER, actorUserId: USER,
        });

        const inserts = statements.filter((s) => /INSERT INTO audit_log/i.test(s));
        expect(inserts.length).toBeGreaterThan(0);
        for (const sql of inserts) expect(sql).not.toMatch(/RETURNING/i);

        // And it genuinely persisted, as the restricted role.
        expect(await countFor('auth.login.success')).toBe(before + 1);
      } finally {
        await logged.destroy();
      }
    });
  });

  // ── every event the MFA work emits must actually persist ──────────────────────────────────

  describe('MFA and authentication events persist', () => {
    it.each([
      ['auth.login.success', 'user'],
      ['auth.mfa.enroll.started', 'mfa_factor'],
      ['auth.mfa.enroll.confirmed', 'mfa_factor'],
      ['auth.mfa.challenge.issued', 'user'],
      ['auth.mfa.challenge.succeeded', 'user'],
      ['auth.mfa.challenge.failed', 'user'],
      ['auth.mfa.recovery_code.used', 'user'],
      ['auth.mfa.recovery_codes.regenerated', 'user'],
      ['auth.mfa.disabled', 'user'],
      ['auth.mfa.sessions_revoked', 'user'],
    ])('%s inserts a row', async (action, resourceType) => {
      const before = await countFor(action);
      await audit.writeAndWait({
        organizationId: ORG,
        action: action as never,
        resourceType,
        resourceId: USER,
        actorUserId: USER,
        ipAddress: '198.51.100.7',
        changes: { reason: 'integration_probe' },
      });
      expect(await countFor(action)).toBe(before + 1);
    });

    it('persists the jsonb changes payload intact', async () => {
      await audit.writeAndWait({
        organizationId: ORG, action: 'auth.login.success',
        resourceType: 'user', resourceId: USER,
        changes: { second_factor: 'recovery_code', nested: { ok: true } },
      });

      const [row] = await rowsFor('auth.login.success');
      // Round-trips as an object, not a string: the ::jsonb cast preserved the typing that made
      // save() attractive in the first place.
      expect(row.changes).toEqual({ second_factor: 'recovery_code', nested: { ok: true } });
    });

    it('accepts a null changes payload without writing the JSON literal "null"', async () => {
      await audit.writeAndWait({
        organizationId: ORG, action: 'auth.logout', resourceType: 'session', resourceId: 'sess',
      });
      const [row] = await rowsFor('auth.logout');
      expect(row.changes).toBeNull();
    });

    it('fills id and created_at from database defaults', async () => {
      await audit.writeAndWait({
        organizationId: ORG, action: 'auth.token.refreshed', resourceType: 'session', resourceId: 's',
      });
      const [row] = await rowsFor('auth.token.refreshed');
      // Nothing needed the generated id back, which is exactly why no RETURNING is required.
      expect(row.id).toMatch(/^[0-9a-f-]{36}$/);
      expect(row.created_at).toBeInstanceOf(Date);
    });
  });

  // ── failure-path evidence survives a rolled-back authentication ───────────────────────────

  describe('failure-path audit independence', () => {
    it('evidence of a REFUSED login survives the caller transaction rolling back', async () => {
      const before = await countFor('auth.login.failure');

      // The audit write runs in its own transaction, so a caller that throws afterwards cannot
      // take the evidence with it. A denial that leaves no trace is the outcome to avoid.
      await audit.writeAndWait({
        organizationId: ORG, action: 'auth.login.failure',
        resourceType: 'user', resourceId: USER, changes: { reason: 'wrong_password' },
      });

      await restricted
        .transaction(async (m) => {
          await TenantContext.applyTo(m, ORG);
          throw new Error('caller aborts after the audit write');
        })
        .catch(() => undefined);

      expect(await countFor('auth.login.failure')).toBe(before + 1);
    });
  });

  // ── failure visibility ────────────────────────────────────────────────────────────────────

  describe('failure is never silent', () => {
    it('counts and logs a failed write instead of swallowing it', async () => {
      const logged: string[] = [];
      const errorSpy = jest
        .spyOn((audit as unknown as { logger: { error: (m: string) => void } }).logger, 'error')
        .mockImplementation((m: string) => void logged.push(m));

      const before = audit.failedWriteCount;
      // An organization id that violates the uuid column type forces a genuine write failure.
      audit.write({
        organizationId: 'not-a-uuid', action: 'auth.login.success',
        resourceType: 'user', resourceId: USER,
      });
      await new Promise((r) => setTimeout(r, 300));

      expect(audit.failedWriteCount).toBe(before + 1);
      expect(logged.join('\n')).toContain('AUDIT_WRITE_FAILED');
      errorSpy.mockRestore();
    });

    it('the failure log carries no payload, resource id or driver message', async () => {
      const logged: string[] = [];
      const errorSpy = jest
        .spyOn((audit as unknown as { logger: { error: (m: string) => void } }).logger, 'error')
        .mockImplementation((m: string) => void logged.push(m));

      audit.write({
        organizationId: 'not-a-uuid', action: 'auth.login.success',
        resourceType: 'user', resourceId: 'secret-user@example.test',
        changes: { reason: 'wrong_password', sensitive: 'must-not-appear' },
      });
      await new Promise((r) => setTimeout(r, 300));

      const line = logged.join('\n');
      expect(line).not.toContain('secret-user@example.test');
      expect(line).not.toContain('must-not-appear');
      // A driver error message can echo statement text, so only the error TYPE is reported.
      expect(line).not.toMatch(/INSERT INTO/i);
      errorSpy.mockRestore();
    });
  });

  // ── no secrets in the trail ───────────────────────────────────────────────────────────────

  describe('the trail contains no secret material', () => {
    it('no audit row carries secret MATERIAL', async () => {
      // Deliberately targets secret VALUES, not vocabulary.
      //
      // A first version of this searched for the words "password", "token" and "secret" anywhere
      // in the payload and flagged 14 rows — every one of them a fixed reason code such as
      // {"reason":"wrong_password"} or {"reason":"token_replayed"}. Those terms are precisely the
      // controlled vocabulary the design requires, so matching on them tests nothing except that
      // English words share substrings. What must never appear is the material itself.
      const [row] = await admin.query(`
        SELECT count(*)::int AS c FROM audit_log
         WHERE changes::text ~ 'otpauth://'
            OR changes::text ~ 'vault:v[0-9]:'
            OR changes::text ~ 'eyJ[A-Za-z0-9_-]{20,}'
            -- a JSON KEY actually named for a credential, rather than a word inside a value
            OR changes::text ~* '"(password|currentPassword|secret|seed|challengeToken|recoveryCode|code)"\\s*:'
            -- long opaque runs: token, seed or digest shaped
            OR changes::text ~ '[A-Za-z0-9_-]{40,}'
            OR resource_id ~ '(otpauth://|vault:v[0-9]:|eyJ[A-Za-z0-9_-]{20,})'`);
      expect(row.c).toBe(0);
    });

    it('the reason vocabulary IS present, confirming the scan is not vacuous', async () => {
      // Guards the test above: if the trail were empty, or reasons were being stripped, the
      // secret scan would pass for the wrong reason.
      const [row] = await admin.query(`
        SELECT count(*)::int AS c FROM audit_log WHERE changes ? 'reason'`);
      expect(row.c).toBeGreaterThan(0);
    });
  });
});
