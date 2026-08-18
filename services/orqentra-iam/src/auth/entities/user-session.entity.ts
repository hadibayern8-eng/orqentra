import {
  Column,
  CreateDateColumn,
  Entity,
  PrimaryGeneratedColumn,
} from 'typeorm';
import type { MfaMethod } from '../../mfa/mfa-assurance.js';

/**
 * Why a session family ended. Mirrors the CHECK constraint added by V032.
 * 'refresh_token_replay' is the security-relevant one: it means a consumed token was presented
 * again, so the whole family was revoked including any legitimate descendant.
 */
export type SessionRevocationReason =
  | 'logout'
  | 'refresh_token_replay'
  | 'account_deactivated'
  | 'membership_revoked'
  | 'idle_expired'
  | 'absolute_expired'
  | 'legacy_session_model_retired';

/**
 * Mirrors the `user_sessions` table created by V006 migration.
 * Flyway owns DDL — TypeORM is read/write but never syncs schema.
 *
 * refresh_token_hash is select:false — never included in default queries.
 * Only UserSessionsRepository.findActiveById opts in via addSelect().
 */
@Entity('user_sessions')
export class UserSessionEntity {
  @PrimaryGeneratedColumn('uuid')
  id!: string;

  @Column({ name: 'user_id', type: 'uuid' })
  userId!: string;

  @Column({ name: 'organization_id', type: 'uuid' })
  organizationId!: string;

  /**
   * LEGACY (pre-V032 single-hash model). Never read or written by current code — refresh
   * credentials live in session_refresh_tokens. Retained nullable for one release so the
   * change is reversible by configuration; a later migration drops it.
   */
  @Column({ name: 'refresh_token_hash', type: 'text', unique: true, select: false, nullable: true })
  refreshTokenHash!: string | null;

  @CreateDateColumn({ name: 'issued_at', type: 'timestamptz' })
  issuedAt!: Date;

  /** Retained from the original model; equals absoluteExpiresAt for sessions created since V032. */
  @Column({ name: 'expires_at', type: 'timestamptz' })
  expiresAt!: Date;

  /** Hard ceiling. Set at login and NEVER advanced by a refresh. */
  @Column({ name: 'absolute_expires_at', type: 'timestamptz' })
  absoluteExpiresAt!: Date;

  /** Advanced on every successful refresh; drives idle expiry. */
  @Column({ name: 'last_activity_at', type: 'timestamptz' })
  lastActivityAt!: Date;

  @Column({ name: 'revoked_at', type: 'timestamptz', nullable: true })
  revokedAt!: Date | null;

  @Column({ name: 'revoked_reason', type: 'text', nullable: true })
  revokedReason!: SessionRevocationReason | null;

  /**
   * How THIS session was authenticated. Historical state, not a view of the user's current MFA
   * configuration — a session established with a recovery code stays 'recovery_code' even after
   * the user's TOTP factor is active again.
   *
   * NULL means password only. It is the single source of truth for session assurance: "did MFA
   * happen" is `mfaMethod !== null`, so there is no second boolean to drift against.
   *
   * Set only by IAM after server-side factor verification; never accepted from a client.
   */
  @Column({ name: 'mfa_method', type: 'text', nullable: true })
  mfaMethod!: MfaMethod | null;

  @Column({ name: 'ip_address', type: 'text', nullable: true })
  ipAddress!: string | null;

  @Column({ name: 'user_agent', type: 'text', nullable: true })
  userAgent!: string | null;
}
