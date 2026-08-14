import { HealthController } from './health.controller';

describe('HealthController (orqentra-ingest)', () => {
  const makeProducer = (connected: boolean, last: Date | null = null) => ({
    isConnected: () => connected,
    getLastAcceptedAt: () => last,
  }) as any;

  it('/health stays liveness-only', () => {
    const body = new HealthController(makeProducer(false)).check();
    expect(body.status).toBe('ok');
    expect(body.service).toBe('orqentra-ingest');
    expect(body).not.toHaveProperty('ready');
  });

  it('is ready when the producer is connected', () => {
    const body = new HealthController(makeProducer(true)).ready();
    expect(body.ready).toBe(true);
    expect(body.status).toBe('ok');
    expect(body.kafka_connected).toBe(true);
  });

  it('is NOT ready when the producer is disconnected', () => {
    const body = new HealthController(makeProducer(false)).ready();
    expect(body.ready).toBe(false);
    expect(body.kafka_connected).toBe(false);
  });

  it('reports the last accepted event timestamp, null until one arrives', () => {
    expect(new HealthController(makeProducer(true)).ready().last_processed_at).toBeNull();

    const when = new Date('2026-08-14T09:00:00.000Z');
    expect(new HealthController(makeProducer(true, when)).ready().last_processed_at).toBe(when.toISOString());
  });

  it('NEVER reports consumer metrics - ingest is an HTTP producer with no consumer group', () => {
    const body = new HealthController(makeProducer(true)).ready();

    expect(body).not.toHaveProperty('consumer_group');
    expect(body).not.toHaveProperty('active_members');
    expect(body).not.toHaveProperty('lag');
  });

  it('exposes no brokers, credentials or connection strings', () => {
    const json = JSON.stringify(new HealthController(makeProducer(true)).ready());
    for (const forbidden of ['9092', 'localhost', 'password', 'broker', '://']) {
      expect(json.toLowerCase()).not.toContain(forbidden.toLowerCase());
    }
  });
});
