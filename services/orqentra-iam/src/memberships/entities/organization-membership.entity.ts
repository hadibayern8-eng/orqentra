import {
  Column,
  CreateDateColumn,
  Entity,
  Index,
  PrimaryGeneratedColumn,
  UpdateDateColumn,
} from 'typeorm';
import type { UserRole } from '../../users/entities/user.entity.js';

/**
 * Mirrors the `organization_memberships` table created by V028 and backfilled by V029.
 * Flyway owns DDL — TypeORM never syncs schema.
 *
 * This table is the AUTHORITATIVE source of organization membership and organization role.
 * `users.organization_id` and `users.role` are transitional compatibility fields: they are
 * still written and still populated, but they are no longer what authentication trusts.
 *
 * A membership with a non-null `deactivated_at` is not valid for authentication.
 */
@Entity('organization_memberships')
@Index('idx_org_memberships_user_org', ['userId', 'organizationId'], { unique: true })
export class OrganizationMembershipEntity {
  @PrimaryGeneratedColumn('uuid')
  id!: string;

  @Column({ name: 'user_id', type: 'uuid' })
  userId!: string;

  @Column({ name: 'organization_id', type: 'uuid' })
  organizationId!: string;

  /** Organization-level role. NOT a platform role — see users.platform_role. */
  @Column({ type: 'text' })
  role!: UserRole;

  @Column({ name: 'joined_at', type: 'timestamptz' })
  joinedAt!: Date;

  @Column({ name: 'deactivated_at', type: 'timestamptz', nullable: true })
  deactivatedAt!: Date | null;

  @CreateDateColumn({ name: 'created_at', type: 'timestamptz' })
  createdAt!: Date;

  @UpdateDateColumn({ name: 'updated_at', type: 'timestamptz' })
  updatedAt!: Date;
}
