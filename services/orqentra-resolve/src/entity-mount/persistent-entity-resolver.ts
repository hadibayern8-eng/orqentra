import {
  decodeEntityCacheValue,
  encodeEntityCacheValue,
  EntityCacheEntry,
  EntityCacheStore,
  entityCacheKey,
  EntityRegistryCore,
} from '../entity-registry/entity-cache';
import { EntityRegistryFailure } from '../entity-registry/registry-errors';
import type { EntityRegistryResolution } from '../entity-registry/registry-result';
import type { EntitySubject } from '../entity-registry/subject-carrier';

/**
 * BUILD ORDER STEP 13, S13-4 — THE MOUNTED PERSISTENT ENTITY RESOLVER: the accepted S13-3 core (PgEntityRegistry) plus
 * the S13-3 privacy-safe cache key / value codec, composed so that the cache can NEVER decide identity.
 *
 * CACHE HIT IS A HINT, NOT LIVENESS AUTHORITY (S13-4 hard gate). A cached canonical can be retired by a later merge
 * (status = merged, merged_into_id = survivor) while its TTL is still running. So EVERY eligible subject is decided by
 * PostgreSQL under the event's tenant RLS context — the core's exact path follows merged_into_id one hop to the active
 * survivor and compares the alias's committed evidence digest. The cache entry is then:
 *   - CONFIRMED when PostgreSQL returned exactly the cached canonical and digest (decision reported `exact_cache`);
 *   - REFRESHED (best effort) in every other case — a stale or retired id is overwritten with the committed outcome.
 * A PostgreSQL failure THROWS: no cached identity is ever emitted without that confirmation, and nothing is written.
 *
 * The S13-3 CachedEntityRegistry (which trusts a matching hit without PostgreSQL) is deliberately NOT mounted: it
 * would let a TTL decide identity. This class costs the PostgreSQL round trip the cache was meant to save; that is the
 * accepted price of correctness, recorded in docs/03_BACKEND_RULES.md → "S13-4".
 *
 * Redis read failure / corrupt value → miss; Redis write failure → the committed decision stands; nothing negative is
 * ever cached. Observations are closed codes; nothing here logs.
 */
export type PersistentResolverObservation =
  | 'entity_cache_unavailable'
  | 'entity_cache_corrupt'
  | 'entity_cache_write_failed'
  | 'entity_cache_stale_corrected';

export class PersistentEntityResolver {
  private databaseHealthy = true;

  constructor(
    private readonly registry: EntityRegistryCore,
    private readonly store: EntityCacheStore,
    private readonly ttlSec: number,
    private readonly observe: (observation: PersistentResolverObservation) => void = () => undefined,
  ) {
    if (!Number.isInteger(ttlSec) || ttlSec <= 0) throw new Error('The entity cache TTL must be a positive integer.');
  }

  /** In-process state for readiness: false after an infrastructure failure, true again after the next success. */
  isDatabaseHealthy(): boolean {
    return this.databaseHealthy;
  }

  async resolve(subject: EntitySubject): Promise<EntityRegistryResolution> {
    const key = entityCacheKey(subject);

    let hint: EntityCacheEntry | null = null;
    try {
      const raw = await this.store.get(key);
      if (raw !== null) {
        hint = decodeEntityCacheValue(raw);
        if (hint === null) this.observe('entity_cache_corrupt');
      }
    } catch {
      this.observe('entity_cache_unavailable');
    }

    // PostgreSQL decides — always. A failure propagates before anything is cached or emitted.
    let outcome;
    try {
      outcome = await this.registry.resolve(subject);
      this.databaseHealthy = true;
    } catch (error) {
      if (!(error instanceof EntityRegistryFailure) || error.failure !== 'subject_not_canonical') this.databaseHealthy = false;
      throw error;
    }
    const resolution = outcome.resolution;

    const confirmed =
      hint !== null &&
      resolution.decision === 'exact_db' &&
      resolution.reevaluation === null &&
      hint.canonicalId === resolution.canonicalId &&
      hint.canonicalType === resolution.canonicalType &&
      hint.canonicalName === resolution.canonicalName &&
      hint.subjectEvidenceDigest === outcome.subjectEvidenceDigest;
    if (confirmed) return { ...resolution, decision: 'exact_cache' };

    if (hint !== null && hint.canonicalId !== resolution.canonicalId) this.observe('entity_cache_stale_corrected');
    try {
      await this.store.set(
        key,
        encodeEntityCacheValue({
          canonicalId: resolution.canonicalId,
          canonicalType: resolution.canonicalType,
          canonicalName: resolution.canonicalName,
          subjectEvidenceDigest: outcome.subjectEvidenceDigest,
        }),
        this.ttlSec,
      );
    } catch {
      this.observe('entity_cache_write_failed');
    }
    return resolution;
  }
}
