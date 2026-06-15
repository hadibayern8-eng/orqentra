import { Injectable } from '@nestjs/common';
import { InjectRepository } from '@nestjs/typeorm';
import { Repository } from 'typeorm';
import { OrganizationEntity } from './entities/organization.entity.js';

@Injectable()
export class OrganizationsRepository {
  constructor(
    @InjectRepository(OrganizationEntity)
    private readonly repo: Repository<OrganizationEntity>,
  ) {}

  findById(id: string): Promise<OrganizationEntity | null> {
    return this.repo.findOne({
      where: { id, deletedAt: undefined },
    });
  }

  findBySlug(slug: string): Promise<OrganizationEntity | null> {
    return this.repo.findOne({
      where: { slug, deletedAt: undefined },
    });
  }
}
