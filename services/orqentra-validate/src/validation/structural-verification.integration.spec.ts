import 'reflect-metadata';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { Test, TestingModule } from '@nestjs/testing';
import { Admin, Consumer, IHeaders, Kafka, Producer } from 'kafkajs';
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
  lookup: async () => contractFromRow('svtest', [{ event_type: 'svtest_event' }]),
};
import { RawKafkaRecord, ValidationService } from './validation.service';

/**
 * REAL-KAFKA proof of validate's STRUCTURAL verification (Platform Pipeline Hardening).
 *
 * Runs ONLY under scripts/test-validate-structural-harness.ps1: a DISPOSABLE KRaft broker (per-run CLUSTER_ID,
 * auto topic creation disabled) and a DISPOSABLE Redis, on their own network and ports. Without that environment
 * the suite is skipped; it refuses to run unless the broker reports the harness's own cluster id.
 *
 * Everything is observed from the broker — committed offsets (admin.fetchOffsets), the validated and DLQ topics,
 * and valid SENTINEL records produced behind each poison record:
 *   1. with the DLQ topic ABSENT, a malformed-JSON record is NOT committed, is REDELIVERED, holds the sentinel
 *      behind it, and produces no DLQ record — the refusal is never a silent skip;
 *   2. once the DLQ exists, that record reaches it as MESSAGE_NOT_JSON with its source coordinates, the offset
 *      commits and the sentinel proceeds;
 *   3. every structural defect — produced for real, as the broker encodes it — is DLQ'd with its closed reason,
 *      never validated, and the partition keeps moving;
 *   4. headers reach the consumer as real KafkaJS runtime values (Buffer, null, arrays, empty Buffers);
 *   5. a valid record with an opaque request id is validated with that id and body unchanged;
 *   6. every DLQ record — on the CANONICAL topic orqentra.dlq.pipeline — is the canonical record of
 *      contracts/pipeline-dlq-record.schema.json: coordinate key, canonical headers, the organization header only
 *      when verified, the offset as a string, no raw event and no submitted value.
 */
const env = {
  brokers: process.env.VALIDATE_STRUCTURAL_KAFKA_BROKERS,
  clusterId: process.env.VALIDATE_STRUCTURAL_CLUSTER_ID,
  redisPort: process.env.VALIDATE_STRUCTURAL_REDIS_PORT,
  kafkaContainer: process.env.VALIDATE_STRUCTURAL_KAFKA_CONTAINER,
  runId: process.env.VALIDATE_STRUCTURAL_RUN_ID,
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

describeReal('validate structural verification against REAL Kafka (disposable)', () => {
  jest.setTimeout(420_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  const rawTopic = `orqentra.raw.events.svtest${run}`; // matches validate's raw-topic subscription
  const validatedTopic = `orqentra.svtest.${run}.validated`;
  // The CANONICAL pipeline DLQ topic, taken from the service's own default (no override): the broker is
  // disposable and per-run, so the canonical name cannot collide with anything real.
  const dlqTopic = 'orqentra.dlq.pipeline';
  const groupId = `orqentra-svtest-validate-${run}`;

  let kafka: Kafka;
  let admin: Admin;
  let rawProducer: Producer;
  const observers: Consumer[] = [];
  let app: TestingModule;

  const publishFailures: string[] = [];
  const validated: Array<{ value: Record<string, unknown>; headers: Record<string, string> }> = [];
  const dlq: Array<{ key: string | null; headers: Record<string, string>; value: Record<string, unknown> }> = [];
  const conformsToContract = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(
    JSON.parse(readFileSync(join(__dirname, '..', '..', '..', '..', 'contracts', 'pipeline-dlq-record.schema.json'), 'utf8')),
  );
  /** Every record the service was handed, with the RUNTIME shape of each header as KafkaJS delivered it. */
  const seen: Array<{ offset: string; valueIsNull: boolean; shapes: Record<string, string> }> = [];

  const shapeOf = (v: unknown): string =>
    v === null ? 'null'
      : Buffer.isBuffer(v) ? (v.length === 0 ? 'empty-buffer' : 'buffer')
        : Array.isArray(v) ? `array:${v.map(shapeOf).join(',')}` : typeof v;

  const committedOffset = async (): Promise<number> => {
    let lastError: unknown;
    for (let i = 0; i < 60; i++) {
      try {
        const [t] = await admin.fetchOffsets({ groupId, topics: [rawTopic] });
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
    source_idempotency_key: `svtest-key-${eventId}`,
    processing_time: new Date().toISOString(),
    arrival_lag_sec: 1,
    organization_id: ORG_A,
    connector_id: CONNECTOR,
    event_time: new Date().toISOString(),
    source_category: 'erp',
    source_system: 'svtest',
    source_raw: 'svtest/record',
    payload: { _source_event_type: 'svtest_event', n: eventId },
    ...overrides,
  });

  const envelope = (overrides: Record<string, unknown> = {}, omit: string[] = []): IHeaders => {
    const h: Record<string, unknown> = {
      schema_version: '1',
      organization_id: ORG_A,
      request_id: randomUUID(),
      service_name: 'orqentra-ingest',
      produced_at: new Date().toISOString(),
      event_type_fence_generation: '1', // H1c-F5: the raw-hop fence F4 ingest stamps
      ...overrides,
    };
    for (const k of omit) delete h[k];
    return h as IHeaders;
  };

  /** Produces ONE record and returns its offset, as the broker assigned it. */
  const produce = async (value: string | null, headers: IHeaders): Promise<number> => {
    const [meta] = await rawProducer.send({
      topic: rawTopic,
      messages: [{ key: `${ORG_A}:${CONNECTOR}`, value, headers }],
    });
    return Number(meta.baseOffset);
  };
  /**
   * A record whose `produced_at` header is genuinely NULL on the wire. KafkaJS's producer cannot encode a null
   * header value (it only decodes one), so this uses Kafka's own console producer inside the DISPOSABLE broker
   * container, with `null.marker`. Returns the record's offset (the high watermark before the send).
   */
  const produceWithNullProducedAt = async (eventId: string): Promise<number> => {
    const [before] = (await admin.fetchTopicOffsets(rawTopic)).filter((p) => p.partition === 0);
    const headers = [
      'schema_version=1', `organization_id=${ORG_A}`, `request_id=${randomUUID()}`,
      'service_name=orqentra-ingest', 'produced_at=NULLMARKER', 'event_type_fence_generation=1',
    ].join(',');
    const port = env.brokers!.split(',')[0].split(':').pop();
    execFileSync('docker', [
      'exec', '-i', env.kafkaContainer!, 'kafka-console-producer',
      '--bootstrap-server', `localhost:${port}`, '--topic', rawTopic,
      '--property', 'parse.headers=true', '--property', 'parse.key=true',
      '--property', 'headers.key.separator==', '--property', 'null.marker=NULLMARKER',
    ], { input: `${headers}\t${ORG_A}:${CONNECTOR}\t${JSON.stringify(body(eventId))}\n`, stdio: ['pipe', 'ignore', 'ignore'] });
    await waitFor('the console-produced record', async () => {
      const [now] = (await admin.fetchTopicOffsets(rawTopic)).filter((p) => p.partition === 0);
      return Number(now.high) > Number(before.high) ? true : undefined;
    }, 60_000);
    return Number(before.high);
  };

  const produceValid = async (eventId: string, headers: IHeaders = envelope()) =>
    produce(JSON.stringify(body(eventId)), headers);

  /** The DLQ records of one source record, found by its STRUCTURED coordinates — the canonical duplicate identity. */
  const dlqFor = (offset: number) =>
    dlq.filter((d) => d.value.source_topic === rawTopic && d.value.source_partition === 0
      && d.value.source_offset === String(offset)).map((d) => d.value);
  const dlqRecordFor = (offset: number) =>
    dlq.find((d) => d.value.source_topic === rawTopic && d.value.source_offset === String(offset))!;

  beforeAll(async () => {
    const brokerPorts = env.brokers!.split(',').map((b) => b.split(':').pop()!);
    if (brokerPorts.some((p) => REAL_DEV_PORTS.includes(p)) || REAL_DEV_PORTS.includes(env.redisPort!)
        || REAL_DEV_CONTAINERS.includes(env.kafkaContainer!) || run.length < 8) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }

    kafka = new Kafka({ clientId: `svtest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) {
      throw new Error('Refusing to run: the broker is not the harness\'s disposable cluster.');
    }

    // The DLQ is deliberately ABSENT: the first refusal must genuinely fail to publish.
    await admin.createTopics({
      waitForLeaders: true,
      topics: [{ topic: rawTopic, numPartitions: 1 }, { topic: validatedTopic, numPartitions: 1 }],
    });
    expect(await admin.listTopics()).not.toContain(dlqTopic);

    rawProducer = kafka.producer();
    await rawProducer.connect();

    delete process.env.KAFKA_DLQ_TOPIC; // the service must reach the canonical DLQ by its own default
    Object.assign(process.env, {
      KAFKA_BROKERS: env.brokers,
      KAFKA_CLIENT_ID: `orqentra-validate-svtest-${run}`,
      KAFKA_CONSUMER_GROUP: groupId,
      KAFKA_VALIDATED_TOPIC: validatedTopic,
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

    // Pass-through spies: the REAL code runs; only what it was handed and how its publishes ended is recorded.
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
    const service = app.get(ValidationService);
    const realHandle = service.handleRecord.bind(service);
    jest.spyOn(service, 'handleRecord').mockImplementation(async (record: RawKafkaRecord) => {
      const shapes: Record<string, string> = {};
      for (const [k, v] of Object.entries(record.headers ?? {})) shapes[k] = shapeOf(v);
      seen.push({ offset: record.offset, valueIsNull: record.value === null, shapes });
      return realHandle(record);
    });

    const validatedObserver = kafka.consumer({ groupId: `${groupId}-validated-observer` });
    await validatedObserver.connect();
    await validatedObserver.subscribe({ topics: [validatedTopic], fromBeginning: true });
    await validatedObserver.run({
      eachMessage: async ({ message }) => {
        const headers = Object.fromEntries(Object.entries(message.headers ?? {}).map(([k, v]) => [k, String(v)]));
        validated.push({ value: JSON.parse(message.value!.toString()), headers });
      },
    });
    observers.push(validatedObserver);

    await app.init();

    // WARM-UP with VALID records (the DLQ does not exist yet): the consumer is live once the group commits one.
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
      if (Date.now() > deadline) throw new Error('the validate consumer never became live');
    }
    await new Promise((r) => setTimeout(r, 3_000));
  });

  afterAll(async () => {
    await app?.close();
    for (const o of observers) await o.disconnect();
    await rawProducer?.disconnect();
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
    await waitFor('the poison record handed to the service a second time (redelivery)',
      async () => (seen.filter((s) => s.offset === String(poison)).length >= 2 ? true : undefined), 150_000);

    expect(await committedOffset()).toBe(poison); // not committed: the poison is still the next record
    expect(validated.some((v) => v.value.event_id === SENTINEL_1)).toBe(false); // the sentinel is held behind it
    expect(await admin.listTopics()).not.toContain(dlqTopic); // no DLQ record can exist
  });

  it('2. once the DLQ exists: MESSAGE_NOT_JSON with the source coordinates; then the offset commits and the sentinel proceeds', async () => {
    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: dlqTopic, numPartitions: 1 }] });
    const dlqObserver = kafka.consumer({ groupId: `${groupId}-dlq-observer` });
    await dlqObserver.connect();
    await dlqObserver.subscribe({ topics: [dlqTopic], fromBeginning: true });
    await dlqObserver.run({
      eachMessage: async ({ message }) => {
        const headers = Object.fromEntries(Object.entries(message.headers ?? {}).map(([k, v]) => [k, String(v)]));
        dlq.push({ key: message.key?.toString() ?? null, headers, value: JSON.parse(message.value!.toString()) });
      },
    });
    observers.push(dlqObserver);

    await waitFor('the poison DLQ record', async () => (dlqFor(poison).length > 0 ? true : undefined), 180_000);
    await waitFor('the sentinel validated', async () => (validated.some((v) => v.value.event_id === SENTINEL_1) ? true : undefined), 120_000);
    await waitFor('the offset committed past the sentinel', async () => ((await committedOffset()) === sentinel + 1 ? true : undefined), 60_000);

    const refused = dlqFor(poison)[0];
    expect(refused.failure_reason).toBe('MESSAGE_NOT_JSON');
    expect(refused).not.toHaveProperty('raw_event');
    expect(JSON.stringify(refused)).not.toContain('not json'); // the malformed text is never copied
    expect(validated.some((v) => String(v.value.event_id).includes('not json'))).toBe(false);
  });

  // ── Every structural defect, produced for real ───────────────────────────────────────────────────

  const cases: Array<{
    name: string; reason: string; value: (eventId: string) => string | null; headers: () => IHeaders; eventId: string;
    viaConsole?: boolean;
  }> = [];
  const add = (
    name: string, reason: string, headers: () => IHeaders, value?: (eventId: string) => string | null, viaConsole = false,
  ) => {
    const eventId = `poison-${cases.length}-${randomUUID()}`;
    cases.push({ name, reason, headers, eventId, value: value ?? ((id) => JSON.stringify(body(id))), viaConsole });
  };
  add('missing request_id header', 'ENVELOPE_HEADER_MISSING', () => envelope({}, ['request_id']));
  add('null produced_at header', 'ENVELOPE_HEADER_MALFORMED', () => envelope(), undefined, true);
  add('empty organization_id header', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ organization_id: Buffer.alloc(0) }));
  add('repeated service_name header', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ service_name: ['orqentra-ingest', 'orqentra-ingest'] }));
  add('schema_version "1.0"', 'ENVELOPE_VERSION_UNSUPPORTED', () => envelope({ schema_version: '1.0' }));
  add('invalid request_id', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ request_id: 'bad id, with spaces' }));
  add('wrong service_name', 'ENVELOPE_PRODUCER_UNEXPECTED', () => envelope({ service_name: 'orqentra-validate' }));
  add('malformed produced_at', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ produced_at: '2026-09-29T10:00:00Z' }));
  add('missing fence (a pre-F4 record)', 'ENVELOPE_HEADER_MISSING', () => envelope({}, ['event_type_fence_generation']));
  add('repeated fence header', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ event_type_fence_generation: ['1', '1'] }));
  add('fence above BIGINT', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ event_type_fence_generation: '9223372036854775808' }));
  add('header Org A / body Org B', 'ENVELOPE_ORGANIZATION_MISMATCH', () => envelope(),
    (id) => JSON.stringify(body(id, { organization_id: ORG_B })));
  add('null Kafka value', 'MESSAGE_VALUE_MISSING', () => envelope(), () => null);
  add('verified-organization body refusal', 'SCHEMA_VALIDATION_FAILED', () => envelope({ request_id: 'req-verified-1' }),
    (id) => JSON.stringify(body(id, { arrival_lag_sec: 'late', payload: { note: 'CANARY-PAYLOAD' }, source_raw: 'CANARY-RAW' })));

  const offsets = new Map<string, number>();
  const SENTINEL_2 = `sentinel-2-${randomUUID()}`;
  const OPAQUE = 'My-Trace.ID:42';
  const OPAQUE_EVENT = `opaque-${randomUUID()}`;

  it('3. every structural defect is DLQ\'d with its closed reason, never validated, and the partition keeps moving', async () => {
    for (const c of cases) {
      offsets.set(c.name, c.viaConsole ? await produceWithNullProducedAt(c.eventId) : await produce(c.value(c.eventId), c.headers()));
    }
    await produceValid(OPAQUE_EVENT, envelope({ request_id: OPAQUE }));
    const last = await produceValid(SENTINEL_2);

    await waitFor('the offset committed past the final sentinel', async () => ((await committedOffset()) === last + 1 ? true : undefined), 180_000);
    await waitFor('every poison DLQ record', async () => (cases.every((c) => dlqFor(offsets.get(c.name)!).length > 0) ? true : undefined), 60_000);
    await waitFor('the final sentinel validated', async () => (validated.some((v) => v.value.event_id === SENTINEL_2) ? true : undefined), 60_000);

    for (const c of cases) {
      const records = dlqFor(offsets.get(c.name)!);
      expect({ name: c.name, reason: records[0].failure_reason }).toEqual({ name: c.name, reason: c.reason });
      if (c.reason !== 'SCHEMA_VALIDATION_FAILED') expect(records[0].organization_id).toBeNull();
      expect(validated.some((v) => v.value.event_id === c.eventId)).toBe(false);
    }
  });

  it('4. headers reach the consumer as REAL KafkaJS runtime values — Buffer, null, repeated array, empty Buffer, absent', () => {
    const shapesAt = (name: string) => seen.find((s) => s.offset === String(offsets.get(name)))!;
    const valid = shapesAt('schema_version "1.0"').shapes;
    for (const h of ['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at']) expect(valid[h]).toBe('buffer');
    expect(shapesAt('null produced_at header').shapes.produced_at).toBe('null');
    expect(shapesAt('empty organization_id header').shapes.organization_id).toBe('empty-buffer');
    expect(shapesAt('repeated service_name header').shapes.service_name).toBe('array:buffer,buffer');
    // H1c-F5: a repeated fence is genuinely encoded as two record headers and decoded by KafkaJS as an array.
    expect(shapesAt('repeated fence header').shapes.event_type_fence_generation).toBe('array:buffer,buffer');
    expect(shapesAt('missing fence (a pre-F4 record)').shapes).not.toHaveProperty('event_type_fence_generation');
    expect(valid.event_type_fence_generation).toBe('buffer');
    expect(shapesAt('missing request_id header').shapes).not.toHaveProperty('request_id');
    expect(shapesAt('null Kafka value').valueIsNull).toBe(true);
  });

  it('5. null value → MESSAGE_VALUE_MISSING (not SCHEMA_VALIDATION_FAILED, no {} body); mismatch asserts neither organization', () => {
    const nullRecord = dlqFor(offsets.get('null Kafka value')!)[0];
    expect(nullRecord.failure_reason).toBe('MESSAGE_VALUE_MISSING');
    expect(nullRecord).not.toHaveProperty('raw_event');

    const mismatch = dlqFor(offsets.get('header Org A / body Org B')!)[0];
    expect(mismatch.organization_id).toBeNull();
    const mismatchRecord = dlqRecordFor(offsets.get('header Org A / body Org B')!);
    expect(JSON.stringify(mismatchRecord)).not.toContain(ORG_A); // neither side: not in key, headers or body
    expect(JSON.stringify(mismatchRecord)).not.toContain(ORG_B);
    expect(validated.some((v) => v.value.organization_id === ORG_B)).toBe(false);
  });

  it('6. a valid record with an opaque request id is validated with that id, and its body unchanged', () => {
    const out = validated.find((v) => v.value.event_id === OPAQUE_EVENT)!;
    expect(out).toBeDefined();
    expect(out.headers.request_id).toBe(OPAQUE);
    expect(out.headers.organization_id).toBe(ORG_A);
    const { is_late_arrival: _l, validation_time: _v, ...rest } = out.value;
    expect(rest.payload).toEqual(body(OPAQUE_EVENT).payload);
    expect(rest.source_idempotency_key).toBe(`svtest-key-${OPAQUE_EVENT}`);
  });

  it('7. every DLQ record is the CANONICAL record on orqentra.dlq.pipeline: schema, key, headers, verified-only organization', () => {
    const offsetsToCheck: Array<[string, number]> = [['malformed JSON (outage record)', poison], ...[...offsets.entries()]];
    for (const [name, offset] of offsetsToCheck) {
      const record = dlqRecordFor(offset);
      const ok = conformsToContract(record.value);
      expect({ name, ok, errors: conformsToContract.errors ?? null }).toEqual({ name, ok: true, errors: null });

      expect(record.key).toBe(`${rawTopic}:0:${offset}`);
      expect(record.value.source_offset).toBe(String(offset));
      expect(typeof record.value.source_offset).toBe('string');
      expect(record.value).not.toHaveProperty('raw_event');
      expect(record.value.refused_by).toBe('orqentra-validate');
      expect(record.headers.schema_version).toBe('1');
      expect(record.headers.service_name).toBe('orqentra-validate'); // the refusing service, never the source's
      expect(record.headers.produced_at).toBe(record.value.refused_at);
      expect(record.headers.request_id).toMatch(/^[A-Za-z0-9._:-]{1,128}$/);
      expect(record.headers).not.toHaveProperty('organization_id', 'unknown');
      expect(record.key).not.toContain('unknown');
      expect(JSON.stringify(record)).not.toContain('CANARY'); // no payload, no source_raw, nothing submitted

      if (name === 'verified-organization body refusal') {
        expect(record.headers.organization_id).toBe(ORG_A);
        expect(record.value).toMatchObject({ organization_id: ORG_A, organization_verified: true, source_request_id: 'req-verified-1' });
        expect(record.headers.request_id).toBe('req-verified-1');
      } else {
        expect(record.headers).not.toHaveProperty('organization_id');
        expect(record.value).toMatchObject({ organization_id: null, organization_verified: false });
      }
    }
    expect(dlq.every((d) => d.value.dlq_schema_version === 1)).toBe(true);
  });
});
