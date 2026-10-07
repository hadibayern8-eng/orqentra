import { decodeEntityCacheValue, encodeEntityCacheValue, EntityCacheStore, entityCacheKey } from '../entity-registry/entity-cache';
import { subjectEvidenceDigest } from '../entity-registry/evidence-digest';
import { entityNameKey } from '../entity-registry/name-key';
import { EntityRegistryFailure } from '../entity-registry/registry-errors';
import { EntityRegistryResolution, RegistryOutcome } from '../entity-registry/registry-result';
import { EntitySubject } from '../entity-registry/subject-carrier';
import { PersistentEntityResolver, PersistentResolverObservation } from './persistent-entity-resolver';

/**
 * S13-4 — the mounted resolver. PostgreSQL decides EVERY eligible subject; a cache hit is only a hint that is
 * confirmed or overwritten, so a retired (merged) canonical can never be emitted from the cache.
 */

const ORG = '5e130000-0000-4000-8000-0000000000a1';
const CONNECTOR = '5e13c000-0000-4000-8000-0000000000a1';
const OLD = 'ent_5e13e000-0000-4000-8000-0000000000a1';
const SURVIVOR = 'ent_5e13e000-0000-4000-8000-0000000000b2';

const subject: EntitySubject = {
  organizationId: ORG, connectorId: CONNECTOR, sourceSystem: 'odoo', sourceModel: 'res.partner', sourceId: '7',
  entityType: 'party', subjectName: 'Acme Trading',
};
const DIGEST = subjectEvidenceDigest({
  organizationId: ORG, connectorId: CONNECTOR, sourceModel: 'res.partner', sourceId: '7', registryEntityType: 'party',
  nameKey: entityNameKey('Acme Trading'),
});

const exactDb = (canonicalId: string, name = 'Acme Trading'): RegistryOutcome => ({
  resolution: {
    canonicalId, canonicalType: 'party', canonicalName: name, status: 'resolved', method: 'exact', decision: 'exact_db',
    proposal: 'none', reevaluation: null, supersededPendingProposal: false, entityTypeDrift: false,
  },
  subjectEvidenceDigest: DIGEST,
});
const cached = (canonicalId: string) =>
  encodeEntityCacheValue({ canonicalId, canonicalType: 'party', canonicalName: 'Acme Trading', subjectEvidenceDigest: DIGEST });

function setup(options: { hit?: string | null; getFails?: boolean; setFails?: boolean; outcome?: () => Promise<RegistryOutcome> }) {
  const order: string[] = [];
  const observed: PersistentResolverObservation[] = [];
  const written: Array<{ key: string; value: string; ttl: number }> = [];
  const store: EntityCacheStore = {
    get: async () => {
      order.push('cache.get');
      if (options.getFails) throw new Error('timed out');
      return options.hit ?? null;
    },
    set: async (key, value, ttl) => {
      order.push('cache.set');
      if (options.setFails) throw new Error('READONLY');
      written.push({ key, value, ttl });
    },
  };
  const registry = {
    resolve: jest.fn(async () => {
      order.push('db');
      return options.outcome ? options.outcome() : exactDb(OLD);
    }),
  };
  const resolver = new PersistentEntityResolver(registry, store, 300, (o) => observed.push(o));
  return { resolver, registry, order, observed, written };
}

describe('PersistentEntityResolver — PostgreSQL is the liveness authority', () => {
  it('a cache hit is CONFIRMED by PostgreSQL before it is used (decision exact_cache, no rewrite)', async () => {
    const s = setup({ hit: cached(OLD) });
    const r = await s.resolver.resolve(subject);
    expect(s.order).toEqual(['cache.get', 'db']);
    expect(r).toMatchObject({ canonicalId: OLD, decision: 'exact_cache', status: 'resolved', method: 'exact' });
  });

  it('a cached canonical since MERGED: the survivor is emitted, never the retired id, and the cache is refreshed', async () => {
    const s = setup({ hit: cached(OLD), outcome: async () => exactDb(SURVIVOR, 'Acme Group') });
    const r = await s.resolver.resolve(subject);
    expect(r.canonicalId).toBe(SURVIVOR);
    expect(JSON.stringify(r)).not.toContain(OLD);
    expect(s.order).toEqual(['cache.get', 'db', 'cache.set']);
    expect(decodeEntityCacheValue(s.written[0].value)?.canonicalId).toBe(SURVIVOR);
    expect(s.observed).toEqual(['entity_cache_stale_corrected']);
  });

  it('PostgreSQL unavailable on a cache hit THROWS: the cached identity is never emitted, nothing is written', async () => {
    const s = setup({ hit: cached(OLD), outcome: async () => { throw new EntityRegistryFailure('connect'); } });
    await expect(s.resolver.resolve(subject)).rejects.toBeInstanceOf(EntityRegistryFailure);
    expect(s.written).toEqual([]);
    expect(s.resolver.isDatabaseHealthy()).toBe(false);
  });

  it('a miss writes the committed outcome AFTER PostgreSQL, under the privacy-safe key', async () => {
    const s = setup({});
    await s.resolver.resolve(subject);
    expect(s.order).toEqual(['cache.get', 'db', 'cache.set']);
    expect(s.written[0]).toEqual({ key: entityCacheKey(subject), value: cached(OLD), ttl: 300 });
    expect(s.written[0].key).not.toMatch(/Acme|res\.partner|:7$/);
  });

  it('a Redis read failure is a miss: PostgreSQL still resolves', async () => {
    const s = setup({ getFails: true });
    expect((await s.resolver.resolve(subject)).canonicalId).toBe(OLD);
    expect(s.observed).toEqual(['entity_cache_unavailable']);
  });

  it('a Redis write failure keeps the committed decision', async () => {
    const s = setup({ setFails: true });
    expect((await s.resolver.resolve(subject)).canonicalId).toBe(OLD);
    expect(s.observed).toEqual(['entity_cache_write_failed']);
  });

  it('a corrupt cache value is a miss and is overwritten', async () => {
    const s = setup({ hit: '{"v":1' });
    await s.resolver.resolve(subject);
    expect(s.observed).toEqual(['entity_cache_corrupt']);
    expect(s.written).toHaveLength(1);
  });

  it('a hit whose evidence changed is not "confirmed": the re-evaluated outcome is returned and rewritten', async () => {
    const reevaluated: RegistryOutcome = {
      ...exactDb(OLD),
      resolution: { ...exactDb(OLD).resolution, reevaluation: 'reevaluated_proposal' } as EntityRegistryResolution,
    };
    const s = setup({ hit: cached(OLD), outcome: async () => reevaluated });
    const r = await s.resolver.resolve(subject);
    expect(r.decision).toBe('exact_db');
    expect(s.written).toHaveLength(1);
  });

  it('readiness recovers after the next successful decision', async () => {
    let fail = true;
    const s = setup({ outcome: async () => { if (fail) throw new EntityRegistryFailure('statement'); return exactDb(OLD); } });
    await s.resolver.resolve(subject).catch(() => undefined);
    expect(s.resolver.isDatabaseHealthy()).toBe(false);
    fail = false;
    await s.resolver.resolve(subject);
    expect(s.resolver.isDatabaseHealthy()).toBe(true);
  });
});
