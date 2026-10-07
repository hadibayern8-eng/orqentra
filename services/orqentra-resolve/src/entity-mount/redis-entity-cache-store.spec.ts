import { RedisEntityCacheStore } from './redis-entity-cache-store';

/** S13-4 — the cache store over the existing RedisService: delegation and bounded waits. */

describe('RedisEntityCacheStore', () => {
  it('delegates to RedisService get / set with the TTL', async () => {
    const redis = { get: jest.fn().mockResolvedValue('v'), set: jest.fn().mockResolvedValue(undefined) };
    const store = new RedisEntityCacheStore(redis);
    expect(await store.get('k')).toBe('v');
    await store.set('k', 'v2', 300);
    expect(redis.set).toHaveBeenCalledWith('k', 'v2', 300);
  });

  it('a command that never settles (Redis down, ioredis queueing) REJECTS within the bound', async () => {
    const never = new Promise<never>(() => undefined);
    const store = new RedisEntityCacheStore({ get: () => never, set: () => never }, 50);
    const started = Date.now();
    await expect(store.get('k')).rejects.toThrow('timed out');
    await expect(store.set('k', 'v', 1)).rejects.toThrow('timed out');
    expect(Date.now() - started).toBeLessThan(2000);
  });

  it('a Redis error propagates as a rejection (the resolver treats it as a miss)', async () => {
    const store = new RedisEntityCacheStore({ get: jest.fn().mockRejectedValue(new Error('ECONNREFUSED')), set: jest.fn() });
    await expect(store.get('k')).rejects.toThrow('ECONNREFUSED');
  });
});
