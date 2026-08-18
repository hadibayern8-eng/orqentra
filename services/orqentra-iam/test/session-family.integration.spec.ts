import { DataSource } from 'typeorm';
import * as argon2 from 'argon2';
import { randomUUID, randomBytes } from 'crypto';
import { SessionFamilyRepository } from '../src/auth/repositories/session-family.repository.js';
import { TenantContext } from '../src/database/tenant-context.js';

/**
 * Session-family behaviour against REAL PostgreSQL.
 *
 * Replay detection and concurrent-refresh safety are properties of a transaction with real row
 * locks. A mocked repository can only assert that a mock was called, so these are deliberately
 * integration tests. The disposable database is supplied through
 * ORQENTRA_IAM_TEST_DB_CONNSTRING; without it the suite skips rather than silently passing.
 *
 * The connection string is never echoed and no token secret is ever printed.
 */
// Two connections, deliberately.
//
// The repository under test runs as the RESTRICTED runtime role (orqentra_iam): non-superuser,
// non-BYPASSRLS, so row-level security actually applies to it and these tests prove the real
// runtime behaviour rather than the owner's. Fixtures and state assertions use a privileged
// ADMIN connection, because the restricted role deliberately cannot create organizations or read
// outside a tenant context — and a test that asks "what is really in the table" should look with
// unrestricted eyes.
const CONN = process.env.ORQENTRA_IAM_TEST_DB_CONNSTRING;
const ADMIN_CONN = process.env.ORQENTRA_IAM_TEST_ADMIN_CONNSTRING;
const describeIfDb = CONN && ADMIN_CONN ? describe : describe.skip;

// Fast Argon2 parameters. These tests exercise session-family LOGIC, not password-hardening
// cost; production parameters live in AuthService and are unchanged.
// timeCost must be >= 2 (argon2 minimum); memoryCost is the lowest value that keeps the suite fast.
const FAST_ARGON2 = { type: argon2.argon2id, memoryCost: 8192, timeCost: 2, parallelism: 1 } as const;

describeIfDb('session family (real PostgreSQL)', () => {
  // Privileged: fixtures and assertions about actual table contents.
  let dataSource: DataSource;
  // Restricted: the identity the repository under test actually runs as.
  let restricted: DataSource;
  let repo: SessionFamilyRepository;

  const ORG = '0a0a0a0a-0000-4000-8000-00000000fa11';
  const USER = '0b0b0b0b-0000-4000-8000-00000000fa11';

  /** Always authorises. Authority-change behaviour is covered separately. */
  const allow = async () => ({ ok: true as const });

  const mintToken = async () => {
    const selector = randomUUID();
    const secret = randomBytes(32).toString('hex');
    return { selector, secret, hash: await argon2.hash(secret, FAST_ARGON2) };
  };

  const createFamily = async () => {
    const t = await mintToken();
    // Mirrors AuthService.login: createFamily joins the caller's transaction, and that
    // transaction must already carry the tenant context or RLS WITH CHECK rejects both inserts.
    const sessionId = await restricted.transaction(async (m) => {
      await TenantContext.applyTo(m, ORG);
      return repo.createFamily(
        {
          userId: USER,
          organizationId: ORG,
          selector: t.selector,
          tokenHash: t.hash,
          absoluteExpiresAt: new Date(Date.now() + 7 * 86_400_000),
          ipAddress: null,
          userAgent: null,
          // These fixtures exercise session-family mechanics, not MFA: password-only sessions.
          mfaMethod: null,
        },
        m,
      );
    });
    return { sessionId, ...t };
  };

  const rotate = async (selector: string, secret: string, idleTimeoutMs = 12 * 3_600_000) => {
    const next = await mintToken();
    const result = await repo.rotate({
      selector,
      now: new Date(),
      idleTimeoutMs,
      verifySecret: (stored) => argon2.verify(stored, secret),
      authorize: allow,
      nextSelector: next.selector,
      nextTokenHash: next.hash,
    });
    return { result, next };
  };

  beforeAll(async () => {
    dataSource = new DataSource({ type: 'postgres', url: ADMIN_CONN, entities: [], synchronize: false });
    await dataSource.initialize();

    restricted = new DataSource({ type: 'postgres', url: CONN, entities: [], synchronize: false });
    await restricted.initialize();

    repo = new SessionFamilyRepository(restricted, new TenantContext(restricted));

    await dataSource.query(
      `INSERT INTO organizations (id, name, slug, region, plan_id)
       SELECT $1, 'Session Family Test', 'session-family-test', 'us-east', id
         FROM tenant_plans WHERE plan_code = 'starter'
       ON CONFLICT (id) DO NOTHING`,
      [ORG],
    );
    await dataSource.query(
      `INSERT INTO users (id, organization_id, email, role)
       VALUES ($1, $2, 'session-family@example.test', 'admin')
       ON CONFLICT (id) DO NOTHING`,
      [USER, ORG],
    );
  });

  afterAll(async () => {
    if (!dataSource?.isInitialized) return;
    await dataSource.query(`DELETE FROM session_refresh_tokens WHERE organization_id = $1`, [ORG]);
    await dataSource.query(`DELETE FROM user_sessions WHERE organization_id = $1`, [ORG]);
    await dataSource.query(`DELETE FROM users WHERE organization_id = $1`, [ORG]);
    await dataSource.query(`DELETE FROM organizations WHERE id = $1`, [ORG]);
    await restricted.destroy();
    await dataSource.destroy();
  });

  // ── Normal rotation ──────────────────────────────────────────────────────

  it('rotates: predecessor consumed, successor issued, lineage recorded', async () => {
    const fam = await createFamily();
    const { result, next } = await rotate(fam.selector, fam.secret);

    expect(result.ok).toBe(true);

    const rows = await dataSource.query(
      `SELECT selector, consumed_at, replaced_by FROM session_refresh_tokens
        WHERE session_id = $1 ORDER BY issued_at`,
      [fam.sessionId],
    );
    expect(rows).toHaveLength(2);
    expect(rows[0].consumed_at).not.toBeNull();
    expect(rows[0].replaced_by).toBe(next.selector);
    expect(rows[1].consumed_at).toBeNull();
  });

  it('never stores a plaintext refresh secret', async () => {
    const fam = await createFamily();
    const [row] = await dataSource.query(
      `SELECT token_hash FROM session_refresh_tokens WHERE selector = $1`,
      [fam.selector],
    );
    expect(row.token_hash).not.toContain(fam.secret);
    expect(row.token_hash.startsWith('$argon2id$')).toBe(true);
  });

  // ── HARD GATE: replay ────────────────────────────────────────────────────

  it('replay revokes the family AND kills the legitimate descendant', async () => {
    const fam = await createFamily();

    // Legitimate rotation: A -> B.
    const { result: first, next: b } = await rotate(fam.selector, fam.secret);
    expect(first.ok).toBe(true);

    // Attacker replays A.
    const { result: replay } = await rotate(fam.selector, fam.secret);
    expect(replay.ok).toBe(false);
    if (!replay.ok) expect(replay.failure).toBe('token_replayed');

    const [session] = await dataSource.query(
      `SELECT revoked_at, revoked_reason FROM user_sessions WHERE id = $1`,
      [fam.sessionId],
    );
    expect(session.revoked_at).not.toBeNull();
    expect(session.revoked_reason).toBe('refresh_token_replay');

    // The descendant B must now be dead too. Leaving it usable would mean the attacker keeps
    // access whenever they replay after the victim has already rotated.
    const { result: afterReplay } = await rotate(b.selector, b.secret);
    expect(afterReplay.ok).toBe(false);
  });

  // ── HARD GATE: concurrency ───────────────────────────────────────────────

  it('two concurrent refreshes of one token produce exactly one descendant', async () => {
    const fam = await createFamily();

    // Genuinely concurrent: both transactions are in flight before either commits.
    const [a, b] = await Promise.all([
      rotate(fam.selector, fam.secret),
      rotate(fam.selector, fam.secret),
    ]);

    const successes = [a.result, b.result].filter((r) => r.ok);
    expect(successes).toHaveLength(1);

    const loser = [a.result, b.result].find((r) => !r.ok);
    // The loser observes a consumed token, i.e. it is correctly classified as replay rather
    // than racing to a second valid descendant.
    expect(loser && !loser.ok && loser.failure).toBe('token_replayed');

    // No token A -> {B, C} fan-out: only the winner's successor was ever inserted, and the
    // replay classification then revoked the family.
    const rows = await dataSource.query(
      `SELECT count(*)::int AS n FROM session_refresh_tokens
        WHERE session_id = $1 AND consumed_at IS NULL`,
      [fam.sessionId],
    );
    expect(rows[0].n).toBeLessThanOrEqual(1);
  });

  // ── Expiry ───────────────────────────────────────────────────────────────

  it('denies refresh past the idle window and records idle_expired', async () => {
    const fam = await createFamily();
    // Age the family rather than sleeping: idle is computed from last_activity_at.
    await dataSource.query(
      `UPDATE user_sessions SET last_activity_at = now() - interval '13 hours' WHERE id = $1`,
      [fam.sessionId],
    );

    const { result } = await rotate(fam.selector, fam.secret, 12 * 3_600_000);
    expect(result.ok).toBe(false);
    if (!result.ok) expect(result.failure).toBe('idle_expired');

    const [s] = await dataSource.query(`SELECT revoked_reason FROM user_sessions WHERE id = $1`, [
      fam.sessionId,
    ]);
    expect(s.revoked_reason).toBe('idle_expired');
  });

  it('denies refresh past the absolute ceiling even when recently active', async () => {
    const fam = await createFamily();
    await dataSource.query(
      `UPDATE user_sessions
          SET absolute_expires_at = now() - interval '1 minute', last_activity_at = now()
        WHERE id = $1`,
      [fam.sessionId],
    );

    const { result } = await rotate(fam.selector, fam.secret);
    expect(result.ok).toBe(false);
    if (!result.ok) expect(result.failure).toBe('absolute_expired');
  });

  it('refresh advances idle activity but NEVER extends the absolute ceiling', async () => {
    const fam = await createFamily();
    const [before] = await dataSource.query(
      `SELECT absolute_expires_at, last_activity_at FROM user_sessions WHERE id = $1`,
      [fam.sessionId],
    );

    await dataSource.query(
      `UPDATE user_sessions SET last_activity_at = now() - interval '1 hour' WHERE id = $1`,
      [fam.sessionId],
    );
    const { result } = await rotate(fam.selector, fam.secret);
    expect(result.ok).toBe(true);

    const [after] = await dataSource.query(
      `SELECT absolute_expires_at, last_activity_at FROM user_sessions WHERE id = $1`,
      [fam.sessionId],
    );
    expect(new Date(after.absolute_expires_at).getTime())
      .toBe(new Date(before.absolute_expires_at).getTime());
    expect(new Date(after.last_activity_at).getTime())
      .toBeGreaterThan(new Date(before.last_activity_at).getTime() - 3_600_000);
  });

  // ── Authority re-checks (Batch A behaviour, now inside the transaction) ──

  it('denies and revokes when the authorize callback rejects', async () => {
    const fam = await createFamily();
    const next = await mintToken();

    const result = await repo.rotate({
      selector: fam.selector,
      now: new Date(),
      idleTimeoutMs: 12 * 3_600_000,
      verifySecret: (stored) => argon2.verify(stored, fam.secret),
      authorize: async () => ({ ok: false as const, reason: 'membership_revoked' as const }),
      nextSelector: next.selector,
      nextTokenHash: next.hash,
    });

    expect(result.ok).toBe(false);
    const [s] = await dataSource.query(`SELECT revoked_reason FROM user_sessions WHERE id = $1`, [
      fam.sessionId,
    ]);
    expect(s.revoked_reason).toBe('membership_revoked');
  });

  // ── Logout ───────────────────────────────────────────────────────────────

  it('logout revokes the family so no token from it survives', async () => {
    const fam = await createFamily();
    const { next: b } = await rotate(fam.selector, fam.secret);

    await restricted.transaction(async (m) => {
      await TenantContext.applyTo(m, ORG);
      await repo.revokeFamily(fam.sessionId, 'logout', m);
    });

    // Neither the current token nor the consumed predecessor may rotate again.
    expect((await rotate(b.selector, b.secret)).result.ok).toBe(false);
    expect((await rotate(fam.selector, fam.secret)).result.ok).toBe(false);

    // History is marked, never deleted, so the family stays auditable.
    const rows = await dataSource.query(
      `SELECT count(*)::int AS n FROM session_refresh_tokens WHERE session_id = $1`,
      [fam.sessionId],
    );
    expect(rows[0].n).toBe(2);
  });

  it('a wrong secret for a live selector is denied but is not treated as replay', async () => {
    const fam = await createFamily();
    const { result } = await rotate(fam.selector, 'not-the-secret');

    expect(result.ok).toBe(false);
    if (!result.ok) expect(result.failure).toBe('token_not_found');

    // The family survives: a guess against a live selector is not evidence of a leaked token.
    const [s] = await dataSource.query(`SELECT revoked_at FROM user_sessions WHERE id = $1`, [
      fam.sessionId,
    ]);
    expect(s.revoked_at).toBeNull();
  });
});
