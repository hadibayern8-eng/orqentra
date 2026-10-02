import 'reflect-metadata';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { Test, TestingModule } from '@nestjs/testing';
import { Admin, Consumer, Kafka, Producer } from 'kafkajs';
import Redis from 'ioredis';
import { KafkaConsumerService } from '../kafka/kafka.consumer';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { CONNECTOR_CONTRACT_LOOKUP } from '../database/contract-database.module';
import { contractFromRow } from '../contract/connector-event-contract';

/**
 * E3 mounted declaration enforcement in validate. This suite is about Kafka/Redis delivery semantics, not the
 * PostgreSQL read, so the ONE contract-lookup token is bound to an explicit test double whose stored contract declares
 * exactly this suite's source system and event type. The real PgConnectorContractLookup, mounted through AppModule,
 * is proved against real PostgreSQL by scripts/test-validate-enforcement-harness.ps1.
 */
const DECLARING_LOOKUP = {
  lookup: async () => contractFromRow('dgtest', [{ event_type: 'dgtest_event' }]),
};
import { ValidationService } from './validation.service';

/**
 * REAL-KAFKA delivery-integrity proof for orqentra-validate (Platform Pipeline Hardening).
 *
 * Runs ONLY under scripts/test-validate-delivery-harness.ps1, which starts a DISPOSABLE Kafka broker
 * (its own per-run CLUSTER_ID, auto topic creation disabled) and a DISPOSABLE Redis, on their own
 * Docker network and ports. Without that environment the suite is skipped. It refuses to run unless
 * the broker it reaches reports the harness's own cluster id, so it can never touch real development.
 *
 * What is proved, against the real consumer, real ValidationService, real producer and real Redis:
 *   1. the validated topic is ABSENT, so the downstream send genuinely fails; the source offset is NOT
 *      committed and the dedup key is NOT written;
 *   2. the topic is created; the SAME record is redelivered and published with the SAME event_id; the
 *      key is written and the offset committed;
 *   3. a second raw record with the same idempotency key is skipped as a true duplicate;
 *   4. with Redis stopped, a new record is neither published nor committed; once Redis is back it is.
 */
const env = {
  brokers: process.env.VALIDATE_DELIVERY_KAFKA_BROKERS,
  clusterId: process.env.VALIDATE_DELIVERY_CLUSTER_ID,
  redisPort: process.env.VALIDATE_DELIVERY_REDIS_PORT,
  redisContainer: process.env.VALIDATE_DELIVERY_REDIS_CONTAINER,
  runId: process.env.VALIDATE_DELIVERY_RUN_ID,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const describeReal = configured ? describe : describe.skip;

const REAL_DEV_PORTS = ['9092', '29092', '6379'];
const REAL_DEV_CONTAINERS = ['orqentra-kafka', 'orqentra-redis'];

async function waitFor<T>(what: string, probe: () => Promise<T | undefined>, timeoutMs: number): Promise<T> {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    const v = await probe();
    if (v !== undefined) return v;
    if (Date.now() > deadline) throw new Error(`timed out waiting for: ${what}`);
    await new Promise((r) => setTimeout(r, 250));
  }
}

describeReal('validate delivery integrity against REAL Kafka and Redis (disposable)', () => {
  jest.setTimeout(300_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  const rawTopic = `orqentra.raw.events.dgtest${run}`; // matches validate's raw-topic subscription
  const validatedTopic = `orqentra.dgtest.${run}.validated`;
  const dlqTopic = `orqentra.dgtest.${run}.dlq`;
  const groupId = `orqentra-dgtest-validate-${run}`;

  let kafka: Kafka;
  let admin: Admin;
  let rawProducer: Producer;
  let observer: Consumer | undefined;
  let redisProbe: Redis;
  let app: TestingModule;
  const publishFailures: string[] = [];
  const observed: Array<{ event_id: string; source_idempotency_key: string }> = [];

  // Retries transient coordinator errors (a fresh broker creates __consumer_offsets lazily), then
  // THROWS: an unreadable offset must never be mistaken for "not committed".
  const committedOffset = async (): Promise<string> => {
    let lastError: unknown;
    for (let i = 0; i < 60; i++) {
      try {
        const [t] = await admin.fetchOffsets({ groupId, topics: [rawTopic] });
        return t.partitions.find((p) => p.partition === 0)?.offset ?? '-1';
      } catch (e) {
        lastError = e;
        await new Promise((r) => setTimeout(r, 500));
      }
    }
    throw lastError;
  };
  // The committed offset once the consumer is proven live; every later expectation is relative to it.
  let base = 0;
  const at = (n: number) => String(base + n);

  const rawEvent = (eventId: string, idempotencyKey: string) => ({
    event_id: eventId,
    source_idempotency_key: idempotencyKey,
    processing_time: new Date().toISOString(),
    arrival_lag_sec: 1,
    organization_id: '00000000-0000-4000-8000-00000000d001',
    connector_id: '00000000-0000-4000-8000-00000000c001',
    event_time: new Date().toISOString(),
    source_category: 'erp',
    source_system: 'dgtest',
    source_raw: 'dgtest/record',
    payload: { _source_event_type: 'dgtest_event', n: eventId },
  });

  const produceRaw = async (ev: ReturnType<typeof rawEvent>) => {
    await rawProducer.send({
      topic: rawTopic,
      messages: [{
        key: `${ev.organization_id}:${ev.connector_id}`,
        value: JSON.stringify(ev),
        // The approved raw envelope (five pipeline headers + the H1c-F5 raw-hop fence): validate verifies it before any
        // body work.
        headers: {
          schema_version: '1',
          organization_id: ev.organization_id,
          request_id: randomUUID(),
          service_name: 'orqentra-ingest',
          produced_at: new Date().toISOString(),
          event_type_fence_generation: '1',
        },
      }],
    });
  };

  beforeAll(async () => {
    // ── Disposable-target fence: refuse anything that could be real development ──
    const brokerPorts = env.brokers!.split(',').map((b) => b.split(':').pop()!);
    if (brokerPorts.some((p) => REAL_DEV_PORTS.includes(p)) || REAL_DEV_PORTS.includes(env.redisPort!)
        || REAL_DEV_CONTAINERS.includes(env.redisContainer!) || run.length < 8) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }

    kafka = new Kafka({ clientId: `dgtest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    const cluster = await admin.describeCluster();
    if (cluster.clusterId !== env.clusterId) {
      throw new Error('Refusing to run: the broker is not the harness\'s disposable cluster.');
    }

    await admin.createTopics({
      waitForLeaders: true,
      topics: [{ topic: rawTopic, numPartitions: 1 }, { topic: dlqTopic, numPartitions: 1 }],
    });
    const topics = await admin.listTopics();
    expect(topics).not.toContain(validatedTopic); // deliberately absent: the downstream send must fail

    rawProducer = kafka.producer();
    await rawProducer.connect();
    redisProbe = new Redis({ host: '127.0.0.1', port: Number(env.redisPort), lazyConnect: false, maxRetriesPerRequest: 1 });

    // The service reads its configuration from the environment at construction.
    Object.assign(process.env, {
      KAFKA_BROKERS: env.brokers,
      KAFKA_CLIENT_ID: `orqentra-validate-dgtest-${run}`,
      KAFKA_CONSUMER_GROUP: groupId,
      KAFKA_VALIDATED_TOPIC: validatedTopic,
      KAFKA_DLQ_TOPIC: dlqTopic,
      REDIS_HOST: '127.0.0.1',
      REDIS_PORT: env.redisPort,
      DEDUP_TTL_SEC: '3600',
    });

    app = await Test.createTestingModule({
      providers: [
        KafkaProducerService,
        RedisService,
        { provide: CONNECTOR_CONTRACT_LOOKUP, useValue: DECLARING_LOOKUP },
        ValidationService,
        KafkaConsumerService,
      ],
    }).compile();

    // Pass-through spy: the REAL publish runs; only its outcomes are recorded.
    const producer = app.get(KafkaProducerService);
    const realPublish = producer.publish.bind(producer);
    jest.spyOn(producer, 'publish').mockImplementation(async (opts: KafkaPublishOptions) => {
      try {
        await realPublish(opts);
      } catch (e) {
        publishFailures.push(opts.topic);
        throw e;
      }
    });

    await app.init();

    // WARM-UP. The service subscribes with fromBeginning:false, so a record produced before its group
    // join completes is never seen. Produce a schema-INVALID record (it goes to the disposable DLQ and
    // marks no key) until the group commits past one: only then is the consumer live and positioned.
    const deadline = Date.now() + 120_000;
    while (base === 0) {
      await rawProducer.send({ topic: rawTopic, messages: [{ key: 'warmup', value: '{"warmup":true}' }] });
      const until = Date.now() + 5_000;
      while (Date.now() < until && base === 0) {
        const c = Number(await committedOffset());
        if (c > 0) base = c;
        else await new Promise((r) => setTimeout(r, 250));
      }
      if (Date.now() > deadline) throw new Error('the validate consumer never became live');
    }
    // Let any warm-up record still in flight commit, so the baseline is final.
    await new Promise((r) => setTimeout(r, 3_000));
    base = Number(await committedOffset());
  });

  afterAll(async () => {
    await app?.close();
    await observer?.disconnect();
    await rawProducer?.disconnect();
    redisProbe?.disconnect();
    await admin?.disconnect();
  });

  const startObserver = async () => {
    observer = kafka.consumer({ groupId: `${groupId}-observer` });
    await observer.connect();
    await observer.subscribe({ topics: [validatedTopic], fromBeginning: true });
    await observer.run({
      eachMessage: async ({ message }) => {
        observed.push(JSON.parse(message.value!.toString()));
      },
    });
  };

  const R1 = randomUUID();
  const KEY1 = `dgtest-key-1-${randomUUID()}`;

  it('1. a FAILED downstream send leaves the source offset uncommitted and the dedup key unwritten', async () => {
    await produceRaw(rawEvent(R1, KEY1));

    await waitFor('a real publish failure on the absent validated topic',
      async () => (publishFailures.includes(validatedTopic) ? true : undefined), 120_000);

    expect(await committedOffset()).toBe(at(0));
    expect(await redisProbe.exists(`dedup:${KEY1}`)).toBe(0);
  });

  it('2. once the topic exists, the SAME record is redelivered and published with the SAME event_id; key written, offset committed', async () => {
    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: validatedTopic, numPartitions: 1 }] });
    await startObserver();

    await waitFor('the redelivered event on the validated topic',
      async () => (observed.some((e) => e.event_id === R1) ? true : undefined), 180_000);
    await waitFor('the source offset committed past the record',
      async () => ((await committedOffset()) === at(1) ? true : undefined), 60_000);

    // Every copy is the same record: an ambiguous send may add a copy, never a different event_id.
    expect(observed.length).toBeGreaterThanOrEqual(1);
    expect(observed.every((e) => e.event_id === R1 && e.source_idempotency_key === KEY1)).toBe(true);

    expect(await redisProbe.exists(`dedup:${KEY1}`)).toBe(1);
    const ttl = await redisProbe.ttl(`dedup:${KEY1}`);
    expect(ttl).toBeGreaterThan(3500);
    expect(ttl).toBeLessThanOrEqual(3600);
  });

  it('3. a second raw record with the same idempotency key is skipped as a true duplicate, and committed', async () => {
    const before = observed.length;
    const R2 = randomUUID();
    await produceRaw(rawEvent(R2, KEY1));

    await waitFor('the duplicate committed', async () => ((await committedOffset()) === at(2) ? true : undefined), 60_000);
    await new Promise((r) => setTimeout(r, 3_000)); // let any stray publish surface before asserting absence

    expect(observed.some((e) => e.event_id === R2)).toBe(false);
    expect(observed.length).toBe(before);
  });

  it('4. with Redis DOWN a new record is neither published nor committed; after Redis returns it is', async () => {
    const R3 = randomUUID();
    const KEY3 = `dgtest-key-3-${randomUUID()}`;

    execFileSync('docker', ['stop', env.redisContainer!], { stdio: 'ignore' });
    try {
      await produceRaw(rawEvent(R3, KEY3));
      // Long enough for the service's Redis pre-check to exhaust its retries and fail at least once.
      await new Promise((r) => setTimeout(r, 20_000));

      expect(observed.some((e) => e.event_id === R3)).toBe(false);
      expect(await committedOffset()).toBe(at(2));
    } finally {
      execFileSync('docker', ['start', env.redisContainer!], { stdio: 'ignore' });
    }

    await waitFor('the record processed after Redis recovered',
      async () => (observed.some((e) => e.event_id === R3) ? true : undefined), 180_000);
    await waitFor('the offset committed after recovery',
      async () => ((await committedOffset()) === at(3) ? true : undefined), 60_000);
    await waitFor('the dedup key written after recovery',
      async () => ((await redisProbe.exists(`dedup:${KEY3}`)) === 1 ? true : undefined), 30_000);
  });
});
