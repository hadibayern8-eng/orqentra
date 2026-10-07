import { createHash } from 'crypto';
import {
  CachedEntityRegistry,
  decodeEntityCacheValue,
  encodeEntityCacheValue,
  EntityCacheObservation,
  EntityCacheStore,
  entityCacheKey,
} from './entity-cache';
import { subjectEvidenceDigest } from './evidence-digest';
import { entityNameKey } from './name-key';
import { EntityRegistryFailure } from './registry-errors';
import { RegistryOutcome } from './registry-result';
import { EntitySubject } from './subject-carrier';

/**
 * S13-3 — the positive cache contract. PostgreSQL is the authority; the cache only accelerates an exact hit, a read
 * failure is a miss, a write happens only after the committed decision, and nothing negative is ever cached.
 */

const ORG = '5e130000-0000-4000-8000-0000000000a1';
const CONNECTOR = '5e13c000-0000-4000-8000-0000000000a1';
const CANONICAL = 'ent_5e13e000-0000-4000-8000-0000000000a1';

const subject: EntitySubject = {
  organizationId: ORG,
  connectorId: CONNECTOR,
  sourceSystem: 'odoo',
  sourceModel: 'res.partner',
  sourceId: '7',
  entityType: 'party',
  subjectName: 'Acme Trading',
};

const digestOf = (s: EntitySubject, type = s.entityType) =>
  subjectEvidenceDigest({
    organizationId: s.organizationId,
    connectorId: s.connectorId,
    sourceModel: s.sourceModel,
    sourceId: s.sourceId,
    registryEntityType: type,
    nameKey: entityNameKey(s.subjectName),
  });

const outcome = (digest = digestOf(subject)): RegistryOutcome => ({
  resolution: {
    canonicalId: CANONICAL,
    canonicalType: 'party',
    canonicalName: 'Acme Trading',
    status: 'new',
    method: 'proposed',
    decision: 'created',
    proposal: 'none',
    reevaluation: null,
    supersededPendingProposal: false,
    entityTypeDrift: false,
  },
  subjectEvidenceDigest: digest,
});

function harness(options: { get?: () => Promise<string | null>; set?: () => Promise<void>; resolve?: () => Promise<RegistryOutcome> } = {}) {
  const calls: string[] = [];
  const observations: EntityCacheObservation[] = [];
  const writes: Array<{ key: string; value: string; ttl: number }> = [];
  const store: EntityCacheStore = {
    get: async (key) => {
      calls.push(`get:${key}`);
      return options.get ? options.get() : null;
    },
    set: async (key, value, ttl) => {
      calls.push('set');
      writes.push({ key, value, ttl });
      if (options.set) await options.set();
    },
  };
  const registry = {
    resolve: jest.fn(async () => {
      calls.push('db');
      return options.resolve ? options.resolve() : outcome();
    }),
  };
  const cached = new CachedEntityRegistry(registry, store, 300, (o) => observations.push(o));
  return { cached, registry, calls, observations, writes };
}

describe('entityCacheKey — tenant / source-identity safe and privacy-minimized', () => {
  it('is orqentra:entity:src:{org}:{connector}:{sha256(model U+0000 id)}', () => {
    const hash = createHash('sha256').update(Buffer.from('res.partner' + String.fromCharCode(0) + '7', 'utf8')).digest('hex');
    expect(entityCacheKey(subject)).toBe(`orqentra:entity:src:${ORG}:${CONNECTOR}:${hash}`);
  });

  it('carries no name, model or record id', () => {
    const key = entityCacheKey({ ...subject, sourceModel: 'res.partner', sourceId: 'ACME-CUSTOMER-77' });
    expect(key).not.toMatch(/res\.partner|ACME|acme|Trading/);
  });

  it('separates every identity component (and the model / id boundary)', () => {
    const base = entityCacheKey(subject);
    expect(entityCacheKey({ ...subject, organizationId: '5e130000-0000-4000-8000-0000000000b2' })).not.toBe(base);
    expect(entityCacheKey({ ...subject, connectorId: '5e13c000-0000-4000-8000-0000000000a2' })).not.toBe(base);
    expect(entityCacheKey({ ...subject, sourceModel: 'product.template' })).not.toBe(base);
    expect(entityCacheKey({ ...subject, sourceId: '8' })).not.toBe(base);
    expect(entityCacheKey({ ...subject, sourceModel: 'ab', sourceId: 'c' })).not.toBe(
      entityCacheKey({ ...subject, sourceModel: 'a', sourceId: 'bc' }),
    );
  });

  it('does not depend on the name or source_system (they are not identity)', () => {
    const renamed: EntitySubject = { ...subject, subjectName: 'Other', sourceSystem: 'bc' };
    expect(entityCacheKey(renamed)).toBe(entityCacheKey(subject));
  });
});

describe('cache value codec', () => {
  const entry = { canonicalId: CANONICAL, canonicalType: 'party' as const, canonicalName: 'Acme Trading', subjectEvidenceDigest: digestOf(subject) };

  it('round-trips the exact shape', () => {
    expect(decodeEntityCacheValue(encodeEntityCacheValue(entry))).toEqual(entry);
  });

  it.each([
    ['not JSON', '{'],
    ['an array', '[]'],
    ['null', 'null'],
    ['a wrong version', encodeEntityCacheValue(entry).replace('"v":1', '"v":2')],
    ['an ent_proposed id', encodeEntityCacheValue({ ...entry, canonicalId: 'ent_proposed_x' })],
    ['an unknown type', encodeEntityCacheValue(entry).replace('"party"', '"unknown"')],
    ['an empty name', encodeEntityCacheValue({ ...entry, canonicalName: '' })],
    ['a malformed digest', encodeEntityCacheValue({ ...entry, subjectEvidenceDigest: 'v1:xyz' })],
    ['an extra field', JSON.stringify({ ...JSON.parse(encodeEntityCacheValue(entry)), negative: true })],
  ])('decodes %s as a MISS (null), never an exception', (_label, raw) => {
    expect(decodeEntityCacheValue(raw)).toBeNull();
  });
});

describe('CachedEntityRegistry — positive cache semantics', () => {
  const hitValue = (s = subject, type: EntitySubject['entityType'] = 'party') =>
    encodeEntityCacheValue({ canonicalId: CANONICAL, canonicalType: type, canonicalName: 'Acme Trading', subjectEvidenceDigest: digestOf(s, type) });

  it('a positive hit with the current digest resolves exact_cache without PostgreSQL', async () => {
    const h = harness({ get: async () => hitValue() });
    const result = await h.cached.resolve(subject);
    expect(result).toMatchObject({ canonicalId: CANONICAL, status: 'resolved', method: 'exact', decision: 'exact_cache' });
    expect(h.registry.resolve).not.toHaveBeenCalled();
    expect(h.writes).toEqual([]);
  });

  it('a hit with a DIFFERENT digest (the subject was renamed) falls through to PostgreSQL', async () => {
    const h = harness({ get: async () => hitValue() });
    await h.cached.resolve({ ...subject, subjectName: 'Acme Traders' });
    expect(h.registry.resolve).toHaveBeenCalledTimes(1);
  });

  it('a hit whose registry type differs from the carrier reports drift; the registry type wins', async () => {
    const h = harness({ get: async () => hitValue(subject, 'person') });
    const result = await h.cached.resolve(subject);
    expect(result).toMatchObject({ canonicalType: 'person', entityTypeDrift: true, decision: 'exact_cache' });
  });

  it('a miss goes to PostgreSQL, then writes the COMMITTED outcome, in that order', async () => {
    const h = harness();
    const result = await h.cached.resolve(subject);
    expect(h.calls).toEqual([`get:${entityCacheKey(subject)}`, 'db', 'set']);
    expect(result).toEqual(outcome().resolution);
    expect(h.writes).toEqual([{ key: entityCacheKey(subject), value: hitValue(), ttl: 300 }]);
  });

  it('a store READ failure is a miss: PostgreSQL decides, observed as entity_cache_unavailable', async () => {
    const h = harness({ get: async () => { throw new Error('ECONNREFUSED'); } });
    const result = await h.cached.resolve(subject);
    expect(result.canonicalId).toBe(CANONICAL);
    expect(h.registry.resolve).toHaveBeenCalledTimes(1);
    expect(h.observations).toEqual(['entity_cache_unavailable']);
  });

  it('a corrupt value is a miss, observed as entity_cache_corrupt, and is overwritten', async () => {
    const h = harness({ get: async () => '{"canonical_id":' });
    await h.cached.resolve(subject);
    expect(h.registry.resolve).toHaveBeenCalledTimes(1);
    expect(h.observations).toEqual(['entity_cache_corrupt']);
    expect(h.writes).toHaveLength(1);
  });

  it('a store WRITE failure never undoes the committed decision', async () => {
    const h = harness({ set: async () => { throw new Error('READONLY'); } });
    const result = await h.cached.resolve(subject);
    expect(result).toEqual(outcome().resolution);
    expect(h.observations).toEqual(['entity_cache_write_failed']);
  });

  it('a PostgreSQL failure throws and caches nothing (no negative entry, no fallback)', async () => {
    const h = harness({ resolve: async () => { throw new EntityRegistryFailure('statement'); } });
    await expect(h.cached.resolve(subject)).rejects.toBeInstanceOf(EntityRegistryFailure);
    expect(h.writes).toEqual([]);
  });

  it('the cache is never authority: a hit for another connector or source id is a different key', async () => {
    const seen: string[] = [];
    const store: EntityCacheStore = { get: async (k) => (seen.push(k), null), set: async () => undefined };
    const cached = new CachedEntityRegistry({ resolve: async () => outcome() }, store, 60);
    await cached.resolve(subject);
    await cached.resolve({ ...subject, connectorId: '5e13c000-0000-4000-8000-0000000000a2' });
    expect(new Set(seen).size).toBe(2);
  });

  it('refuses a non-positive TTL', () => {
    const store: EntityCacheStore = { get: async () => null, set: async () => undefined };
    expect(() => new CachedEntityRegistry({ resolve: async () => outcome() }, store, 0)).toThrow();
    expect(() => new CachedEntityRegistry({ resolve: async () => outcome() }, store, 1.5)).toThrow();
  });
});
