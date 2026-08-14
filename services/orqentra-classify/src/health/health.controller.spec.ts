import { HealthController } from './health.controller';

describe('HealthController (orqentra-classify)', () => {
  const makeKafka = (connected: boolean, last: Date | null = null) => ({
    isConnected: () => connected,
    getLastProcessedAt: () => last,
  }) as any;

  it('/health stays liveness-only', () => {
    const body = new HealthController(makeKafka(false)).check();
    expect(body.status).toBe('ok');
    expect(body.service).toBe('orqentra-classify');
    expect(body).not.toHaveProperty('ready');
  });

  it('Kafka consumer state controls readiness', () => {
    expect(new HealthController(makeKafka(true)).ready().ready).toBe(true);

    const down = new HealthController(makeKafka(false)).ready();
    expect(down.ready).toBe(false);
    expect(down.status).toBe('degraded');
    expect(down.kafka_connected).toBe(false);
  });

  it('reports last_processed_at as null while idle and ISO after processing', () => {
    expect(new HealthController(makeKafka(true)).ready().last_processed_at).toBeNull();

    const when = new Date('2026-08-14T09:00:00.000Z');
    expect(new HealthController(makeKafka(true, when)).ready().last_processed_at).toBe(when.toISOString());
  });

  it('does not fabricate a Redis status it never probes', () => {
    // This service has no Redis implementation; inventing redis_connected would be a lie.
    expect(new HealthController(makeKafka(true)).ready()).not.toHaveProperty('redis_connected');
  });

  it('exposes no brokers, credentials or connection strings', () => {
    const json = JSON.stringify(new HealthController(makeKafka(true)).ready());
    for (const forbidden of ['9092', 'localhost', 'password', 'broker', '://']) {
      expect(json.toLowerCase()).not.toContain(forbidden.toLowerCase());
    }
  });
});
