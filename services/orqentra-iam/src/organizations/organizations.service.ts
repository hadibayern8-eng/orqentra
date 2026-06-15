import { Injectable, NotFoundException } from '@nestjs/common';
import { OrganizationsRepository } from './organizations.repository.js';
import { OrganizationEntity } from './entities/organization.entity.js';
import { ErrorCode } from '@orqentra/shared-types';

@Injectable()
export class OrganizationsService {
  constructor(private readonly orgsRepo: OrganizationsRepository) {}

  async findById(id: string): Promise<OrganizationEntity> {
    const org = await this.orgsRepo.findById(id);
    if (!org) {
      throw new NotFoundException({
        code: ErrorCode.ORG_NOT_FOUND,
        message: `Organization ${id} not found`,
      });
    }
    return org;
  }

  async findBySlug(slug: string): Promise<OrganizationEntity> {
    const org = await this.orgsRepo.findBySlug(slug);
    if (!org) {
      throw new NotFoundException({
        code: ErrorCode.ORG_NOT_FOUND,
        message: `Organization with slug "${slug}" not found`,
      });
    }
    return org;
  }

  /** Throws if the org is soft-deleted (suspended/deleted). */
  async assertActive(organizationId: string): Promise<OrganizationEntity> {
    const org = await this.findById(organizationId);
    if (org.deletedAt !== null) {
      throw new NotFoundException({
        code: ErrorCode.ORG_SUSPENDED,
        message: `Organization ${organizationId} is suspended or deleted`,
      });
    }
    return org;
  }
}
