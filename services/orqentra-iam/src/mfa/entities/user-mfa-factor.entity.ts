import { Column, Entity, PrimaryGeneratedColumn } from 'typeorm';

export type MfaFactorStatus = 'pending' | 'active' | 'revoked';

export type MfaFactorRevokedReason =
  | 'replaced'
  | 'user_disabled'
  | 'enrollment_expired'
  | 'enrollment_cancelled';

/**
 * The AUTHORITATIVE MFA state for a user.
 *
 * An `active` row means MFA is on. `users.mfa_enabled` is a denormalised read-model flag kept in
 * step within the same transaction; login security never relies on it alone.
 *
 * At most one `active` and at most one `pending` row per user, enforced by partial unique indexes
 * in V034 rather than by service logic — "two active factors" is a state no amount of careful
 * application code should be trusted to prevent.
 */
@Entity('user_mfa_factors')
export class UserMfaFactorEntity {
  @PrimaryGeneratedColumn('uuid')
  id!: string;

  @Column({ name: 'user_id', type: 'uuid' })
  userId!: string;

  @Column({ name: 'organization_id', type: 'uuid' })
  organizationId!: string;

  @Column({ name: 'factor_type', type: 'text', default: 'totp' })
  factorType!: 'totp';

  /**
   * Vault Transit ciphertext ("vault:v1:..."). Never the seed.
   *
   * `select: false` so an accidental `find()` cannot pull it into a response or a log. Callers
   * that genuinely need it ask for it explicitly.
   */
  @Column({ name: 'secret_ciphertext', type: 'text', select: false })
  secretCiphertext!: string;

  @Column({ name: 'secret_key_ref', type: 'text' })
  secretKeyRef!: string;

  @Column({ name: 'status', type: 'text' })
  status!: MfaFactorStatus;

  @Column({ name: 'expires_at', type: 'timestamptz', nullable: true })
  expiresAt!: Date | null;

  @Column({ name: 'confirmed_at', type: 'timestamptz', nullable: true })
  confirmedAt!: Date | null;

  @Column({ name: 'revoked_at', type: 'timestamptz', nullable: true })
  revokedAt!: Date | null;

  @Column({ name: 'revoked_reason', type: 'text', nullable: true })
  revokedReason!: MfaFactorRevokedReason | null;

  @Column({ name: 'last_used_at', type: 'timestamptz', nullable: true })
  lastUsedAt!: Date | null;

  /** Last accepted TOTP counter. The next accepted counter must be strictly greater. */
  @Column({ name: 'last_used_counter', type: 'bigint', nullable: true })
  lastUsedCounter!: string | null;

  @Column({ name: 'created_at', type: 'timestamptz' })
  createdAt!: Date;
}
