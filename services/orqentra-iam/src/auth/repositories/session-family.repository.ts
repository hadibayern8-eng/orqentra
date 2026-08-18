import { Injectable } from '@nestjs/common';
import { InjectDataSource } from '@nestjs/typeorm';
import { DataSource, EntityManager } from 'typeorm';
import type { SessionRevocationReason } from '../entities/user-session.entity.js';
import { TenantContext } from '../../database/tenant-context.js';
import type { MfaMethod } from '../../mfa/mfa-assurance.js';

export interface SessionFamilyRow {
  sessionId: string;
  userId: string;
  organizationId: string;
  absoluteExpiresAt: Date;
  lastActivityAt: Date;
  revokedAt: Date | null;
  /**
   * How this session was ORIGINALLY authenticated. Read from the session row so refresh reports
   * truthful assurance rather than recomputing it from the user's current factor.
   */
  mfaMethod: MfaMethod | null;
}

export interface RefreshTokenRow {
  selector: string;
  sessionId: string;
  organizationId: string;
  tokenHash: string;
  consumedAt: Date | null;
  revokedAt: Date | null;
}

/** Why a rotation attempt failed. The caller maps every one of these to the same 401. */
export type RotationFailure =
  | 'token_not_found'
  | 'token_replayed'
  | 'token_revoked'
  | 'session_revoked'
  | 'idle_expired'
  | 'absolute_expired';

/**
 * Owns every multi-statement session-family operation, so that the security-critical ones happen
 * inside a single transaction with the right row locks.
 *
 * The previous model did `revoke(old)` then `create(new)` as two independent statements. Two
 * concurrent refreshes could both read the same live session, both pass verification, and both
 * create a successor — producing two valid descendants from one token. Everything here is built
 * to make that impossible.
 */
@Injectable()
export class SessionFamilyRepository {
  constructor(
    @InjectDataSource() private readonly dataSource: DataSource,
    private readonly tenantContext: TenantContext,
  ) {}

  /**
   * Loads a refresh token and its family, taking a row lock on the token.
   *
   * `FOR UPDATE` on the token row is the serialization point: concurrent refreshes presenting
   * the same selector queue behind each other, so the second one observes `consumed_at` already
   * set by the first and is correctly classified as a replay rather than racing it.
   */
  private async lockToken(
    manager: EntityManager,
    selector: string,
  ): Promise<{ token: RefreshTokenRow; family: SessionFamilyRow } | null> {
    const rows: Array<Record<string, unknown>> = await manager.query(
      `SELECT t.selector, t.session_id, t.organization_id, t.token_hash,
              t.consumed_at, t.revoked_at,
              s.user_id, s.absolute_expires_at, s.last_activity_at,
              s.mfa_method, s.revoked_at AS session_revoked_at
         FROM session_refresh_tokens t
         JOIN user_sessions s ON s.id = t.session_id
        WHERE t.selector = $1
          FOR UPDATE OF t`,
      [selector],
    );
    if (rows.length === 0) return null;

    const r = rows[0];
    return {
      token: {
        selector: r.selector as string,
        sessionId: r.session_id as string,
        organizationId: r.organization_id as string,
        tokenHash: r.token_hash as string,
        consumedAt: (r.consumed_at as Date | null) ?? null,
        revokedAt: (r.revoked_at as Date | null) ?? null,
      },
      family: {
        sessionId: r.session_id as string,
        userId: r.user_id as string,
        organizationId: r.organization_id as string,
        absoluteExpiresAt: r.absolute_expires_at as Date,
        lastActivityAt: r.last_activity_at as Date,
        mfaMethod: (r.mfa_method as MfaMethod | null) ?? null,
        revokedAt: (r.session_revoked_at as Date | null) ?? null,
      },
    };
  }

  /**
   * Revokes an entire session family and every token in it.
   *
   * Used for logout and — critically — for replay. After a replay the legitimate descendant is
   * revoked too. That is deliberate: once a token has demonstrably leaked, the attacker may hold
   * the newer one, so the only safe outcome is to end the session and force re-authentication.
   */
  async revokeFamily(
    sessionId: string,
    reason: SessionRevocationReason,
    manager: EntityManager,
  ): Promise<void> {
    const run = async (m: EntityManager): Promise<void> => {
      await m.query(
        `UPDATE user_sessions
            SET revoked_at = COALESCE(revoked_at, now()),
                revoked_reason = COALESCE(revoked_reason, $2)
          WHERE id = $1`,
        [sessionId, reason],
      );
      // History rows are never deleted — only marked — so the chain stays auditable.
      await m.query(
        `UPDATE session_refresh_tokens
            SET revoked_at = COALESCE(revoked_at, now())
          WHERE session_id = $1 AND revoked_at IS NULL`,
        [sessionId],
      );
    };
    // Always the caller's transaction now: both statements are under RLS, so they must run on the
    // connection that has already declared the tenant.
    return run(manager);
  }

  /**
   * Loads a token for logout, including its hash so the caller can verify the secret.
   *
   * Accepts consumed and revoked tokens on purpose: logging out with a token that was already
   * rotated should still revoke the family rather than silently doing nothing. It deliberately
   * does NOT treat a consumed token as replay — logout is not an attempt to obtain new
   * credentials, and revoking the family is what the caller asked for anyway.
   */
  async findTokenForLogout(
    selector: string,
    manager: EntityManager,
  ): Promise<RefreshTokenRow | null> {
    const rows: Array<Record<string, unknown>> = await manager.query(
      `SELECT selector, session_id, organization_id, token_hash, consumed_at, revoked_at
         FROM session_refresh_tokens
        WHERE selector = $1`,
      [selector],
    );
    if (rows.length === 0) return null;
    const r = rows[0];
    return {
      selector: r.selector as string,
      sessionId: r.session_id as string,
      organizationId: r.organization_id as string,
      tokenHash: r.token_hash as string,
      consumedAt: (r.consumed_at as Date | null) ?? null,
      revokedAt: (r.revoked_at as Date | null) ?? null,
    };
  }

  /**
   * Creates the family root plus its first refresh token, atomically.
   *
   * Takes the caller's EntityManager rather than opening its own transaction: login already runs
   * inside one that has declared the tenant, and both inserts are under RLS WITH CHECK. The
   * bootstrap index row is written by an AFTER INSERT trigger on session_refresh_tokens, so it
   * shares this transaction by construction — a committed token can never lack its mapping.
   */
  async createFamily(
    input: {
      userId: string;
      organizationId: string;
      selector: string;
      tokenHash: string;
      absoluteExpiresAt: Date;
      ipAddress: string | null;
      userAgent: string | null;
      /**
       * How this session was authenticated. REQUIRED and not optional: an implicit default would
       * let a new call site silently record an MFA session as password-only, and the resulting
       * token would understate assurance for the whole life of the family.
       */
      mfaMethod: MfaMethod | null;
    },
    manager: EntityManager,
  ): Promise<string> {
    const run = async (m: EntityManager): Promise<string> => {
      const inserted: Array<{ id: string }> = await m.query(
        `INSERT INTO user_sessions
           (user_id, organization_id, expires_at, absolute_expires_at, last_activity_at,
            ip_address, user_agent, mfa_method)
         VALUES ($1, $2, $3, $3, now(), $4, $5, $6)
         RETURNING id`,
        [
          input.userId,
          input.organizationId,
          input.absoluteExpiresAt,
          input.ipAddress,
          input.userAgent,
          input.mfaMethod,
        ],
      );
      const sessionId = inserted[0].id;

      await m.query(
        `INSERT INTO session_refresh_tokens
           (selector, session_id, organization_id, token_hash, issued_at)
         VALUES ($1, $2, $3, $4, now())`,
        [input.selector, sessionId, input.organizationId, input.tokenHash],
      );

      return sessionId;
    };

    return run(manager);
  }

  /**
   * The atomic rotation. Everything from locating the token to appending its successor happens
   * in one transaction, so there is no window in which two callers can both succeed.
   *
   * `verify` and `authorize` are injected callbacks rather than inlined so that Argon2
   * verification and the membership/account re-check run inside the same transaction while
   * keeping this repository free of policy. Returning a failure code rather than throwing lets
   * the caller decide the audit event and the (uniform) HTTP response.
   */
  async rotate(input: {
    selector: string;
    now: Date;
    idleTimeoutMs: number;
    verifySecret: (storedHash: string) => Promise<boolean>;
    authorize: (
      family: SessionFamilyRow,
      manager: EntityManager,
    ) => Promise<{ ok: true } | { ok: false; reason: SessionRevocationReason }>;
    nextSelector: string;
    nextTokenHash: string;
  }): Promise<
    | { ok: true; family: SessionFamilyRow }
    | { ok: false; failure: RotationFailure; sessionId?: string; organizationId?: string }
  > {
    // BOOTSTRAP. The refresh cookie carries a selector and nothing else, so the organization must
    // be resolved before the transaction can declare a tenant — otherwise row-level security hides
    // the very row this is looking for. Routing only: every check below still runs, and the
    // resolved value is used solely to choose the RLS context.
    //
    // An unknown selector resolves to null and is reported as token_not_found, exactly as a wrong
    // secret is, so the caller cannot use timing or status to learn which organization a selector
    // belongs to — or whether it exists at all.
    const organizationId = await this.tenantContext.resolveSelectorOrganization(input.selector);
    if (!organizationId) return { ok: false as const, failure: 'token_not_found' as const };

    return this.dataSource.transaction(async (m) => {
      await TenantContext.applyTo(m, organizationId);

      // If the mapping pointed somewhere the token is not, this finds nothing and the request is
      // denied. The bootstrap value can misdirect the lookup; it can never widen it.
      const found = await this.lockToken(m, input.selector);
      if (!found) return { ok: false as const, failure: 'token_not_found' as const };

      const { token, family } = found;

      // REPLAY. Checked before signature verification of the secret, because a consumed token
      // is a security event regardless of whether the presenter also holds the secret — and
      // checked before expiry so a leaked-then-expired token still revokes the family.
      if (token.consumedAt !== null) {
        await this.revokeFamily(family.sessionId, 'refresh_token_replay', m);
        return { ok: false as const, failure: 'token_replayed' as const, sessionId: family.sessionId, organizationId: family.organizationId };
      }

      if (token.revokedAt !== null) {
        return { ok: false as const, failure: 'token_revoked' as const, sessionId: family.sessionId, organizationId: family.organizationId };
      }
      if (family.revokedAt !== null) {
        return { ok: false as const, failure: 'session_revoked' as const, sessionId: family.sessionId, organizationId: family.organizationId };
      }

      // Absolute first: it is the ceiling a refresh can never move.
      if (family.absoluteExpiresAt.getTime() <= input.now.getTime()) {
        await this.revokeFamily(family.sessionId, 'absolute_expired', m);
        return { ok: false as const, failure: 'absolute_expired' as const, sessionId: family.sessionId, organizationId: family.organizationId };
      }
      if (input.now.getTime() - family.lastActivityAt.getTime() > input.idleTimeoutMs) {
        await this.revokeFamily(family.sessionId, 'idle_expired', m);
        return { ok: false as const, failure: 'idle_expired' as const, sessionId: family.sessionId, organizationId: family.organizationId };
      }

      // Wrong secret for a real selector. Not treated as replay: the token was never consumed,
      // so this is a guess against a live selector, not reuse of an issued credential.
      if (!(await input.verifySecret(token.tokenHash))) {
        return { ok: false as const, failure: 'token_not_found' as const, sessionId: family.sessionId, organizationId: family.organizationId };
      }

      // Account/membership authority re-check, inside the transaction.
      const authorized = await input.authorize(family, m);
      if (!authorized.ok) {
        await this.revokeFamily(family.sessionId, authorized.reason, m);
        return { ok: false as const, failure: 'session_revoked' as const, sessionId: family.sessionId, organizationId: family.organizationId };
      }

      // Append successor, mark predecessor consumed, advance idle activity.
      // absolute_expires_at is intentionally NOT touched.
      await m.query(
        `INSERT INTO session_refresh_tokens
           (selector, session_id, organization_id, token_hash, issued_at)
         VALUES ($1, $2, $3, $4, now())`,
        [input.nextSelector, family.sessionId, family.organizationId, input.nextTokenHash],
      );
      await m.query(
        `UPDATE session_refresh_tokens
            SET consumed_at = now(), replaced_by = $2
          WHERE selector = $1`,
        [input.selector, input.nextSelector],
      );
      await m.query(`UPDATE user_sessions SET last_activity_at = now() WHERE id = $1`, [
        family.sessionId,
      ]);

      return { ok: true as const, family };
    });
  }
}
