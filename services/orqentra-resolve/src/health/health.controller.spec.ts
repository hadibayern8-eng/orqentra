import { HealthController } from './health.controller';

/**
 * Readiness is derived from state each service already maintains in-process, so these
 * tests drive that state directly - no real Kafka, Redis or broker is required.
 */
describe('HealthController (orqentra-resolve)', () => {
  const makeKafka = (connected: boolean, last: Date | null = null) => ({
    isConnected: () => connected,
    getLastProcessedAt: () => last,
  }) as any;
  const makeRedis = (connected: boolean) => ({ isConnected: () => connected }) as any;

  it('/health stays liveness-only and never reports dependency state', () => {
    const c = new HealthController(makeKafka(false), makeRedis(false));
    const body = c.check();

    expect(body.status).toBe('ok');
    expect(body.service).toBe('orqentra-resolve');
    expect(body).not.toHaveProperty('kafka_connected');
    expect(body).not.toHaveProperty('redis_connected');
    expect(body).not.toHaveProperty('ready');
  });

  it('is ready when Kafka and Redis are both connected', () => {
    const body = new HealthController(makeKafka(true), makeRedis(true)).ready();

    expect(body.ready).toBe(true);
    expect(body.status).toBe('ok');
    expect(body.kafka_connected).toBe(true);
    expect(body.redis_connected).toBe(true);
  });

  it('is NOT ready when Kafka is disconnected', () => {
    const body = new HealthController(makeKafka(false), makeRedis(true)).ready();
    expect(body.ready).toBe(false);
    expect(body.status).toBe('degraded');
    expect(body.kafka_connected).toBe(false);
  });

  it('is NOT ready when Redis is disconnected', () => {
    const body = new HealthController(makeKafka(true), makeRedis(false)).ready();
    expect(body.ready).toBe(false);
    expect(body.redis_connected).toBe(false);
  });

  it('reports last_processed_at as null while idle, and a real ISO timestamp after processing', () => {
    expect(new HealthController(makeKafka(true), makeRedis(true)).ready().last_processed_at).toBeNull();

    const when = new Date('2026-08-14T09:00:00.000Z');
    const body = new HealthController(makeKafka(true, when), makeRedis(true)).ready();
    expect(body.last_processed_at).toBe(when.toISOString());
  });

  it('exposes no brokers, credentials, connection strings or consumer internals', () => {
    const json = JSON.stringify(new HealthController(makeKafka(true), makeRedis(true)).ready());

    // 'redis_connected' is an intended safe FIELD NAME, so the check targets actual
    // secret material and infrastructure addresses rather than the word itself.
    for (const forbidden of ['9092', '6379', 'localhost', 'password', 'broker', 'KAFKA_BROKERS', 'REDIS_PASSWORD', '://']) {
      expect(json.toLowerCase()).not.toContain(forbidden.toLowerCase());
    }
    expect(json).not.toContain('consumer_group');
    expect(json).not.toContain('active_members');
  });

  describe('S13-4 persistent entity registry', () => {
    const registry = (healthy: boolean) => ({ isDatabaseHealthy: () => healthy }) as any;

    it('disabled (null): readiness is byte-identical to the legacy response', () => {
      const legacy = new HealthController(makeKafka(true), makeRedis(true)).ready();
      const disabled = new HealthController(makeKafka(true), makeRedis(true), null).ready();
      expect(Object.keys(disabled)).toEqual(Object.keys(legacy));
      expect(disabled).not.toHaveProperty('entity_registry_persistent');
    });

    it('enabled + healthy database: ready, with a boolean field only', () => {
      const body = new HealthController(makeKafka(true), makeRedis(true), registry(true)).ready();
      expect(body).toMatchObject({ ready: true, status: 'ok', entity_registry_persistent: true, entity_registry_database_healthy: true });
    });

    it('enabled + a failed registry operation: NOT ready', () => {
      const body = new HealthController(makeKafka(true), makeRedis(true), registry(false)).ready();
      expect(body).toMatchObject({ ready: false, status: 'degraded', entity_registry_database_healthy: false });
      expect(JSON.stringify(body)).not.toMatch(/postgres|5432|orqentra_resolve|password/i);
    });
  });
});
