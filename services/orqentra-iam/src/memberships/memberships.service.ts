import { Injectable } from '@nestjs/common';
import { InjectRepository } from '@nestjs/typeorm';
import { EntityManager, IsNull, QueryFailedError, Repository } from 'typeorm';
import { OrganizationMembershipEntity } from './entities/organization-membership.entity.js';
import type { UserRole } from '../users/entities/user.entity.js';
import { assertOrganizationId } from '@orqentra/shared-events';

/**
 * Authoritative access to organization membership and organization role.
 *
 * orqentra-iam is the only writer of this table. The resource API holds SELECT only, so
 * membership cannot be altered through tenant resource endpoints.
 *
 * Every lookup here is scoped by BOTH user and organization: a membership row for a
 * different organization must never satisfy a login or refresh for the organization the
 * caller selected.
 */
@Injectable()
export class MembershipsService {
  constructor(
    @InjectRepository(OrganizationMembershipEntity)
    private readonly repo: Repository<OrganizationMembershipEntity>,
  ) {}

  /**
   * `organization_memberships` is under FORCED row-level security, so a query only sees rows on a
   * connection that has already declared its tenant. Auth flows pass the EntityManager of the
   * transaction holding that context; falling back to `this.repo` would take a fresh pooled
   * connection with none and find nothing. See TenantContext.
   */
  private repoFor(manager?: EntityManager): Repository<OrganizationMembershipEntity> {
    return manager ? manager.getRepository(OrganizationMembershipEntity) : this.repo;
  }

  /**
   * Returns the ACTIVE membership linking this user to this organization, or null.
   *
   * Null is the security-relevant answer: the caller supplied an organization identifier as a
   * SELECTOR, and this is the only thing that turns that selection into proof of membership.
   */
  async findActive(
    userId: string,
    organizationId: string,
    manager?: EntityManager,
  ): Promise<OrganizationMembershipEntity | null> {
    assertOrganizationId(organizationId);

    return this.repoFor(manager).findOne({
      where: {
        userId,
        organizationId,
        deactivatedAt: IsNull(),
      },
    });
  }

  /**
   * Creates the membership for a newly registered user.
   *
   * Idempotent on the (user_id, organization_id) unique constraint: a duplicate insert
   * returns the existing row rather than throwing, so a retried registration cannot leave a
   * user with no membership and cannot create a second one.
   */
  async createMembership(
    userId: string,
    organizationId: string,
    role: UserRole,
    manager?: EntityManager,
  ): Promise<OrganizationMembershipEntity> {
    assertOrganizationId(organizationId);

    const repo = this.repoFor(manager);
    const membership = repo.create({
      userId,
      organizationId,
      role,
      joinedAt: new Date(),
    });

    try {
      return await repo.save(membership);
    } catch (err: unknown) {
      // PostgreSQL unique_violation — the membership already exists.
      if (err instanceof QueryFailedError && (err as unknown as { code: string }).code === '23505') {
        const existing = await repo.findOne({ where: { userId, organizationId } });
        if (existing) return existing;
      }
      throw err;
    }
  }
}
