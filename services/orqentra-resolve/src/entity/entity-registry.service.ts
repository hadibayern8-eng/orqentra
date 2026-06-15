import { Injectable, Logger } from '@nestjs/common';
import { RedisService } from '../redis/redis.service';

export interface EntityLookupResult {
  canonical_id: string;
  type: string;
  name: string;
  method: 'exact' | 'fuzzy';
  similarity?: number;
}

@Injectable()
export class EntityRegistryService {
  private readonly logger = new Logger(EntityRegistryService.name);

  private readonly cacheTtlSec: number;
  private readonly autoLinkThreshold: number;
  private readonly mergeProposalThreshold: number;

  constructor(private readonly redis: RedisService) {
    this.cacheTtlSec = parseInt(process.env.ENTITY_CACHE_TTL_SEC ?? '300', 10);
    this.autoLinkThreshold = parseFloat(
      process.env.FUZZY_AUTO_LINK_THRESHOLD ?? '0.92',
    );
    this.mergeProposalThreshold = parseFloat(
      process.env.FUZZY_MERGE_PROPOSAL_THRESHOLD ?? '0.75',
    );
  }

  /**
   * Resolve an entity by (organization_id, source_system, source_raw).
   * 1. Redis cache lookup
   * 2. PostgreSQL fallback (placeholder — returns null until wired)
   * 3. Jaro-Winkler fuzzy match (placeholder)
   *
   * Returns null when no match is found (new entity territory).
   */
  async lookup(
    organizationId: string,
    sourceSystem: string,
    sourceRaw: string,
  ): Promise<EntityLookupResult | null> {
    const cacheKey = `entity:${organizationId}:${sourceSystem}:${sourceRaw}`;

    // ── 1. Redis cache ──────────────────────────────────────────────────────
    const cached = await this.redis.get(cacheKey);
    if (cached) {
      this.logger.log(
        JSON.stringify({
          msg: 'Entity cache hit',
          organization_id: organizationId,
          source_system: sourceSystem,
          source_raw: sourceRaw,
        }),
      );
      return { ...(JSON.parse(cached) as EntityLookupResult), method: 'exact' };
    }

    // ── 2. PostgreSQL fallback (placeholder) ────────────────────────────────
    // TODO: replace with real PostgreSQL query against entity_canonical +
    //       entity_aliases tables keyed on (organization_id, source_system, source_raw)
    const pgResult = await this.queryPostgres(organizationId, sourceSystem, sourceRaw);

    if (pgResult) {
      await this.redis.set(cacheKey, JSON.stringify(pgResult), this.cacheTtlSec);
      return { ...pgResult, method: 'exact' };
    }

    // ── 3. Fuzzy match (placeholder — Jaro-Winkler) ─────────────────────────
    const fuzzyResult = await this.fuzzyMatch(organizationId, sourceSystem, sourceRaw);

    if (fuzzyResult && fuzzyResult.similarity !== undefined) {
      const sim = fuzzyResult.similarity;

      if (sim >= this.autoLinkThreshold) {
        this.logger.log(
          JSON.stringify({
            msg: 'Entity auto-linked via fuzzy match',
            organization_id: organizationId,
            similarity: sim,
            canonical_id: fuzzyResult.canonical_id,
          }),
        );
        await this.redis.set(cacheKey, JSON.stringify(fuzzyResult), this.cacheTtlSec);
        return { ...fuzzyResult, method: 'fuzzy' };
      }

      if (sim >= this.mergeProposalThreshold) {
        this.logger.log(
          JSON.stringify({
            msg: 'Entity merge proposal created',
            organization_id: organizationId,
            similarity: sim,
            canonical_id: fuzzyResult.canonical_id,
          }),
        );
        // TODO: write merge proposal to entity_merge_proposals table
        return { ...fuzzyResult, method: 'fuzzy' };
      }
    }

    // No match found — caller will create a new entity proposal
    return null;
  }

  // ── PostgreSQL placeholder ────────────────────────────────────────────────

  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  private async queryPostgres(
    _organizationId: string,
    _sourceSystem: string,
    _sourceRaw: string,
  ): Promise<Omit<EntityLookupResult, 'method'> | null> {
    // Placeholder: always returns null until PostgreSQL client is wired.
    // Production query: SELECT canonical_id, type, name FROM entity_canonical
    // WHERE organization_id = $1 AND source_system = $2 AND source_raw = $3
    return null;
  }

  // ── Fuzzy match placeholder ───────────────────────────────────────────────

  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  private async fuzzyMatch(
    _organizationId: string,
    _sourceSystem: string,
    _sourceRaw: string,
  ): Promise<(Omit<EntityLookupResult, 'method'> & { similarity: number }) | null> {
    // Placeholder: always returns null until Jaro-Winkler implementation is wired.
    // Production: query entity_aliases for the organization, compute Jaro-Winkler
    // similarity against source_raw, return the best match above 0.0.
    return null;
  }
}
