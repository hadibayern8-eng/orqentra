import { Injectable, NotFoundException } from '@nestjs/common';
import { OrganizationsRepository } from './organizations.repository.js';
import { OrganizationEntity } from './entities/organization.entity.js';
import { ErrorCode } from '@orqentra/shared-types';
import { normalizeCompanyName } from '../common/company-name.js';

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

  /**
   * Resolves a human-typed company name to exactly ONE active organization, or to null.
   *
   * Returns null — never throws, never partially discloses — for all three non-answers:
   *   0 matches   the company is not here, or the name was mistyped
   *   2+ matches  two active organizations normalize to the same name
   *   0 after the authoritative re-check (see below)
   *
   * AMBIGUITY FAILS CLOSED, DELIBERATELY. organizations.name carries no uniqueness constraint and
   * display names may legitimately duplicate, so more than one match is a real possibility. There
   * is no safe tie-break: picking the first row, the oldest organization or the lowest UUID would
   * silently authenticate someone against a tenant they did not name. Refusing is the only correct
   * answer, and the caller turns it into the same generic credential failure as a wrong password so
   * the distinction never reaches a client.
   *
   * The SQL predicate narrows candidates; the canonical TypeScript normalizer decides. PostgreSQL's
   * lower() is collation-sensitive while JavaScript's toLowerCase() is locale-invariant, so the two
   * could disagree on exotic scripts — re-checking here means such a disagreement can only DROP a
   * candidate (a failed login) and can never admit one the canonical rule would reject.
   */
  async resolveActiveByCompanyName(companyName: string): Promise<OrganizationEntity | null> {
    const normalized = normalizeCompanyName(companyName);
    if (normalized.length === 0) return null;

    const candidates = await this.orgsRepo.findActiveByNormalizedName(normalized);
    const exact = candidates.filter(
      (o) => normalizeCompanyName(o.name) === normalized && o.deletedAt === null,
    );

    return exact.length === 1 ? exact[0]! : null;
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
