import { Column, CreateDateColumn, Entity, Index, PrimaryColumn } from 'typeorm';

/**
 * Mirrors `session_refresh_tokens` created by V032. Flyway owns DDL.
 *
 * Append-only history of every refresh token issued within one session family. Rows are never
 * deleted and never rewritten except to set `consumedAt`, `revokedAt` or `replacedBy`, so the
 * chain stays reconstructable for audit and — more importantly — so a token that has already
 * been exchanged remains RECOGNISABLE. That is what makes replay detectable: the old model
 * overwrote the hash on rotation, leaving a replayed token indistinguishable from noise.
 *
 * tokenHash is select:false — it is only ever loaded by the rotation query that must verify it.
 */
@Entity('session_refresh_tokens')
export class SessionRefreshTokenEntity {
  /** Non-secret lookup half. Safe to index and to log; grants nothing on its own. */
  @PrimaryColumn({ type: 'text' })
  selector!: string;

  @Index()
  @Column({ name: 'session_id', type: 'uuid' })
  sessionId!: string;

  @Column({ name: 'organization_id', type: 'uuid' })
  organizationId!: string;

  /** Argon2id verifier of the secret half. Never returned, never logged. */
  @Column({ name: 'token_hash', type: 'text', select: false })
  tokenHash!: string;

  @Column({ name: 'issued_at', type: 'timestamptz' })
  issuedAt!: Date;

  /** Set when successfully exchanged. A second presentation is a replay. */
  @Column({ name: 'consumed_at', type: 'timestamptz', nullable: true })
  consumedAt!: Date | null;

  /** Set when invalidated without use — family revocation or logout. */
  @Column({ name: 'revoked_at', type: 'timestamptz', nullable: true })
  revokedAt!: Date | null;

  @Column({ name: 'replaced_by', type: 'text', nullable: true })
  replacedBy!: string | null;

  @CreateDateColumn({ name: 'created_at', type: 'timestamptz' })
  createdAt!: Date;
}
