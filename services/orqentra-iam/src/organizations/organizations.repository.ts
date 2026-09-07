import { Injectable } from '@nestjs/common';
import { InjectRepository } from '@nestjs/typeorm';
import { Repository } from 'typeorm';
import { OrganizationEntity } from './entities/organization.entity.js';
import { companyNameSqlNormalized } from '../common/company-name.js';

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

  /**
   * Candidate ACTIVE organizations whose name normalizes to the given key.
   *
   * BOUNDED BY CONSTRUCTION. The caller only needs to tell 0, 1 and "more than one" apart, so the
   * query stops at three rows: loading the organization table into memory to normalize it in
   * application code would turn every login into a full scan and hand the process a complete tenant
   * directory it has no reason to hold.
   *
   * deleted_at IS NULL is applied HERE, in SQL. The TypeORM `deletedAt: undefined` idiom used above
   * is silently ignored by the query builder rather than becoming IS NULL, so a soft-deleted
   * organization would otherwise be a perfectly good login target.
   *
   * The SQL normalization is a pre-filter only; the caller re-checks each candidate with the
   * canonical TypeScript normalizer.
   */
  findActiveByNormalizedName(normalized: string): Promise<OrganizationEntity[]> {
    return this.repo
      .createQueryBuilder('o')
      .where(`${companyNameSqlNormalized('o.name')} = :normalized`, { normalized })
      .andWhere('o.deleted_at IS NULL')
      .limit(3)
      .getMany();
  }
}
