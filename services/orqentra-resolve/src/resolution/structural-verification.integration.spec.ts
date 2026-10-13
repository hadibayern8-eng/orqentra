import 'reflect-metadata';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import Redis from 'ioredis';
import { Test, TestingModule } from '@nestjs/testing';
import { Admin, Consumer, IHeaders, Kafka, Producer } from 'kafkajs';
import { KafkaConsumerService } from '../kafka/kafka.consumer';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { EntityRegistryService } from '../entity/entity-registry.service';
import { RoutingConfigService } from '../routing/routing-config.service';
import { GRAPH_ROUTE_READER } from '../routing/graph-route';
import { ResolutionService, ValidatedKafkaRecord } from './resolution.service';

/**
 * REAL-KAFKA proof of resolve's SAFE REFUSAL and five-header verification (Platform Pipeline Hardening).
 *
 * Runs ONLY under scripts/test-resolve-structural-harness.ps1: a DISPOSABLE KRaft broker (per-run CLUSTER_ID, auto
 * topic creation disabled) and a DISPOSABLE Redis on their own network and ports. Without that environment the suite
 * is skipped; it refuses to run unless the broker reports the harness's own cluster id.
 *
 * Everything is observed from the broker and the disposable Redis — committed offsets (admin.fetchOffsets), the
 * resolved and DLQ topics, Redis keys, and valid SENTINEL records produced behind poison records:
 *   1. with the DLQ ABSENT, a malformed-JSON record is NOT committed, IS redelivered, blocks its sentinel;
 *   2. once the DLQ exists it is DLQ'd as MESSAGE_NOT_JSON, then the offset and the sentinel move;
 *   3. every structural / body defect is DLQ'd with its closed reason, never resolved; the mismatch touched NO
 *      tenant-scoped Redis key;
 *   4. headers arrive as real KafkaJS runtime values;
 *   5. every DLQ record is the canonical record on orqentra.dlq.pipeline (schema, key, headers, verified-only org);
 *   6. a valid opaque request id is resolved with that id;
 *   7. Redis DOWN: a valid record is neither resolved, DLQ'd nor committed; after recovery it is resolved;
 *   8. resolved topic ABSENT: a valid record is neither DLQ'd nor committed; once the topic exists it is resolved.
 */
const env = {
  brokers: process.env.RESOLVE_STRUCTURAL_KAFKA_BROKERS,
  clusterId: process.env.RESOLVE_STRUCTURAL_CLUSTER_ID,
  redisPort: process.env.RESOLVE_STRUCTURAL_REDIS_PORT,
  redisContainer: process.env.RESOLVE_STRUCTURAL_REDIS_CONTAINER,
  kafkaContainer: process.env.RESOLVE_STRUCTURAL_KAFKA_CONTAINER,
  runId: process.env.RESOLVE_STRUCTURAL_RUN_ID,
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

const ORG_A = '00000000-0000-4000-8000-00000000a0a1';
const ORG_B = '00000000-0000-4000-8000-00000000b0b2';
const CONNECTOR = '00000000-0000-4000-8000-00000000c0c1';

describeReal('resolve safe refusal against REAL Kafka and Redis (disposable)', () => {
  jest.setTimeout(600_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  const inputTopic = `orqentra.rstest.${run}.validated`;
  const resolvedTopic = `orqentra.rstest.${run}.resolved`;
  const dlqTopic = 'orqentra.dlq.pipeline'; // the CANONICAL topic, by the service's own default (disposable broker)
  const groupId = `orqentra-rstest-resolve-${run}`;

  let kafka: Kafka;
  let admin: Admin;
  let producer: Producer;
  let redis: Redis;
  let app: TestingModule;
  const routeReader = { readServingRoute: jest.fn(async (organizationId: string) => ({ organizationId, engine: 'age' as const })) };
  let resolvedObserver: Consumer | undefined;
  let dlqObserver: Consumer | undefined;

  const publishFailures: string[] = [];
  const resolved: Array<{ value: Record<string, unknown>; headers: Record<string, string> }> = [];
  const dlq: Array<{ key: string | null; headers: Record<string, string>; value: Record<string, unknown> }> = [];
  const seen: Array<{ offset: string; valueIsNull: boolean; shapes: Record<string, string> }> = [];
  const conformsToContract = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(
    JSON.parse(readFileSync(join(__dirname, '..', '..', '..', '..', 'contracts', 'pipeline-dlq-record.schema.json'), 'utf8')),
  );

  const shapeOf = (v: unknown): string =>
    v === null ? 'null'
      : Buffer.isBuffer(v) ? (v.length === 0 ? 'empty-buffer' : 'buffer')
        : Array.isArray(v) ? `array:${v.map(shapeOf).join(',')}` : typeof v;

  const committedOffset = async (): Promise<number> => {
    let lastError: unknown;
    for (let i = 0; i < 60; i++) {
      try {
        const [t] = await admin.fetchOffsets({ groupId, topics: [inputTopic] });
        return Number(t.partitions.find((p) => p.partition === 0)?.offset ?? '-1');
      } catch (e) {
        lastError = e;
        await new Promise((r) => setTimeout(r, 500));
      }
    }
    throw lastError;
  };

  const body = (eventId: string, overrides: Record<string, unknown> = {}) => ({
    event_id: eventId,
    source_idempotency_key: `rstest-key-${eventId}`,
    processing_time: new Date().toISOString(),
    arrival_lag_sec: 1,
    is_late_arrival: false,
    validation_time: new Date().toISOString(),
    organization_id: ORG_A,
    connector_id: CONNECTOR,
    event_time: new Date().toISOString(),
    source_category: 'erp',
    source_system: 'rstest',
    source_raw: `rstest/${eventId}`,
    payload: { _source_event_type: 'rstest_event', n: eventId },
    ...overrides,
  });

  const envelope = (overrides: Record<string, unknown> = {}, omit: string[] = []): IHeaders => {
    const h: Record<string, unknown> = {
      schema_version: '1',
      organization_id: ORG_A,
      request_id: randomUUID(),
      service_name: 'orqentra-validate',
      produced_at: new Date().toISOString(),
      ...overrides,
    };
    for (const k of omit) delete h[k];
    return h as IHeaders;
  };

  const produce = async (value: string | null, headers: IHeaders): Promise<number> => {
    const [meta] = await producer.send({ topic: inputTopic, messages: [{ key: `${ORG_A}:${CONNECTOR}`, value, headers }] });
    return Number(meta.baseOffset);
  };
  const produceValid = async (eventId: string, headers: IHeaders = envelope()) => produce(JSON.stringify(body(eventId)), headers);

  /** A record whose produced_at header is genuinely NULL on the wire (KafkaJS's producer cannot encode one). */
  const produceWithNullProducedAt = async (eventId: string): Promise<number> => {
    const [before] = (await admin.fetchTopicOffsets(inputTopic)).filter((p) => p.partition === 0);
    const headers = [
      'schema_version=1', `organization_id=${ORG_A}`, `request_id=${randomUUID()}`,
      'service_name=orqentra-validate', 'produced_at=NULLMARKER',
    ].join(',');
    const port = env.brokers!.split(',')[0].split(':').pop();
    execFileSync('docker', [
      'exec', '-i', env.kafkaContainer!, 'kafka-console-producer',
      '--bootstrap-server', `localhost:${port}`, '--topic', inputTopic,
      '--property', 'parse.headers=true', '--property', 'parse.key=true',
      '--property', 'headers.key.separator==', '--property', 'null.marker=NULLMARKER',
    ], { input: `${headers}\t${ORG_A}:${CONNECTOR}\t${JSON.stringify(body(eventId))}\n`, stdio: ['pipe', 'ignore', 'ignore'] });
    await waitFor('the console-produced record', async () => {
      const [now] = (await admin.fetchTopicOffsets(inputTopic)).filter((p) => p.partition === 0);
      return Number(now.high) > Number(before.high) ? true : undefined;
    }, 60_000);
    return Number(before.high);
  };

  const dlqFor = (offset: number) =>
    dlq.filter((d) => d.value.source_topic === inputTopic && d.value.source_partition === 0
      && d.value.source_offset === String(offset));
  const isResolved = (eventId: string) => resolved.some((r) => r.value.event_id === eventId);

  const startResolvedObserver = async (suffix: string) => {
    resolvedObserver = kafka.consumer({ groupId: `${groupId}-resolved-observer-${suffix}` });
    await resolvedObserver.connect();
    await resolvedObserver.subscribe({ topics: [resolvedTopic], fromBeginning: true });
    await resolvedObserver.run({
      eachMessage: async ({ message }) => {
        const headers = Object.fromEntries(Object.entries(message.headers ?? {}).map(([k, v]) => [k, String(v)]));
        resolved.push({ value: JSON.parse(message.value!.toString()), headers });
      },
    });
  };

  beforeAll(async () => {
    const brokerPorts = env.brokers!.split(',').map((b) => b.split(':').pop()!);
    if (brokerPorts.some((p) => REAL_DEV_PORTS.includes(p)) || REAL_DEV_PORTS.includes(env.redisPort!)
        || REAL_DEV_CONTAINERS.includes(env.kafkaContainer!) || REAL_DEV_CONTAINERS.includes(env.redisContainer!)
        || run.length < 8) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }

    kafka = new Kafka({ clientId: `rstest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) {
      throw new Error('Refusing to run: the broker is not the harness\'s disposable cluster.');
    }

    // The DLQ is deliberately ABSENT: the first refusal must genuinely fail to publish.
    await admin.createTopics({
      waitForLeaders: true,
      topics: [{ topic: inputTopic, numPartitions: 1 }, { topic: resolvedTopic, numPartitions: 1 }],
    });
    expect(await admin.listTopics()).not.toContain(dlqTopic);

    producer = kafka.producer();
    await producer.connect();
    redis = new Redis({ host: '127.0.0.1', port: Number(env.redisPort), maxRetriesPerRequest: 1 });

    delete process.env.KAFKA_DLQ_TOPIC; // the service must reach the canonical DLQ by its own default
    Object.assign(process.env, {
      KAFKA_BROKERS: env.brokers,
      KAFKA_CLIENT_ID: `orqentra-resolve-rstest-${run}`,
      KAFKA_CONSUMER_GROUP: groupId,
      KAFKA_VALIDATED_TOPIC: inputTopic,
      KAFKA_RESOLVED_TOPIC: resolvedTopic,
      REDIS_HOST: '127.0.0.1',
      REDIS_PORT: env.redisPort,
    });

    app = await Test.createTestingModule({
      providers: [
        KafkaProducerService, RedisService, EntityRegistryService, RoutingConfigService, ResolutionService, KafkaConsumerService,
        // S12-G3: the route authority is PostgreSQL (not under test here) — a recording fake that serves AGE for any org.
        { provide: GRAPH_ROUTE_READER, useValue: routeReader },
      ],
    }).compile();

    const kafkaProducer = app.get(KafkaProducerService);
    const realPublish = kafkaProducer.publish.bind(kafkaProducer);
    jest.spyOn(kafkaProducer, 'publish').mockImplementation(async (opts: KafkaPublishOptions) => {
      try {
        await realPublish(opts);
      } catch (e) {
        publishFailures.push(opts.topic);
        throw e;
      }
    });
    const service = app.get(ResolutionService);
    const realHandle = service.handleRecord.bind(service);
    jest.spyOn(service, 'handleRecord').mockImplementation(async (record: ValidatedKafkaRecord) => {
      const shapes: Record<string, string> = {};
      for (const [k, v] of Object.entries(record.headers ?? {})) shapes[k] = shapeOf(v);
      seen.push({ offset: record.offset, valueIsNull: record.value === null, shapes });
      return realHandle(record);
    });

    await startResolvedObserver('a');
    await app.init();

    // WARM-UP with VALID records: the consumer is live once the group commits one.
    const deadline = Date.now() + 120_000;
    let base = -1;
    while (base <= 0) {
      await produceValid(`warmup-${randomUUID()}`);
      const until = Date.now() + 5_000;
      while (Date.now() < until && base <= 0) {
        const c = await committedOffset();
        if (c > 0) base = c;
        else await new Promise((r) => setTimeout(r, 250));
      }
      if (Date.now() > deadline) throw new Error('the resolve consumer never became live');
    }
    await new Promise((r) => setTimeout(r, 3_000));
  });

  afterAll(async () => {
    await app?.close();
    await resolvedObserver?.disconnect();
    await dlqObserver?.disconnect();
    await producer?.disconnect();
    redis?.disconnect();
    await admin?.disconnect();
  });

  let poison = -1;
  let sentinel = -1;
  const SENTINEL_1 = `sentinel-1-${randomUUID()}`;

  it('1. DLQ UNAVAILABLE: a malformed-JSON record is NOT committed, IS redelivered, blocks the sentinel, and no DLQ record exists', async () => {
    const before = await committedOffset();
    poison = await produce('{"event_id": "not json', envelope());
    sentinel = await produceValid(SENTINEL_1);
    expect(poison).toBe(before);

    await waitFor('a real DLQ publish failure', async () => (publishFailures.includes(dlqTopic) ? true : undefined), 150_000);
    await waitFor('the poison handed to the service a second time (redelivery)',
      async () => (seen.filter((s) => s.offset === String(poison)).length >= 2 ? true : undefined), 150_000);

    expect(await committedOffset()).toBe(poison);
    expect(isResolved(SENTINEL_1)).toBe(false);
    expect(await admin.listTopics()).not.toContain(dlqTopic);
  });

  it('2. once the DLQ exists: MESSAGE_NOT_JSON with the source coordinates; then the offset commits and the sentinel proceeds', async () => {
    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: dlqTopic, numPartitions: 1 }] });
    dlqObserver = kafka.consumer({ groupId: `${groupId}-dlq-observer` });
    await dlqObserver.connect();
    await dlqObserver.subscribe({ topics: [dlqTopic], fromBeginning: true });
    await dlqObserver.run({
      eachMessage: async ({ message }) => {
        const headers = Object.fromEntries(Object.entries(message.headers ?? {}).map(([k, v]) => [k, String(v)]));
        dlq.push({ key: message.key?.toString() ?? null, headers, value: JSON.parse(message.value!.toString()) });
      },
    });

    await waitFor('the poison DLQ record', async () => (dlqFor(poison).length > 0 ? true : undefined), 180_000);
    await waitFor('the sentinel resolved', async () => (isResolved(SENTINEL_1) ? true : undefined), 120_000);
    await waitFor('the offset past the sentinel', async () => ((await committedOffset()) === sentinel + 1 ? true : undefined), 60_000);

    expect(dlqFor(poison)[0].value.failure_reason).toBe('MESSAGE_NOT_JSON');
    expect(JSON.stringify(dlqFor(poison)[0])).not.toContain('not json');
  });

  // ── Every structural / body defect, produced for real ────────────────────────────────────────────

  const cases: Array<{
    name: string; reason: string; value: (id: string) => string | null; headers: () => IHeaders; eventId: string; viaConsole?: boolean;
  }> = [];
  const add = (name: string, reason: string, headers: () => IHeaders, value?: (id: string) => string | null, viaConsole = false) => {
    const eventId = `poison-${cases.length}-${randomUUID()}`;
    cases.push({ name, reason, headers, eventId, value: value ?? ((id) => JSON.stringify(body(id))), viaConsole });
  };
  add('missing request_id header', 'ENVELOPE_HEADER_MISSING', () => envelope({}, ['request_id']));
  add('null produced_at header', 'ENVELOPE_HEADER_MALFORMED', () => envelope(), undefined, true);
  add('empty organization_id header', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ organization_id: Buffer.alloc(0) }));
  add('repeated service_name header', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ service_name: ['orqentra-validate', 'orqentra-validate'] }));
  add('schema_version "1.0"', 'ENVELOPE_VERSION_UNSUPPORTED', () => envelope({ schema_version: '1.0' }));
  add('invalid request_id', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ request_id: 'bad id, with spaces' }));
  add('wrong service_name', 'ENVELOPE_PRODUCER_UNEXPECTED', () => envelope({ service_name: 'orqentra-ingest' }));
  add('malformed produced_at', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ produced_at: '2026-09-29T10:00:00Z' }));
  add('header Org A / body Org B', 'ENVELOPE_ORGANIZATION_MISMATCH', () => envelope(), (id) => JSON.stringify(body(id, { organization_id: ORG_B })));
  add('null Kafka value', 'MESSAGE_VALUE_MISSING', () => envelope(), () => null);
  add('body missing validation_time', 'SCHEMA_VALIDATION_FAILED', () => envelope(), (id) => JSON.stringify(body(id, { validation_time: undefined })));
  add('body source_raw not a string', 'SCHEMA_VALIDATION_FAILED', () => envelope(), (id) => JSON.stringify(body(id, { source_raw: { x: 1 } })));
  add('verified-organization body refusal', 'SCHEMA_VALIDATION_FAILED', () => envelope({ request_id: 'req-verified-1' }),
    (id) => JSON.stringify(body(id, { arrival_lag_sec: 'late', payload: { note: 'CANARY-PAYLOAD' }, source_raw: 'CANARY-RAW' })));

  const offsets = new Map<string, number>();
  const SENTINEL_2 = `sentinel-2-${randomUUID()}`;
  const OPAQUE = 'My-Trace.ID:42';
  const OPAQUE_EVENT = `opaque-${randomUUID()}`;

  it('3. every structural and body defect is DLQ\'d with its closed reason, never resolved; the mismatch touched no Org B Redis key', async () => {
    for (const c of cases) {
      offsets.set(c.name, c.viaConsole ? await produceWithNullProducedAt(c.eventId) : await produce(c.value(c.eventId), c.headers()));
    }
    await produceValid(OPAQUE_EVENT, envelope({ request_id: OPAQUE }));
    const last = await produceValid(SENTINEL_2);

    await waitFor('the offset past the final sentinel', async () => ((await committedOffset()) === last + 1 ? true : undefined), 180_000);
    await waitFor('every poison DLQ record', async () => (cases.every((c) => dlqFor(offsets.get(c.name)!).length > 0) ? true : undefined), 60_000);
    await waitFor('the final sentinel resolved', async () => (isResolved(SENTINEL_2) ? true : undefined), 60_000);

    for (const c of cases) {
      const records = dlqFor(offsets.get(c.name)!);
      expect({ name: c.name, reason: records[0].value.failure_reason }).toEqual({ name: c.name, reason: c.reason });
      expect(isResolved(c.eventId)).toBe(false);
    }
    // Refused BEFORE any tenant-scoped work: no entity key was read-through or written and no route read for Org B.
    expect(await redis.keys(`*${ORG_B}*`)).toEqual([]);
    expect(routeReader.readServingRoute).not.toHaveBeenCalledWith(ORG_B);
    expect(routeReader.readServingRoute).toHaveBeenCalledWith(ORG_A); // anti-vacuity: valid Org A traffic WAS routed
  });

  it('4. headers reach the consumer as REAL KafkaJS runtime values', () => {
    const at = (name: string) => seen.find((s) => s.offset === String(offsets.get(name)))!;
    for (const h of ['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at']) {
      expect(at('schema_version "1.0"').shapes[h]).toBe('buffer');
    }
    expect(at('null produced_at header').shapes.produced_at).toBe('null');
    expect(at('empty organization_id header').shapes.organization_id).toBe('empty-buffer');
    expect(at('repeated service_name header').shapes.service_name).toBe('array:buffer,buffer');
    expect(at('missing request_id header').shapes).not.toHaveProperty('request_id');
    expect(at('null Kafka value').valueIsNull).toBe(true);
  });

  it('5. every DLQ record is the CANONICAL record on orqentra.dlq.pipeline: schema, key, headers, verified-only organization', () => {
    const toCheck: Array<[string, number]> = [['malformed JSON (outage record)', poison], ...[...offsets.entries()]];
    for (const [name, offset] of toCheck) {
      const record = dlqFor(offset)[0];
      const ok = conformsToContract(record.value);
      expect({ name, ok, errors: conformsToContract.errors ?? null }).toEqual({ name, ok: true, errors: null });
      expect(record.key).toBe(`${inputTopic}:0:${offset}`);
      expect(record.value.source_offset).toBe(String(offset));
      expect(record.value).not.toHaveProperty('raw_event');
      expect(record.value.refused_by).toBe('orqentra-resolve');
      expect(record.headers.service_name).toBe('orqentra-resolve');
      expect(record.headers.schema_version).toBe('1');
      expect(record.headers.produced_at).toBe(record.value.refused_at);
      expect(JSON.stringify(record)).not.toContain('CANARY');
      // A BODY refusal whose body names exactly the verified header organization is verified (the rule); every
      // envelope, value, JSON and mismatch refusal is not.
      if (record.value.failure_reason === 'SCHEMA_VALIDATION_FAILED') {
        expect(record.headers.organization_id).toBe(ORG_A);
        expect(record.value).toMatchObject({ organization_id: ORG_A, organization_verified: true });
        if (name === 'verified-organization body refusal') expect(record.value.source_request_id).toBe('req-verified-1');
      } else {
        expect(record.headers).not.toHaveProperty('organization_id');
        expect(record.value).toMatchObject({ organization_id: null, organization_verified: false });
      }
    }
    const mismatch = dlqFor(offsets.get('header Org A / body Org B')!)[0];
    expect(JSON.stringify(mismatch)).not.toContain(ORG_A);
    expect(JSON.stringify(mismatch)).not.toContain(ORG_B);
  });

  it('6. a valid record with an opaque request id is resolved with that id', () => {
    const out = resolved.find((r) => r.value.event_id === OPAQUE_EVENT)!;
    expect(out.headers.request_id).toBe(OPAQUE);
    expect(out.headers.service_name).toBe('orqentra-resolve');
    expect(out.value.source_idempotency_key).toBe(`rstest-key-${OPAQUE_EVENT}`);
  });

  it('7. Redis DOWN: a valid record is neither resolved, DLQ\'d nor committed; after recovery it is resolved and committed', async () => {
    const eventId = `redis-outage-${randomUUID()}`;
    const dlqBefore = dlq.length;
    execFileSync('docker', ['stop', env.redisContainer!], { stdio: 'ignore' });
    let offset = -1;
    try {
      offset = await produceValid(eventId);
      await new Promise((r) => setTimeout(r, 25_000));
      expect(isResolved(eventId)).toBe(false);
      expect(await committedOffset()).toBe(offset);
      expect(dlq.length).toBe(dlqBefore); // a dependency failure is never DLQ'd
    } finally {
      execFileSync('docker', ['start', env.redisContainer!], { stdio: 'ignore' });
    }
    await waitFor('the record resolved after Redis recovered', async () => (isResolved(eventId) ? true : undefined), 240_000);
    await waitFor('the offset committed after recovery', async () => ((await committedOffset()) === offset + 1 ? true : undefined), 60_000);
    expect(dlqFor(offset)).toEqual([]);
  });

  it('8. resolved topic ABSENT: a valid record is neither DLQ\'d nor committed; once the topic exists it is resolved and committed', async () => {
    await resolvedObserver?.disconnect();
    resolvedObserver = undefined;
    await admin.deleteTopics({ topics: [resolvedTopic] });
    await waitFor('the resolved topic deleted', async () => (!(await admin.listTopics()).includes(resolvedTopic) ? true : undefined), 60_000);

    const eventId = `resolved-outage-${randomUUID()}`;
    const dlqBefore = dlq.length;
    const failuresBefore = publishFailures.filter((t) => t === resolvedTopic).length;
    const offset = await produceValid(eventId);

    await waitFor('a real resolved-topic publish failure',
      async () => (publishFailures.filter((t) => t === resolvedTopic).length > failuresBefore ? true : undefined), 150_000);
    expect(await committedOffset()).toBe(offset);
    expect(dlq.length).toBe(dlqBefore); // an output failure is never DLQ'd

    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: resolvedTopic, numPartitions: 1 }] });
    await startResolvedObserver('b');
    await waitFor('the record resolved once the topic exists', async () => (isResolved(eventId) ? true : undefined), 240_000);
    await waitFor('the offset committed', async () => ((await committedOffset()) === offset + 1 ? true : undefined), 60_000);
    expect(dlqFor(offset)).toEqual([]);
  });
});
