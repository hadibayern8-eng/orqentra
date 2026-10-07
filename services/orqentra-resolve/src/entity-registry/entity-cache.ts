import { createHash } from 'crypto';
import { isEntityType } from './entity-vocabulary';
import { EVIDENCE_DIGEST_PATTERN, subjectEvidenceDigest } from './evidence-digest';
import { entityNameKey } from './name-key';
import { EntityRegistryResolution, RegistryOutcome } from './registry-result';
import type { EntitySubject } from './subject-carrier';

/**
 * BUILD ORDER STEP 13, S13-3 — THE POSITIVE ENTITY CACHE CONTRACT (D-S13-4 step 2, D-S13-9). NOT MOUNTED.
 *
 * PostgreSQL is the authority; the cache only accelerates an EXACT hit. This module talks to an injected
 * `EntityCacheStore` — S13-4 decides whether and how runtime Redis backs it. No Redis client is created here.
 *
 * KEY: `orqentra:entity:src:{organization_id}:{connector_id}:{sha256hex(source_model + U+0000 + source_id)}` —
 * tenant- and connector-scoped, the source identity hashed, so no name, model or record id appears in a key. (The
 * carrier reader refuses U+0000 in either carrier, so the separator is unambiguous.)
 *
 * VALUE: the committed canonical (id, type, display name) and the alias's committed subject evidence digest. A value
 * that is not exactly that shape is a MISS (and is overwritten later) — never an exception, which closes the
 * placeholder's corrupt-JSON livelock.
 *
 * SEMANTICS:
 * - a well-formed hit whose digest equals the one computed from this event → `exact_cache`, no PostgreSQL call;
 * - a hit with a DIFFERENT digest → PostgreSQL decides (its exact path runs the evidence-change re-evaluation);
 * - a miss, a corrupt value or a store READ failure → PostgreSQL decides (a read failure is never an error);
 * - the store is written only AFTER the PostgreSQL transaction committed, and a WRITE failure never undoes it;
 * - a PostgreSQL failure throws and writes nothing;
 * - POSITIVE ONLY: there is no negative entry — the core has no "not found" outcome to cache.
 *
 * Observations are closed codes only; nothing here logs.
 */
export const ENTITY_CACHE_VALUE_VERSION = 1;

export interface EntityCacheStore {
  get(key: string): Promise<string | null>;
  set(key: string, value: string, ttlSec: number): Promise<void>;
}

export type EntityCacheObservation = 'entity_cache_unavailable' | 'entity_cache_corrupt' | 'entity_cache_write_failed';

export interface EntityRegistryCore {
  resolve(subject: EntitySubject): Promise<RegistryOutcome>;
}

type SourceIdentity = Pick<EntitySubject, 'organizationId' | 'connectorId' | 'sourceModel' | 'sourceId'>;

export function entityCacheKey(identity: SourceIdentity): string {
  const source = createHash('sha256')
    .update(Buffer.from(`${identity.sourceModel}\u0000${identity.sourceId}`, 'utf8'))
    .digest('hex');
  return `orqentra:entity:src:${identity.organizationId}:${identity.connectorId}:${source}`;
}

export interface EntityCacheEntry {
  readonly canonicalId: string;
  readonly canonicalType: EntityRegistryResolution['canonicalType'];
  readonly canonicalName: string;
  readonly subjectEvidenceDigest: string;
}

export function encodeEntityCacheValue(entry: EntityCacheEntry): string {
  return JSON.stringify({
    v: ENTITY_CACHE_VALUE_VERSION,
    canonical_id: entry.canonicalId,
    type: entry.canonicalType,
    name: entry.canonicalName,
    digest: entry.subjectEvidenceDigest,
  });
}

const CACHED_CANONICAL_ID = /^ent_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/** The exact shape or null — never throws. */
export function decodeEntityCacheValue(raw: string): EntityCacheEntry | null {
  let value: unknown;
  try {
    value = JSON.parse(raw);
  } catch {
    return null;
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return null;
  const v = value as Record<string, unknown>;
  if (Object.keys(v).length !== 5 || v.v !== ENTITY_CACHE_VALUE_VERSION) return null;
  if (typeof v.canonical_id !== 'string' || !CACHED_CANONICAL_ID.test(v.canonical_id)) return null;
  if (!isEntityType(v.type)) return null;
  if (typeof v.name !== 'string' || v.name.length === 0) return null;
  if (typeof v.digest !== 'string' || !EVIDENCE_DIGEST_PATTERN.test(v.digest)) return null;
  return { canonicalId: v.canonical_id, canonicalType: v.type, canonicalName: v.name, subjectEvidenceDigest: v.digest };
}

export class CachedEntityRegistry {
  constructor(
    private readonly registry: EntityRegistryCore,
    private readonly store: EntityCacheStore,
    private readonly ttlSec: number,
    private readonly observe: (observation: EntityCacheObservation) => void = () => undefined,
  ) {
    if (!Number.isInteger(ttlSec) || ttlSec <= 0) throw new Error('The entity cache TTL must be a positive integer.');
  }

  async resolve(subject: EntitySubject): Promise<EntityRegistryResolution> {
    const key = entityCacheKey(subject);

    let raw: string | null = null;
    try {
      raw = await this.store.get(key);
    } catch {
      this.observe('entity_cache_unavailable');
    }

    if (raw !== null) {
      const entry = decodeEntityCacheValue(raw);
      if (entry === null) {
        this.observe('entity_cache_corrupt');
      } else {
        const digest = subjectEvidenceDigest({
          organizationId: subject.organizationId,
          connectorId: subject.connectorId,
          sourceModel: subject.sourceModel,
          sourceId: subject.sourceId,
          registryEntityType: entry.canonicalType,
          nameKey: entityNameKey(subject.subjectName),
        });
        if (digest === entry.subjectEvidenceDigest) return exactCacheResolution(entry, subject);
      }
    }

    // PostgreSQL decides. A failure here throws before anything is cached.
    const outcome = await this.registry.resolve(subject);

    try {
      await this.store.set(
        key,
        encodeEntityCacheValue({
          canonicalId: outcome.resolution.canonicalId,
          canonicalType: outcome.resolution.canonicalType,
          canonicalName: outcome.resolution.canonicalName,
          subjectEvidenceDigest: outcome.subjectEvidenceDigest,
        }),
        this.ttlSec,
      );
    } catch {
      this.observe('entity_cache_write_failed');
    }
    return outcome.resolution;
  }
}

function exactCacheResolution(entry: EntityCacheEntry, subject: EntitySubject): EntityRegistryResolution {
  return {
    canonicalId: entry.canonicalId,
    canonicalType: entry.canonicalType,
    canonicalName: entry.canonicalName,
    status: 'resolved',
    method: 'exact',
    decision: 'exact_cache',
    proposal: 'none',
    reevaluation: null,
    supersededPendingProposal: false,
    entityTypeDrift: entry.canonicalType !== subject.entityType,
  };
}
