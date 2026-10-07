import type { EntityCacheStore } from '../entity-registry/entity-cache';
import type { RedisService } from '../redis/redis.service';

/**
 * BUILD ORDER STEP 13, S13-4 — the S13-3 EntityCacheStore over the EXISTING RedisService (no second client).
 *
 * Every call is bounded: ioredis queues commands while disconnected, so an unbounded wait would turn a Redis outage
 * into an entity-resolution stall. A command that has not settled within the bound REJECTS; the caller treats a read
 * rejection as a miss and a write rejection as a skipped write — PostgreSQL decides either way.
 *
 * Keys are the S13-3 `orqentra:entity:src:…` keys, disjoint from the routing (`routing:{org}`) and legacy placeholder
 * (`entity:{org}:…`) keys.
 */
export const ENTITY_CACHE_COMMAND_TIMEOUT_MS = 1000;

function bounded<T>(operation: Promise<T>, ms: number): Promise<T> {
  let timer: NodeJS.Timeout | undefined;
  const timeout = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error('entity cache command timed out')), ms);
  });
  return Promise.race([operation, timeout]).finally(() => clearTimeout(timer));
}

export class RedisEntityCacheStore implements EntityCacheStore {
  constructor(
    private readonly redis: Pick<RedisService, 'get' | 'set'>,
    private readonly timeoutMs: number = ENTITY_CACHE_COMMAND_TIMEOUT_MS,
  ) {}

  get(key: string): Promise<string | null> {
    return bounded(this.redis.get(key), this.timeoutMs);
  }

  set(key: string, value: string, ttlSec: number): Promise<void> {
    return bounded(this.redis.set(key, value, ttlSec), this.timeoutMs);
  }
}
