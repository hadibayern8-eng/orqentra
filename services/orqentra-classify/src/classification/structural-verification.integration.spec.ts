import 'reflect-metadata';
import { execFileSync } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { Test, TestingModule } from '@nestjs/testing';
import { Admin, Consumer, IHeaders, Kafka, Producer } from 'kafkajs';
import { KafkaConsumerService } from '../kafka/kafka.consumer';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { EventTypeContractService } from '../contract/event-type-contract.service';
import { RuleEngineService } from '../rules/rule-engine.service';
import { RuleMatchInput } from '../rules/classification-rule.interface';
import { ClassificationService, ResolvedKafkaRecord } from './classification.service';

/**
 * REAL-KAFKA proof of classify's SAFE REFUSAL and five-header verification (Platform Pipeline Hardening).
 *
 * Runs ONLY under scripts/test-classify-structural-harness.ps1: a DISPOSABLE KRaft broker (per-run CLUSTER_ID, auto
 * topic creation disabled) on its own network and port. Without that environment the suite is skipped; it refuses to
 * run unless the broker reports the harness's own cluster id. Classify has no Redis and no PostgreSQL, so none is
 * started. Because the broker is disposable, the service runs on its OWN DEFAULT topic names:
 * orqentra.pipeline.resolved → orqentra.pipeline.classified, refusals to orqentra.dlq.pipeline.
 *
 * Everything is observed from the broker — committed offsets (admin.fetchOffsets), the classified and DLQ topics,
 * and valid SENTINEL records produced behind poison records:
 *   1. with the DLQ ABSENT, a malformed-JSON record is NOT committed, IS redelivered, blocks its sentinel;
 *   2. once the DLQ exists it is DLQ'd as MESSAGE_NOT_JSON, then the offset and the sentinel move;
 *   3. every structural / body defect is DLQ'd with its closed reason, never classified; the Org A / Org B record
 *      reached neither the contract check nor the rule engine;
 *   4. headers arrive as real KafkaJS runtime values;
 *   5. every structural DLQ record is the canonical record (schema, key, headers, unverified organization);
 *   6. valid records are classified — opaque request id verbatim, a PRIORITY route and a BULK route, one topic;
 *   7. the EXISTING undeclared-event branch, with the checker STUBBED to false for one marked type: canonical DLQ with
 *      a verified organization. This proves the refusal branch only — NOT global event-type enforcement, which is
 *      OFF: every other record in this suite goes through the REAL permissive checker;
 *   8. an INJECTED top-level rule-engine failure: no DLQ, no commit, redelivery; after recovery it is classified;
 *   9. classified topic ABSENT, PRIORITY-routed record: no DLQ, no commit; once the topic exists it is classified;
 *  10. the same for a BULK-routed record — both routes share the one classified topic and delivery path.
 */
const env = {
  brokers: process.env.CLASSIFY_STRUCTURAL_KAFKA_BROKERS,
  clusterId: process.env.CLASSIFY_STRUCTURAL_CLUSTER_ID,
  kafkaContainer: process.env.CLASSIFY_STRUCTURAL_KAFKA_CONTAINER,
  runId: process.env.CLASSIFY_STRUCTURAL_RUN_ID,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const describeReal = configured ? describe : describe.skip;

const REAL_DEV_PORTS = ['9092', '29092'];
const REAL_DEV_CONTAINERS = ['orqentra-kafka'];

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
const UNDECLARED_TYPE = 'cstest_stubbed_undeclared';

describeReal('classify safe refusal against REAL Kafka (disposable)', () => {
  jest.setTimeout(900_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  // The service's OWN defaults, on a disposable broker.
  const inputTopic = 'orqentra.pipeline.resolved';
  const classifiedTopic = 'orqentra.pipeline.classified';
  const dlqTopic = 'orqentra.dlq.pipeline';
  const groupId = `orqentra-cstest-classify-${run}`;

  let kafka: Kafka;
  let admin: Admin;
  let producer: Producer;
  let app: TestingModule;
  let classifiedObserver: Consumer | undefined;
  let dlqObserver: Consumer | undefined;

  const publishFailures: Array<{ topic: string; route: string | undefined }> = [];
  const classified: Array<{ key: string | null; value: Record<string, unknown>; headers: Record<string, string> }> = [];
  const dlq: Array<{ key: string | null; headers: Record<string, string>; value: Record<string, unknown> }> = [];
  const seen: Array<{ offset: string; valueIsNull: boolean; shapes: Record<string, string> }> = [];
  const contractCalls: Array<{ connectorId: string; organizationId: string; eventType: string | null }> = [];
  const ruleCalls: string[] = []; // the source_raw of every evaluate() call
  const ruleThrows: string[] = [];
  let ruleFaultRaw: string | null = null;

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

  const sourceRaw = (eventId: string) => `cstest/${eventId}`;

  /** A resolved event exactly as orqentra-resolve publishes it (canonical identifiers). */
  const body = (eventId: string, overrides: Record<string, unknown> = {}) => ({
    event_id: eventId,
    source_idempotency_key: createHash('sha256').update(eventId).digest('hex'),
    processing_time: new Date().toISOString(),
    arrival_lag_sec: 1,
    is_late_arrival: false,
    validation_time: new Date().toISOString(),
    organization_id: ORG_A,
    connector_id: CONNECTOR,
    event_time: new Date().toISOString(),
    source_category: 'erp',
    source_system: 'cstest',
    source_raw: sourceRaw(eventId),
    payload: { _source_event_type: 'cstest_event', n: eventId },
    entities: [{ canonical_id: 'ent_proposed_x', type: 'unknown', name: sourceRaw(eventId), role: 'affected', resolution_method: 'proposed' }],
    entity_resolution_status: 'new',
    routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' },
    resolution_time: new Date().toISOString(),
    ...overrides,
  });

  const envelope = (overrides: Record<string, unknown> = {}, omit: string[] = []): IHeaders => {
    const h: Record<string, unknown> = {
      schema_version: '1',
      organization_id: ORG_A,
      request_id: randomUUID(),
      service_name: 'orqentra-resolve',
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
  const produceValid = async (eventId: string, headers: IHeaders = envelope(), overrides: Record<string, unknown> = {}) =>
    produce(JSON.stringify(body(eventId, overrides)), headers);

  /** A record whose produced_at header is genuinely NULL on the wire (KafkaJS's producer cannot encode one). */
  const produceWithNullProducedAt = async (eventId: string): Promise<number> => {
    const [before] = (await admin.fetchTopicOffsets(inputTopic)).filter((p) => p.partition === 0);
    const headers = [
      'schema_version=1', `organization_id=${ORG_A}`, `request_id=${randomUUID()}`,
      'service_name=orqentra-resolve', 'produced_at=NULLMARKER',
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
  const classifiedFor = (eventId: string) => classified.filter((r) => r.value.event_id === eventId);
  const isClassified = (eventId: string) => classifiedFor(eventId).length > 0;

  const startClassifiedObserver = async (suffix: string) => {
    classifiedObserver = kafka.consumer({ groupId: `${groupId}-classified-observer-${suffix}` });
    await classifiedObserver.connect();
    await classifiedObserver.subscribe({ topics: [classifiedTopic], fromBeginning: true });
    await classifiedObserver.run({
      eachMessage: async ({ message }) => {
        const headers = Object.fromEntries(Object.entries(message.headers ?? {}).map(([k, v]) => [k, String(v)]));
        classified.push({ key: message.key?.toString() ?? null, value: JSON.parse(message.value!.toString()), headers });
      },
    });
  };

  beforeAll(async () => {
    const brokerPorts = env.brokers!.split(',').map((b) => b.split(':').pop()!);
    if (brokerPorts.some((p) => REAL_DEV_PORTS.includes(p)) || REAL_DEV_CONTAINERS.includes(env.kafkaContainer!)
        || run.length < 8) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }

    kafka = new Kafka({ clientId: `cstest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) {
      throw new Error('Refusing to run: the broker is not the harness\'s disposable cluster.');
    }

    // Input and classified topics exist; the DLQ is deliberately ABSENT so the first refusal genuinely fails.
    await admin.createTopics({
      waitForLeaders: true,
      topics: [{ topic: inputTopic, numPartitions: 1 }, { topic: classifiedTopic, numPartitions: 1 }],
    });
    expect(await admin.listTopics()).not.toContain(dlqTopic);

    producer = kafka.producer();
    await producer.connect();

    // The service must reach all three topics by its OWN defaults.
    delete process.env.KAFKA_RESOLVED_TOPIC;
    delete process.env.KAFKA_CLASSIFIED_TOPIC;
    delete process.env.KAFKA_DLQ_TOPIC;
    Object.assign(process.env, {
      KAFKA_BROKERS: env.brokers,
      KAFKA_CLIENT_ID: `orqentra-classify-cstest-${run}`,
      KAFKA_CONSUMER_GROUP: groupId,
    });

    app = await Test.createTestingModule({
      providers: [KafkaProducerService, EventTypeContractService, RuleEngineService, ClassificationService, KafkaConsumerService],
    }).compile();

    const kafkaProducer = app.get(KafkaProducerService);
    const realPublish = kafkaProducer.publish.bind(kafkaProducer);
    jest.spyOn(kafkaProducer, 'publish').mockImplementation(async (opts: KafkaPublishOptions) => {
      try {
        await realPublish(opts);
      } catch (e) {
        publishFailures.push({ topic: opts.topic, route: opts.headers.classified_route });
        throw e;
      }
    });

    // The REAL permissive checker, observed. ONE marked type is stubbed to false to exercise the existing refusal
    // branch; that stub is not, and does not claim to be, registered-event enforcement.
    const contract = app.get(EventTypeContractService);
    const realDeclared = contract.isEventTypeDeclared.bind(contract);
    jest.spyOn(contract, 'isEventTypeDeclared').mockImplementation(async (connectorId, organizationId, eventType) => {
      contractCalls.push({ connectorId, organizationId, eventType });
      if (eventType === UNDECLARED_TYPE) return false;
      return realDeclared(connectorId, organizationId, eventType);
    });

    // The REAL rule engine, observed. An INJECTED top-level failure for one marked record proves the transient path.
    const rules = app.get(RuleEngineService);
    const realEvaluate = rules.evaluate.bind(rules);
    jest.spyOn(rules, 'evaluate').mockImplementation((input: RuleMatchInput) => {
      ruleCalls.push(input.source_raw);
      if (ruleFaultRaw !== null && input.source_raw === ruleFaultRaw) {
        ruleThrows.push(input.source_raw);
        throw new Error('injected rule-engine failure');
      }
      return realEvaluate(input);
    });

    const service = app.get(ClassificationService);
    const realHandle = service.handleRecord.bind(service);
    jest.spyOn(service, 'handleRecord').mockImplementation(async (record: ResolvedKafkaRecord) => {
      const shapes: Record<string, string> = {};
      for (const [k, v] of Object.entries(record.headers ?? {})) shapes[k] = shapeOf(v);
      seen.push({ offset: record.offset, valueIsNull: record.value === null, shapes });
      return realHandle(record);
    });

    await startClassifiedObserver('a');
    await app.init();

    // WARM-UP with VALID records: the consumer is live once the group commits one.
    const deadline = Date.now() + 120_000;
    let base = -1;
    while (base <= 0) {
      await produceValid(randomUUID());
      const until = Date.now() + 5_000;
      while (Date.now() < until && base <= 0) {
        const c = await committedOffset();
        if (c > 0) base = c;
        else await new Promise((r) => setTimeout(r, 250));
      }
      if (Date.now() > deadline) throw new Error('the classify consumer never became live');
    }
    await new Promise((r) => setTimeout(r, 3_000));
  });

  afterAll(async () => {
    await app?.close();
    await classifiedObserver?.disconnect();
    await dlqObserver?.disconnect();
    await producer?.disconnect();
    await admin?.disconnect();
  });

  let poison = -1;
  let sentinel = -1;
  const SENTINEL_1 = randomUUID();

  it('1. DLQ UNAVAILABLE: a malformed-JSON record is NOT committed, IS redelivered, blocks the sentinel, and no DLQ record exists', async () => {
    const before = await committedOffset();
    poison = await produce('{"event_id": "not json', envelope());
    sentinel = await produceValid(SENTINEL_1);
    expect(poison).toBe(before);

    await waitFor('a real DLQ publish failure', async () => (publishFailures.some((f) => f.topic === dlqTopic) ? true : undefined), 150_000);
    await waitFor('the poison handed to the service a second time (redelivery)',
      async () => (seen.filter((s) => s.offset === String(poison)).length >= 2 ? true : undefined), 150_000);

    expect(await committedOffset()).toBe(poison);
    expect(isClassified(SENTINEL_1)).toBe(false);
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
    await waitFor('the sentinel classified', async () => (isClassified(SENTINEL_1) ? true : undefined), 120_000);
    await waitFor('the offset past the sentinel', async () => ((await committedOffset()) === sentinel + 1 ? true : undefined), 60_000);

    expect(dlqFor(poison)[0].value.failure_reason).toBe('MESSAGE_NOT_JSON');
    expect(JSON.stringify(dlqFor(poison)[0])).not.toContain('not json');
  });

  // ── Every structural / body defect, produced for real ────────────────────────────────────────────

  const cases: Array<{
    name: string; reason: string; value: (id: string) => string | null; headers: () => IHeaders; eventId: string; viaConsole?: boolean;
  }> = [];
  const add = (name: string, reason: string, headers: () => IHeaders, value?: (id: string) => string | null, viaConsole = false) => {
    const eventId = randomUUID();
    cases.push({ name, reason, headers, eventId, value: value ?? ((id) => JSON.stringify(body(id))), viaConsole });
  };
  add('missing request_id header', 'ENVELOPE_HEADER_MISSING', () => envelope({}, ['request_id']));
  add('missing schema_version header', 'ENVELOPE_HEADER_MISSING', () => envelope({}, ['schema_version']));
  add('null produced_at header', 'ENVELOPE_HEADER_MALFORMED', () => envelope(), undefined, true);
  add('empty organization_id header', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ organization_id: Buffer.alloc(0) }));
  add('repeated service_name header', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ service_name: ['orqentra-resolve', 'orqentra-resolve'] }));
  add('schema_version "1.0"', 'ENVELOPE_VERSION_UNSUPPORTED', () => envelope({ schema_version: '1.0' }));
  add('invalid request_id', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ request_id: 'bad id, with spaces' }));
  add('wrong service_name', 'ENVELOPE_PRODUCER_UNEXPECTED', () => envelope({ service_name: 'orqentra-validate' }));
  add('malformed produced_at', 'ENVELOPE_HEADER_MALFORMED', () => envelope({ produced_at: '2026-09-29T10:00:00Z' }));
  add('header Org A / body Org B', 'ENVELOPE_ORGANIZATION_MISMATCH', () => envelope(),
    (id) => JSON.stringify(body(id, { organization_id: ORG_B, payload: { _source_event_type: 'cstest_mismatch' } })));
  add('null Kafka value', 'MESSAGE_VALUE_MISSING', () => envelope(), () => null);
  add('array JSON body', 'SCHEMA_VALIDATION_FAILED', () => envelope(), (id) => JSON.stringify([body(id)]));
  add('body missing resolution_time', 'SCHEMA_VALIDATION_FAILED', () => envelope(), (id) => JSON.stringify(body(id, { resolution_time: undefined })));
  add('body source_raw not a string', 'SCHEMA_VALIDATION_FAILED', () => envelope(), (id) => JSON.stringify(body(id, { source_raw: { x: 1 } })));
  add('body invalid kafka_topic_mode', 'SCHEMA_VALIDATION_FAILED', () => envelope({ request_id: 'req-body-1' }),
    (id) => JSON.stringify(body(id, { routing_config: { graph_engine: 'age', kafka_topic_mode: 'realtime' }, payload: { note: 'CANARY-PAYLOAD' }, source_raw: 'CANARY-RAW' })));

  const offsets = new Map<string, number>();
  const SENTINEL_2 = randomUUID();
  const OPAQUE = 'My-Trace.ID:42';
  const OPAQUE_EVENT = randomUUID();
  const PRIORITY_EVENT = randomUUID();

  it('3. every structural and body defect is DLQ\'d with its closed reason, never classified; the mismatch reached neither the contract check nor the rules', async () => {
    for (const c of cases) {
      offsets.set(c.name, c.viaConsole ? await produceWithNullProducedAt(c.eventId) : await produce(c.value(c.eventId), c.headers()));
    }
    await produceValid(OPAQUE_EVENT, envelope({ request_id: OPAQUE }));
    await produceValid(PRIORITY_EVENT, envelope(), { routing_config: { graph_engine: 'age', kafka_topic_mode: 'priority' } });
    const last = await produceValid(SENTINEL_2);

    await waitFor('the offset past the final sentinel', async () => ((await committedOffset()) === last + 1 ? true : undefined), 180_000);
    await waitFor('every poison DLQ record', async () => (cases.every((c) => dlqFor(offsets.get(c.name)!).length > 0) ? true : undefined), 60_000);
    await waitFor('the final sentinel classified', async () => (isClassified(SENTINEL_2) ? true : undefined), 60_000);

    for (const c of cases) {
      const records = dlqFor(offsets.get(c.name)!);
      expect({ name: c.name, reason: records[0].value.failure_reason }).toEqual({ name: c.name, reason: c.reason });
      expect(isClassified(c.eventId)).toBe(false);
    }
    // Refused BEFORE tenant-aware work: the mismatch never reached the contract check or the rule engine.
    const mismatch = cases.find((c) => c.name === 'header Org A / body Org B')!;
    expect(contractCalls.some((c) => c.organizationId === ORG_B || c.eventType === 'cstest_mismatch')).toBe(false);
    expect(ruleCalls).not.toContain(sourceRaw(mismatch.eventId));
    // Anti-vacuity: valid Org A traffic DID go through the real checker and the real rules.
    expect(contractCalls.some((c) => c.organizationId === ORG_A && c.eventType === 'cstest_event')).toBe(true);
    expect(ruleCalls).toContain(sourceRaw(SENTINEL_2));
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

  it('5. every structural DLQ record is the CANONICAL record on orqentra.dlq.pipeline: schema, key, headers, unverified organization', () => {
    const toCheck: Array<[string, number]> = [['malformed JSON (outage record)', poison], ...[...offsets.entries()]];
    for (const [name, offset] of toCheck) {
      const record = dlqFor(offset)[0];
      const ok = conformsToContract(record.value);
      expect({ name, ok, errors: conformsToContract.errors ?? null }).toEqual({ name, ok: true, errors: null });
      expect(record.key).toBe(`${inputTopic}:0:${offset}`);
      expect(record.value.source_offset).toBe(String(offset));
      expect(record.value).not.toHaveProperty('raw_event');
      expect(record.value).not.toHaveProperty('failure_details');
      expect(record.value.refused_by).toBe('orqentra-classify');
      expect(record.value.source_key).toBeNull();
      expect(record.headers.service_name).toBe('orqentra-classify');
      expect(record.headers.schema_version).toBe('1');
      expect(record.headers.produced_at).toBe(record.value.refused_at);
      expect(JSON.stringify(record)).not.toContain('CANARY');
      // A structural or body refusal never verifies the organization in classify.
      expect(record.headers).not.toHaveProperty('organization_id');
      expect(record.value).toMatchObject({
        organization_id: null, organization_verified: false, connector_id: null, source_event_id: null, source_idempotency_key: null,
      });
    }
    expect(dlqFor(offsets.get('body invalid kafka_topic_mode')!)[0].value).toMatchObject({
      failure_detail_code: 'body.routing_config', source_request_id: 'req-body-1',
    });
    expect(dlqFor(offsets.get('missing request_id header')!)[0].value.source_request_id).toBeNull();
    const mismatch = dlqFor(offsets.get('header Org A / body Org B')!)[0];
    expect(JSON.stringify(mismatch)).not.toContain(ORG_A);
    expect(JSON.stringify(mismatch)).not.toContain(ORG_B);
  });

  it('6. valid records are classified on the ONE classified topic: opaque request id verbatim, a priority route and a bulk route', () => {
    const opaque = classifiedFor(OPAQUE_EVENT)[0];
    expect(opaque.headers.request_id).toBe(OPAQUE);
    expect(opaque.headers.service_name).toBe('orqentra-classify');
    expect(opaque.headers.organization_id).toBe(ORG_A);
    expect(opaque.headers.schema_version).toBe('1');
    expect(opaque.headers.event_id).toBe(OPAQUE_EVENT);
    expect(opaque.key).toBe(`${ORG_A}:${CONNECTOR}`);
    expect(opaque.value.source_idempotency_key).toBe(createHash('sha256').update(OPAQUE_EVENT).digest('hex'));
    expect((opaque.value.payload as Record<string, unknown>)._source_event_type).toBe('cstest_event');
    expect(opaque.value.classified_route).toBe('bulk');
    expect(opaque.headers.classified_route).toBe('bulk');

    const priority = classifiedFor(PRIORITY_EVENT)[0];
    expect(priority.value.classified_route).toBe('priority');
    expect(priority.headers.classified_route).toBe('priority');
    expect(dlq.some((d) => d.value.source_event_id === OPAQUE_EVENT || d.value.source_event_id === PRIORITY_EVENT)).toBe(false);
  });

  it('7. the EXISTING undeclared-event branch (checker STUBBED false for one type — not global enforcement): canonical DLQ with a verified organization', async () => {
    const eventId = randomUUID();
    const requestId = 'req-undeclared-1';
    const offset = await produceValid(eventId, envelope({ request_id: requestId }), {
      payload: { _source_event_type: UNDECLARED_TYPE, note: 'CANARY-PAYLOAD' },
    });
    await waitFor('the undeclared DLQ record', async () => (dlqFor(offset).length > 0 ? true : undefined), 120_000);
    await waitFor('the offset committed', async () => ((await committedOffset()) === offset + 1 ? true : undefined), 60_000);

    const record = dlqFor(offset)[0];
    expect(conformsToContract(record.value)).toBe(true);
    expect(record.key).toBe(`${inputTopic}:0:${offset}`);
    expect(record.headers.organization_id).toBe(ORG_A);
    expect(record.headers.request_id).toBe(requestId);
    expect(record.value).toMatchObject({
      refused_by: 'orqentra-classify',
      failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE',
      failure_detail_code: 'event_type_contract',
      organization_id: ORG_A, organization_verified: true,
      connector_id: CONNECTOR, source_event_id: eventId,
      source_idempotency_key: createHash('sha256').update(eventId).digest('hex'),
      source_request_id: requestId,
    });
    expect(JSON.stringify(record)).not.toContain(UNDECLARED_TYPE);
    expect(JSON.stringify(record)).not.toContain('CANARY');
    expect(isClassified(eventId)).toBe(false);
    expect(ruleCalls).not.toContain(sourceRaw(eventId));
  });

  it('8. INJECTED top-level rule-engine failure: no DLQ, no commit, redelivery; after recovery it is classified and committed', async () => {
    const eventId = randomUUID();
    const dlqBefore = dlq.length;
    ruleFaultRaw = sourceRaw(eventId);
    let offset = -1;
    try {
      offset = await produceValid(eventId);
      await waitFor('the rule engine failing on redelivery (at least twice)',
        async () => (ruleThrows.filter((r) => r === sourceRaw(eventId)).length >= 2 ? true : undefined), 150_000);
      expect(await committedOffset()).toBe(offset);
      expect(isClassified(eventId)).toBe(false);
      expect(dlq.length).toBe(dlqBefore); // a transient failure is never DLQ'd
    } finally {
      ruleFaultRaw = null;
    }
    await waitFor('the record classified after recovery', async () => (isClassified(eventId) ? true : undefined), 240_000);
    await waitFor('the offset committed after recovery', async () => ((await committedOffset()) === offset + 1 ? true : undefined), 60_000);
    expect(dlqFor(offset)).toEqual([]);
  });

  const outage = async (label: string, route: 'priority' | 'bulk', observerSuffix: string) => {
    await classifiedObserver?.disconnect();
    classifiedObserver = undefined;
    await admin.deleteTopics({ topics: [classifiedTopic] });
    await waitFor('the classified topic deleted', async () => (!(await admin.listTopics()).includes(classifiedTopic) ? true : undefined), 60_000);

    const eventId = randomUUID();
    const dlqBefore = dlq.length;
    const failuresBefore = publishFailures.filter((f) => f.topic === classifiedTopic && f.route === route).length;
    const offset = await produceValid(eventId, envelope(), {
      routing_config: { graph_engine: 'age', kafka_topic_mode: route },
    });

    await waitFor(`a real classified-topic publish failure for the ${label} record`,
      async () => (publishFailures.filter((f) => f.topic === classifiedTopic && f.route === route).length > failuresBefore ? true : undefined), 150_000);
    expect(await committedOffset()).toBe(offset);
    expect(dlq.length).toBe(dlqBefore); // an output failure is never DLQ'd

    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: classifiedTopic, numPartitions: 1 }] });
    await startClassifiedObserver(observerSuffix);
    await waitFor(`the ${label} record classified once the topic exists`, async () => (isClassified(eventId) ? true : undefined), 240_000);
    await waitFor('the offset committed', async () => ((await committedOffset()) === offset + 1 ? true : undefined), 60_000);
    expect(classifiedFor(eventId)[0].headers.classified_route).toBe(route);
    expect(dlqFor(offset)).toEqual([]);
  };

  it('9. classified topic ABSENT, PRIORITY-routed record: neither DLQ\'d nor committed; once the topic exists it is classified and committed', async () => {
    await outage('priority-routed', 'priority', 'b');
  });

  it('10. classified topic ABSENT, BULK-routed record: the same delivery path on the same one topic', async () => {
    await outage('bulk-routed', 'bulk', 'c');
  });
});
