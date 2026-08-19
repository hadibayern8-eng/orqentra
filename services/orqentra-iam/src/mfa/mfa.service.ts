import { Injectable, Logger } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import type { EntityManager } from 'typeorm';
import { TenantContext } from '../database/tenant-context.js';
import { returningRows } from '../database/returning-rows.js';
import { MfaSecretService } from './mfa-secret.service.js';
import { RecoveryCodeService } from './recovery-code.service.js';
import type { RecoveryCodeCandidate } from './recovery-code.service.js';
import { UserMfaFactorEntity } from './entities/user-mfa-factor.entity.js';
import type { MfaMethod } from './mfa-assurance.js';
import {
  buildOtpauthUri,
  base32Encode,
  generateTotpSecret,
  totpCounterFor,
  verifyTotp,
} from './totp.js';

/** How long an unconfirmed enrollment stays usable. */
const PENDING_ENROLLMENT_TTL_MS = 15 * 60_000;

/**
 * Why a second-factor verification did not succeed.
 *
 * The distinction that matters is `credential` versus everything else: only a genuine credential
 * failure may consume one of the user's five challenge attempts. Infrastructure faults raise
 * before reaching here.
 */
export type FactorFailure =
  | 'no_active_factor'
  | 'invalid_code'
  | 'replayed_code'
  | 'factor_changed';

export type FactorVerification =
  | { ok: true; method: MfaMethod }
  | { ok: false; failure: FactorFailure };

/**
 * A second factor that has been verified CRYPTOGRAPHICALLY but not yet spent.
 *
 * <p>
 * This type is the whole point of splitting verification in two. Producing one writes nothing: no
 * counter advances, no recovery code is marked used, no row changes at all. It records what a
 * request WOULD be entitled to commit, so that entitlement can be established before the request
 * has won ownership of the login challenge, and discarded harmlessly if it loses.
 * </p>
 *
 * <p>
 * It is not a credential and confers nothing by itself. Every invariant it implies — that the
 * factor is still active, still the same factor, still ahead of the replay counter; that the code
 * is still unused and still in the current generation — is re-established under lock by
 * {@link MfaService.commitFactorUse}, which is the only thing that can turn it into an
 * authentication.
 * </p>
 */
export type FactorCandidate =
  | { method: 'totp'; factorId: string; counter: number }
  | { method: 'recovery_code'; candidate: RecoveryCodeCandidate };

export type PreliminaryVerification =
  | { ok: true; candidate: FactorCandidate }
  | { ok: false; failure: FactorFailure };

@Injectable()
export class MfaService {
  private readonly logger = new Logger(MfaService.name);

  constructor(
    private readonly tenantContext: TenantContext,
    private readonly secrets: MfaSecretService,
    private readonly recoveryCodes: RecoveryCodeService,
    private readonly config: ConfigService,
  ) {}

  /** The active factor for a user, or null. Authority for "does this account have MFA". */
  async findActiveFactor(
    manager: EntityManager,
    userId: string,
  ): Promise<UserMfaFactorEntity | null> {
    return manager
      .getRepository(UserMfaFactorEntity)
      .createQueryBuilder('f')
      .addSelect('f.secretCiphertext')
      .where('f.user_id = :userId AND f.status = :status', { userId, status: 'active' })
      .getOne();
  }

  /**
   * Whether MFA is required for this account.
   *
   * Reads the FACTOR table, never `users.mfa_enabled`. The flag is a denormalised display value;
   * if the two ever drifted, trusting the flag would either lock a user out or silently skip
   * their second factor.
   */
  async hasActiveFactor(organizationId: string, userId: string): Promise<boolean> {
    return this.tenantContext.runInOrganization(organizationId, async (manager) => {
      const factor = await this.findActiveFactor(manager, userId);
      return factor !== null;
    });
  }

  /**
   * Starts enrollment: generates a seed, encrypts it with Vault, and stores a PENDING factor.
   *
   * The plaintext seed exists only in this method's frame — long enough to be encrypted and
   * rendered into the provisioning URI — and is never written to the database, a log, or Redis.
   * Callers must have re-authenticated the user's password first.
   */
  async beginEnrollment(input: {
    userId: string;
    organizationId: string;
    accountName: string;
    organizationName?: string | null;
  }): Promise<{ enrollmentId: string; otpauthUri: string; manualKey: string; expiresAt: Date }> {
    const seed = generateTotpSecret();

    // Vault first: if encryption fails there must be no half-created factor row.
    const { ciphertext, keyRef } = await this.secrets.encryptSeed(seed);
    const expiresAt = new Date(Date.now() + PENDING_ENROLLMENT_TTL_MS);

    const enrollmentId = await this.tenantContext.runInOrganization(
      input.organizationId,
      async (manager) => {
        // Supersede any earlier pending factor rather than failing on the one-pending index. The
        // user restarting enrollment is normal, and the old unconfirmed secret must not linger.
        await manager.query(
          `UPDATE user_mfa_factors
              SET status = 'revoked', revoked_at = now(), revoked_reason = 'enrollment_cancelled'
            WHERE user_id = $1 AND status = 'pending'`,
          [input.userId],
        );

        const inserted: Array<{ id: string }> = await manager.query(
          `INSERT INTO user_mfa_factors
             (user_id, organization_id, secret_ciphertext, secret_key_ref, status, expires_at)
           VALUES ($1, $2, $3, $4, 'pending', $5)
           RETURNING id`,
          [input.userId, input.organizationId, ciphertext, keyRef, expiresAt],
        );
        return inserted[0].id;
      },
    );

    return {
      enrollmentId,
      otpauthUri: buildOtpauthUri({
        secret: seed,
        accountName: input.accountName,
        organizationName: input.organizationName,
      }),
      manualKey: base32Encode(seed),
      expiresAt,
    };
  }

  /**
   * Confirms enrollment and activates the factor.
   *
   * One transaction does all of it: revoke the previous active factor, activate the pending one,
   * set the display flag, issue recovery codes, and revoke every session family. Anything less
   * would leave a window where MFA is half-enabled.
   *
   * Returns the recovery codes, which the caller shows exactly once.
   */
  async confirmEnrollment(input: {
    userId: string;
    organizationId: string;
    /**
     * Which enrollment is being confirmed, as returned by beginEnrollment.
     *
     * Required, and matched in the WHERE clause rather than merely echoed back. Only one pending
     * factor can exist per user, so this is not needed to FIND the row — it is needed to reject a
     * stale one. Without it, a user who abandoned an enrollment in one tab and started a fresh one
     * in another would have the old tab's confirmation silently activate the NEW secret, leaving
     * them holding an authenticator that cannot produce a valid code.
     */
    enrollmentId: string;
    code: string;
    /**
     * MANDATORY audit rows, written INSIDE the activation transaction.
     *
     * Enabling MFA is a security-state change, so the approved policy is fail-closed: if the
     * audit INSERT fails, the factor activation, the recovery-code generation and the session
     * revocation all roll back with it. Passing a hook rather than writing afterwards is what
     * makes that single transaction possible without this service depending on AuditService.
     */
    auditInTransaction?: (manager: EntityManager) => Promise<void>;
  }): Promise<{ ok: true; recoveryCodes: string[] } | { ok: false; failure: FactorFailure }> {
    // Read the pending factor and decrypt OUTSIDE any row lock: the Vault call can take seconds
    // and holding a lock across it would serialise unrelated enrollments.
    const pending = await this.tenantContext.runInOrganization(input.organizationId, (manager) =>
      manager
        .getRepository(UserMfaFactorEntity)
        .createQueryBuilder('f')
        .addSelect('f.secretCiphertext')
        // user_id is carried in the predicate as well as the id: RLS scopes the row to the
        // tenant, but nothing else would stop one user confirming another's pending enrollment
        // within the same organization.
        .where('f.id = :enrollmentId AND f.user_id = :userId AND f.status = :status', {
          enrollmentId: input.enrollmentId,
          userId: input.userId,
          status: 'pending',
        })
        .getOne(),
    );

    if (!pending) return { ok: false, failure: 'no_active_factor' };

    if (pending.expiresAt && pending.expiresAt.getTime() <= Date.now()) {
      await this.tenantContext.runInOrganization(input.organizationId, (manager) =>
        manager.query(
          `UPDATE user_mfa_factors
              SET status = 'revoked', revoked_at = now(), revoked_reason = 'enrollment_expired'
            WHERE id = $1 AND status = 'pending'`,
          [pending.id],
        ),
      );
      return { ok: false, failure: 'factor_changed' };
    }

    const seed = await this.secrets.decryptSeed(pending.secretCiphertext);
    const verification = verifyTotp(seed, input.code);
    if (verification.counter === null) return { ok: false, failure: 'invalid_code' };

    return this.tenantContext.runInOrganization(input.organizationId, async (manager) => {
      // Re-read under lock: the factor may have been cancelled or replaced while Vault worked.
      const locked: Array<{ id: string; status: string }> = await manager.query(
        `SELECT id, status FROM user_mfa_factors WHERE id = $1 FOR UPDATE`,
        [pending.id],
      );
      if (locked.length === 0 || locked[0].status !== 'pending') {
        return { ok: false as const, failure: 'factor_changed' as const };
      }

      // Replacement first, so the one-active partial index is never momentarily violated.
      await manager.query(
        `UPDATE user_mfa_factors
            SET status = 'revoked', revoked_at = now(), revoked_reason = 'replaced'
          WHERE user_id = $1 AND status = 'active'`,
        [input.userId],
      );

      await manager.query(
        `UPDATE user_mfa_factors
            SET status = 'active', confirmed_at = now(), expires_at = NULL,
                last_used_counter = $2, last_used_at = now()
          WHERE id = $1`,
        [pending.id, verification.counter],
      );

      // Denormalised display flag, moved in the same transaction so it cannot drift.
      await manager.query(`UPDATE users SET mfa_enabled = true WHERE id = $1`, [input.userId]);

      const { codes } = await this.recoveryCodes.issueGeneration(
        manager,
        input.userId,
        input.organizationId,
      );

      await this.revokeAllSessions(manager, input.userId);

      // Last inside the transaction: a failure here rolls back the activation itself.
      await input.auditInTransaction?.(manager);

      return { ok: true as const, recoveryCodes: codes };
    });
  }

  /**
   * PHASE ONE — preliminary, NON-MUTATING verification of a second factor.
   *
   * <p>
   * Establishes that the submitted credential is cryptographically correct, and nothing else. It
   * writes NOTHING: no counter advances, no recovery code is marked used. A caller may run this,
   * discover the credential is valid, and then abandon the attempt with no trace and no cost to
   * the user.
   * </p>
   *
   * <h3>Why this must not mutate</h3>
   * <p>
   * A login has two gates: the credential, and ownership of the single-use challenge. Only one
   * concurrent request can own a given challenge, but every one of them can present a valid
   * credential. If verification mutated authentication state, a request that was always going to
   * lose the challenge race would still permanently advance the replay counter or burn a recovery
   * code — spending the user's credentials on an authentication that never happened. Splitting the
   * mutation out means the losers cost nothing.
   * </p>
   *
   * <h3>Vault outside the lock</h3>
   * <p>
   * The seed decrypt is a network call to Vault that may take seconds. Holding a row lock across
   * it would serialise every concurrent login for that user behind an unrelated system's latency.
   * Nothing read here is trusted afterwards — {@link commitFactorUse} re-establishes every
   * invariant under lock.
   * </p>
   */
  async verifyFactorPreliminary(input: {
    userId: string;
    organizationId: string;
    code: string;
  }): Promise<PreliminaryVerification> {
    const factor = await this.tenantContext.runInOrganization(input.organizationId, (manager) =>
      this.findActiveFactor(manager, input.userId),
    );
    if (!factor) return { ok: false, failure: 'no_active_factor' };

    // Recovery codes and TOTP codes are distinguishable by shape, so one endpoint serves both
    // without the client having to declare which it is using — and without the client being able
    // to steer verification towards the factor it would rather attack.
    const looksLikeTotp = /^\s*\d{6}\s*$/.test(input.code);

    if (!looksLikeTotp) {
      const candidate = await this.tenantContext.runInOrganization(
        input.organizationId,
        (manager) => this.recoveryCodes.findVerifiedCandidate(manager, input.userId, input.code),
      );
      return candidate
        ? { ok: true, candidate: { method: 'recovery_code', candidate } }
        : { ok: false, failure: 'invalid_code' };
    }

    const seed = await this.secrets.decryptSeed(factor.secretCiphertext);

    const lastCounter =
      factor.lastUsedCounter === null ? null : Number.parseInt(factor.lastUsedCounter, 10);

    const preliminary = verifyTotp(seed, input.code.trim(), { minCounterExclusive: lastCounter });
    if (preliminary.counter === null) {
      // Either wrong, or a counter at or below the last accepted one. Both are credential
      // failures and the caller must not be able to tell which — "that code was right but too
      // old" would confirm a valid authenticator to someone replaying captured traffic.
      const stillMatches = verifyTotp(seed, input.code.trim()).counter !== null;
      return { ok: false, failure: stillMatches ? 'replayed_code' : 'invalid_code' };
    }

    return {
      ok: true,
      candidate: { method: 'totp', factorId: factor.id, counter: preliminary.counter },
    };
  }

  /**
   * PHASE TWO — the authoritative, MUTATING commit.
   *
   * <p>
   * Runs in the CALLER'S transaction, deliberately. The permanent security mutation and the
   * session creation that depends on it therefore commit or roll back as one unit: there is no
   * state in which a TOTP counter has advanced or a recovery code has been spent but no session
   * exists, and none in which a session exists on a credential that was never marked used.
   * </p>
   *
   * <p>
   * Nothing from phase one is trusted. Every invariant is re-established here, under lock, against
   * current state:
   * </p>
   *
   * <ul>
   *   <li>the factor is still the SAME row and still active — a factor revoked or replaced while
   *       Vault was decrypting must fail, and must not have its replacement mutated instead;</li>
   *   <li>the candidate counter is still strictly greater than the stored one;</li>
   *   <li>the recovery code is still unused and still in the current generation.</li>
   * </ul>
   *
   * <p>
   * PostgreSQL — not Redis — is the GLOBAL replay authority, and this method is where that lives.
   * A user may legitimately hold several live challenges at once (several browser tabs), and
   * Redis single-use only protects each challenge individually. Two DIFFERENT challenges
   * presenting the same TOTP counter can both win their own claim; the `last_used_counter`
   * comparison in this statement is what still allows only one of them to authenticate.
   * </p>
   */
  async commitFactorUse(
    manager: EntityManager,
    userId: string,
    candidate: FactorCandidate,
  ): Promise<FactorVerification> {
    if (candidate.method === 'recovery_code') {
      const consumed = await this.recoveryCodes.consumeCandidate(
        manager,
        userId,
        candidate.candidate,
      );
      // Zero rows means another request consumed it first, or the generation moved. Both are
      // authentication failures, and neither is an error.
      return consumed
        ? { ok: true, method: 'recovery_code' }
        : { ok: false, failure: 'replayed_code' };
    }

    // One statement carrying every invariant, so it either applies to a factor that is still
    // active, still this exact row, and still behind this counter — or it applies to nothing.
    // That is what makes two concurrent identical codes produce exactly one winner: the second
    // transaction blocks on the row lock, then re-evaluates the WHERE clause against the
    // committed value and matches nothing.
    //
    // returningRows, NOT a bare length check on the raw result. TypeORM returns
    // [rows, rowCount] for an UPDATE, so `updated.length > 0` is true even when nothing matched —
    // which would turn this entire guard into a no-op. See returning-rows.ts.
    const updated = returningRows(
      await manager.query(
        `UPDATE user_mfa_factors
            SET last_used_counter = $3, last_used_at = now()
          WHERE id = $1
            AND user_id = $2
            AND status = 'active'
            AND (last_used_counter IS NULL OR last_used_counter < $3)
        RETURNING id`,
        [candidate.factorId, userId, candidate.counter],
      ),
    );

    if (updated.length === 0) {
      // Distinguish only for the AUDIT LOG; the caller maps both to one generic response.
      const [current]: Array<{ status: string }> = await manager.query(
        `SELECT status FROM user_mfa_factors WHERE id = $1 AND user_id = $2`,
        [candidate.factorId, userId],
      );
      return {
        ok: false,
        failure: current?.status === 'active' ? 'replayed_code' : 'factor_changed',
      };
    }

    return { ok: true, method: 'totp' };
  }

  /**
   * Both phases together, in one transaction, for callers that are NOT gated by a login challenge.
   *
   * <p>
   * Used by self-service disable, where the caller is already authenticated and there is no
   * challenge to race for — so there is no losing request whose mutation would be wasted, and the
   * split buys nothing. The login path must NOT use this: it needs the challenge claim to sit
   * between the two phases.
   * </p>
   */
  async verifyFactor(input: {
    userId: string;
    organizationId: string;
    code: string;
  }): Promise<FactorVerification> {
    const preliminary = await this.verifyFactorPreliminary(input);
    if (!preliminary.ok) return preliminary;

    return this.tenantContext.runInOrganization(input.organizationId, (manager) =>
      this.commitFactorUse(manager, input.userId, preliminary.candidate),
    );
  }

  /**
   * Self-service disable. The caller must already have re-authenticated the password AND
   * presented a valid second factor.
   */
  async disable(input: {
    userId: string;
    organizationId: string;
    /** MANDATORY audit rows inside the same transaction; see confirmEnrollment. */
    auditInTransaction?: (manager: EntityManager) => Promise<void>;
  }): Promise<void> {
    await this.tenantContext.runInOrganization(input.organizationId, async (manager) => {
      await manager.query(
        `UPDATE user_mfa_factors
            SET status = 'revoked', revoked_at = now(), revoked_reason = 'user_disabled'
          WHERE user_id = $1 AND status IN ('active', 'pending')`,
        [input.userId],
      );

      await manager.query(`UPDATE users SET mfa_enabled = false WHERE id = $1`, [input.userId]);

      await this.recoveryCodes.invalidateAll(manager, input.userId, input.organizationId);
      await this.revokeAllSessions(manager, input.userId);

      // Fail-closed: if the audit INSERT fails, MFA is NOT disabled.
      await input.auditInTransaction?.(manager);
    });
  }

  /**
   * Revokes every refresh session family for a user because their MFA state changed.
   *
   * <p>
   * IMPORTANT and easy to overstate: this revokes REFRESH capability immediately. It does NOT
   * revoke already-issued access JWTs, which are stateless and validated by the API without
   * session introspection. Such a token stays valid until its own short expiry. The frontend
   * clears its in-memory copy on forced sign-out, but a token already exfiltrated would survive
   * that window. Closing it would require introspection or a denylist, which is a separate
   * architecture decision and deliberately not part of this batch.
   * </p>
   */
  private async revokeAllSessions(manager: EntityManager, userId: string): Promise<void> {
    await manager.query(
      `UPDATE user_sessions
          SET revoked_at = COALESCE(revoked_at, now()),
              revoked_reason = COALESCE(revoked_reason, 'mfa_state_changed')
        WHERE user_id = $1 AND revoked_at IS NULL`,
      [userId],
    );
    await manager.query(
      `UPDATE session_refresh_tokens t
          SET revoked_at = now()
         FROM user_sessions s
        WHERE t.session_id = s.id AND s.user_id = $1 AND t.revoked_at IS NULL`,
      [userId],
    );
  }
}
