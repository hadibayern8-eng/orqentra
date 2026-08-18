import { Injectable } from '@nestjs/common';
import { createHash, randomBytes } from 'crypto';
import * as argon2 from 'argon2';
import type { EntityManager } from 'typeorm';
import { UserMfaRecoveryCodeEntity } from './entities/user-mfa-recovery-code.entity.js';
import { returningRows } from '../database/returning-rows.js';

/** Matches the password parameters in AuthService. Recovery codes are credentials too. */
const ARGON2_OPTIONS: argon2.Options & { raw?: false } = {
  type: argon2.argon2id,
  memoryCost: 65536,
  timeCost: 3,
  parallelism: 1,
};

export const RECOVERY_CODES_PER_GENERATION = 10;

/** Crockford base32 — no I, L, O or U, so codes cannot be misread or misheard. */
const CROCKFORD = '0123456789ABCDEFGHJKMNPQRSTVWXYZ';

/**
 * 16 characters × 5 bits = 80 bits of entropy per code.
 *
 * The lookup digest below is derived from the WHOLE code, not a prefix of it, so none of those 80
 * bits are given away by the index — which is why this is 16 characters rather than the 10 the
 * original design sketched.
 */
const RECOVERY_CODE_CHARS = 16;

/**
 * A recovery code that has been PROVEN to match a stored verifier, but not yet spent.
 *
 * Carries the row id and the generation it was found in, both of which are re-checked at
 * consumption. It is not a credential and grants nothing on its own: only
 * {@link RecoveryCodeService.consumeCandidate} can turn it into a used code, and only once.
 */
export interface RecoveryCodeCandidate {
  codeId: string;
  generation: number;
}

@Injectable()
export class RecoveryCodeService {
  /**
   * Generates one code from a CSPRNG.
   *
   * Rejection sampling rather than modulo: `byte % 32` would bias the first 8 symbols, costing
   * entropy for no reason.
   */
  private generateCode(): string {
    let out = '';
    while (out.length < RECOVERY_CODE_CHARS) {
      for (const byte of randomBytes(RECOVERY_CODE_CHARS)) {
        if (out.length >= RECOVERY_CODE_CHARS) break;
        if (byte < 256 - (256 % CROCKFORD.length)) {
          out += CROCKFORD[byte % CROCKFORD.length];
        }
      }
    }
    return out;
  }

  /** Human-friendly grouping for display: XXXX-XXXX-XXXX-XXXX. */
  static format(code: string): string {
    return (code.match(/.{1,4}/g) ?? [code]).join('-');
  }

  /** Accepts what the user types back — grouped, spaced, lower-case, or none of those. */
  static normalize(submitted: string): string {
    return submitted.toUpperCase().replace(/[^0-9A-Z]/g, '');
  }

  /**
   * Non-secret index used to find the candidate row without Argon2-hashing all ten.
   *
   * <p>
   * UNKEYED SHA-256 over the whole normalised code, truncated to 16 hex characters. Disclosure of
   * this digest is not a practical authentication shortcut: inverting it means brute-forcing the
   * full 80-bit code, and the truncation to 64 bits means a leaked digest does not even identify
   * a unique code. Crucially it is never compared against a submitted value as proof — it only
   * narrows which rows to verify.
   * </p>
   *
   * <p>
   * Collisions are expected to be handled, not assumed away: {@link verifyAndConsume} verifies
   * every candidate row the digest matches, so a collision costs an extra Argon2 verification and
   * changes nothing about correctness.
   * </p>
   */
  static lookupDigest(normalizedCode: string): string {
    return createHash('sha256').update(normalizedCode, 'utf8').digest('hex').slice(0, 16);
  }

  /**
   * Issues a fresh generation, returning the plaintext codes ONCE.
   *
   * <p>
   * The generation number is derived inside the caller's transaction from the current maximum,
   * so two concurrent regenerations cannot both believe they created "the current" generation:
   * the unique constraint on the underlying rows plus the serialised transaction means one wins
   * and the other retries or fails. Only the highest generation is ever valid.
   * </p>
   */
  async issueGeneration(
    manager: EntityManager,
    userId: string,
    organizationId: string,
  ): Promise<{ codes: string[]; generation: number }> {
    const repo = manager.getRepository(UserMfaRecoveryCodeEntity);

    const [{ max }]: Array<{ max: number | null }> = await manager.query(
      `SELECT MAX(generation) AS max FROM user_mfa_recovery_codes WHERE user_id = $1`,
      [userId],
    );
    const generation = (max ?? 0) + 1;

    const codes: string[] = [];
    const rows: UserMfaRecoveryCodeEntity[] = [];

    for (let i = 0; i < RECOVERY_CODES_PER_GENERATION; i += 1) {
      const code = this.generateCode();
      codes.push(code);
      rows.push(
        repo.create({
          userId,
          organizationId,
          codeHash: await argon2.hash(code, ARGON2_OPTIONS),
          lookupDigest: RecoveryCodeService.lookupDigest(code),
          generation,
        }),
      );
    }

    await repo.save(rows);

    // Plaintext is returned to be shown once and is never persisted anywhere.
    return { codes: codes.map(RecoveryCodeService.format), generation };
  }

  /** The generation currently in force, or null when the user has none. */
  async currentGeneration(manager: EntityManager, userId: string): Promise<number | null> {
    const [{ max }]: Array<{ max: number | null }> = await manager.query(
      `SELECT MAX(generation) AS max FROM user_mfa_recovery_codes WHERE user_id = $1`,
      [userId],
    );
    return max ?? null;
  }

  /**
   * PRELIMINARY, NON-MUTATING verification. Identifies which stored code was presented.
   *
   * <p>
   * Writes nothing. That separation is the point: a request must be able to establish that it
   * holds a valid recovery code WITHOUT spending it, because between this check and the
   * consumption the caller has to win ownership of the login challenge. A request that loses that
   * race must leave the user's code stock untouched — recovery codes are scarce and permanent, and
   * burning one for a login that never happened is a real loss to the user.
   * </p>
   *
   * <p>
   * The digest narrows the candidate set; it never authorises. Every row it matches is verified
   * with Argon2id, so a digest collision costs one extra verification and changes nothing about
   * correctness.
   * </p>
   *
   * <p>
   * The returned generation is captured here and re-checked at consumption, so a regeneration that
   * lands in between invalidates this candidate rather than silently consuming a code from a
   * generation that is no longer current.
   * </p>
   */
  async findVerifiedCandidate(
    manager: EntityManager,
    userId: string,
    submitted: string,
  ): Promise<RecoveryCodeCandidate | null> {
    const normalized = RecoveryCodeService.normalize(submitted);
    if (normalized.length !== RECOVERY_CODE_CHARS) return null;

    const generation = await this.currentGeneration(manager, userId);
    if (generation === null) return null;

    const candidates: Array<{ id: string; code_hash: string }> = await manager.query(
      `SELECT id, code_hash
         FROM user_mfa_recovery_codes
        WHERE user_id = $1 AND generation = $2 AND lookup_digest = $3 AND used_at IS NULL`,
      [userId, generation, RecoveryCodeService.lookupDigest(normalized)],
    );

    for (const candidate of candidates) {
      if (await argon2.verify(candidate.code_hash, normalized)) {
        return { codeId: candidate.id, generation };
      }
    }

    return null;
  }

  /**
   * AUTHORITATIVE, MUTATING consumption of a previously verified candidate.
   *
   * <p>
   * Runs in the caller's transaction, so the consumption and whatever the caller does next — in
   * practice, creating the session — commit or roll back together. A separate transaction here
   * would open a window in which a code is spent but no session exists.
   * </p>
   *
   * <p>
   * `used_at IS NULL` in the WHERE clause is what makes single-use hold under concurrency, and the
   * row count is checked rather than assumed. Two simultaneous uses of one code both pass
   * verification, but only one UPDATE touches a row; the loser sees zero and is rejected. Reading
   * `usedAt` first and branching on it in application code would be a textbook
   * time-of-check/time-of-use race.
   * </p>
   *
   * <p>
   * The generation is re-checked in the same statement: a regeneration between verification and
   * here means this code belongs to a superseded set and must not authenticate.
   * </p>
   */
  async consumeCandidate(
    manager: EntityManager,
    userId: string,
    candidate: RecoveryCodeCandidate,
  ): Promise<boolean> {
    const currentGeneration = await this.currentGeneration(manager, userId);
    if (currentGeneration === null || currentGeneration !== candidate.generation) return false;

    // returningRows, NOT a bare length check: TypeORM returns [rows, rowCount] for an UPDATE, so
    // testing the raw result's length would be true even when the code was already spent — which
    // would defeat single-use entirely. See returning-rows.ts.
    const consumed = returningRows(
      await manager.query(
        `UPDATE user_mfa_recovery_codes
            SET used_at = now()
          WHERE id = $1 AND user_id = $2 AND generation = $3 AND used_at IS NULL
        RETURNING id`,
        [candidate.codeId, userId, candidate.generation],
      ),
    );

    return consumed.length > 0;
  }

  /**
   * Invalidates every code a user holds by issuing an empty successor generation.
   *
   * Used when MFA is disabled. Nothing is deleted — the rows remain as evidence that the codes
   * existed — but `currentGeneration` moves past them so none can ever verify again.
   */
  async invalidateAll(
    manager: EntityManager,
    userId: string,
    organizationId: string,
  ): Promise<void> {
    const generation = (await this.currentGeneration(manager, userId)) ?? 0;

    // A single tombstone row carries the generation forward. Its verifier is unusable: no code
    // hashes to a literal, and the digest matches nothing a generator can produce.
    await manager.query(
      `INSERT INTO user_mfa_recovery_codes
         (user_id, organization_id, code_hash, lookup_digest, generation, used_at)
       VALUES ($1, $2, $3, $4, $5, now())`,
      [userId, organizationId, 'invalidated', 'invalidated', generation + 1],
    );
  }
}
