import { Column, Entity, PrimaryGeneratedColumn } from 'typeorm';

/**
 * A single-use MFA recovery code, stored only as an Argon2id verifier.
 *
 * A recovery code is a SECOND FACTOR presented at the MFA challenge. It never bypasses the
 * password leg and is not a password-recovery mechanism.
 *
 * Only the highest `generation` for a user is valid; regenerating invalidates every earlier one
 * without deleting anything, so the record of which codes existed survives.
 */
@Entity('user_mfa_recovery_codes')
export class UserMfaRecoveryCodeEntity {
  @PrimaryGeneratedColumn('uuid')
  id!: string;

  @Column({ name: 'user_id', type: 'uuid' })
  userId!: string;

  @Column({ name: 'organization_id', type: 'uuid' })
  organizationId!: string;

  /** Argon2id verifier — the ONLY authority for whether a submitted code is correct. */
  @Column({ name: 'code_hash', type: 'text', select: false })
  codeHash!: string;

  /**
   * Non-secret index so verification hashes one candidate rather than all ten. Never treated as
   * proof: a match here still has to pass Argon2id verification.
   */
  @Column({ name: 'lookup_digest', type: 'text' })
  lookupDigest!: string;

  @Column({ name: 'generation', type: 'int' })
  generation!: number;

  @Column({ name: 'used_at', type: 'timestamptz', nullable: true })
  usedAt!: Date | null;

  @Column({ name: 'created_at', type: 'timestamptz' })
  createdAt!: Date;
}
