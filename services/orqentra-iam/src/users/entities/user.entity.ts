import {
  Column,
  CreateDateColumn,
  Entity,
  Index,
  PrimaryGeneratedColumn,
} from 'typeorm';

export type UserRole =
  | 'super_admin'
  | 'admin'
  | 'executive'
  | 'manager'
  | 'analyst'
  | 'employee';

/**
 * Platform-wide role, distinct from the per-organization `role` above.
 *
 * Added by migration V029 as `users.platform_role`, constrained to 'super_admin'.
 * It grants access to operator-level surfaces (for example platform health) and
 * is NOT an organization role: it must never be used for tenant authorization.
 */
export type PlatformRole = 'super_admin';

/**
 * Mirrors the `users` table created by V005 migration.
 * TypeORM is read-only here — Flyway owns all DDL.
 *
 * password_hash and mfa_secret are intentionally excluded from
 * select by default to prevent accidental logging/serialization.
 */
@Entity('users')
@Index('idx_users_org_email', ['organizationId', 'email'], { unique: true })
export class UserEntity {
  @PrimaryGeneratedColumn('uuid')
  id!: string;

  @Column({ name: 'organization_id', type: 'uuid' })
  organizationId!: string;

  @Column({ type: 'text' })
  email!: string;

  @Column({ type: 'text' })
  role!: UserRole;

  // platform_role (V029): NULL for ordinary users, 'super_admin' for platform
  // operators. Separate from `role` so organization authorization is unaffected.
  @Column({ name: 'platform_role', type: 'text', nullable: true })
  platformRole!: PlatformRole | null;

  // select: false — never included in query results unless explicitly requested.
  // This prevents password hashes from being accidentally serialized in logs.
  @Column({ name: 'password_hash', type: 'text', nullable: true, select: false })
  passwordHash!: string | null;

  // select: false — TOTP secret encrypted at application layer; never expose.
  @Column({ name: 'mfa_secret', type: 'text', nullable: true, select: false })
  mfaSecret!: string | null;

  @Column({ name: 'deactivated_at', type: 'timestamptz', nullable: true })
  deactivatedAt!: Date | null;

  @CreateDateColumn({ name: 'created_at', type: 'timestamptz' })
  createdAt!: Date;
}
