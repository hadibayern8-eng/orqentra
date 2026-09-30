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
import { GraphTraversalService } from './graph/graph-traversal.service';
import { UesValidatorService } from './ues/ues-validator.service';
import { ClassifiedEvent } from './interfaces/classified-event.interface';
import { ClassifiedKafkaRecord, EnrichService } from './enrich.service';

/**
 * REAL-KAFKA proof of enrich's SAFE REFUSAL and five-header verification (Platform Pipeline Hardening).
 *
 * Runs ONLY under scripts/test-enrich-structural-harness.ps1: a DISPOSABLE KRaft broker (per-run CLUSTER_ID, auto
 * topic creation disabled) on its own network and port. Without that environment the suite is skipped; it refuses to
 * run unless the broker reports the harness's own cluster id. Enrich has no Redis, no PostgreSQL/AGE and no Neo4j,
 * so none is started. Because the broker is disposable, the service runs on its OWN DEFAULT topic names:
 * orqentra.pipeline.classified → orqentra.normalized.events, refusals to orqentra.dlq.pipeline. The REAL UES
 * validator runs against contracts/universal-event-schema.json.
 *
 * Everything is observed from the broker — committed offsets (admin.fetchOffsets), the normalized and DLQ topics,
 * and valid SENTINEL records produced behind poison records:
 *   1. with the DLQ ABSENT, a malformed-JSON record is NOT committed, IS redelivered, blocks its sentinel;
 *   2. once the DLQ exists it is DLQ'd as MESSAGE_NOT_JSON, then the offset and the sentinel move;
 *   3. every structural, ingress-body and final-UES defect is DLQ'd with its closed reason, never normalized; the
 *      malformed-entities records do NOT poison-loop; the Org A / Org B record never reached the graph step;
 *   4. headers arrive as real KafkaJS runtime values;
 *   5. every DLQ record is the canonical record (schema, key, headers, verified-only organization, no canaries);
 *   6. valid PRIORITY and BULK records are normalized (opaque request id verbatim, UES body version 1.0.0);
 *   7. an INJECTED graph THROW: no DLQ, no commit, redelivery; after recovery the record is normalized;
 *   8. an INJECTED malformed graph RESULT: the same — enrich-owned output is never blamed on the source record;
 *   9. normalized topic ABSENT, PRIORITY record: no DLQ, no commit; once the topic exists it is normalized;
 *  10. the same for a BULK record.
 * The graph faults are injected at enrich's current dependency seam (GraphTraversalService, a placeholder); they are
 * NOT evidence about a real Neo4j or AGE graph store.
 */
const env = {
  brokers: process.env.ENRICH_STRUCTURAL_KAFKA_BROKERS,
  clusterId: process.env.ENRICH_STRUCTURAL_CLUSTER_ID,
  kafkaContainer: process.env.ENRICH_STRUCTURAL_KAFKA_CONTAINER,
  runId: process.env.ENRICH_STRUCTURAL_RUN_ID,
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

describeReal('enrich safe refusal against REAL Kafka (disposable)', () => {
  jest.setTimeout(900_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  // The service's OWN defaults, on a disposable broker.
  const inputTopic = 'orqentra.pipeline.classified';
  const normalizedTopic = 'orqentra.normalized.events';
  const dlqTopic = 'orqentra.dlq.pipeline';
  const groupId = `orqentra-estest-enrich-${run}`;

  let kafka: Kafka;
  let admin: Admin;
  let producer: Producer;
  let app: TestingModule;
  let normalizedObserver: Consumer | undefined;
  let dlqObserver: Consumer | undefined;

  const publishFailures: Array<{ topic: string; route: string | undefined }> = [];
  const normalized: Array<{ key: string | null; value: Record<string, unknown>; headers: Record<string, string> }> = [];
  const dlq: Array<{ key: string | null; headers: Record<string, string>; value: Record<string, unknown> }> = [];
  const seen: Array<{ offset: string; valueIsNull: boolean; shapes: Record<string, string> }> = [];
  const graphCalls: Array<{ eventId: string; organizationId: string }> = [];
  const graphFaults = new Map<string, 'throw' | 'malformed'>();
  const graphFaultHits: string[] = [];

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

  const idempotencyKey = (eventId: string) => createHash('sha256').update(eventId).digest('hex');

  /** A classified event exactly as orqentra-classify publishes it (canonical identifiers; passes the real UES). */
  const body = (eventId: string, overrides: Record<string, unknown> = {}): ClassifiedEvent & Record<string, unknown> => ({
    event_id: eventId,
    source_idempotency_key: idempotencyKey(eventId),
    processing_time: new Date().toISOString(),
    arrival_lag_sec: 1,
    is_late_arrival: false,
    validation_time: new Date().toISOString(),
    organization_id: ORG_A,
    connector_id: CONNECTOR,
    event_time: new Date().toISOString(),
    source_category: 'erp',
    source_system: 'estest',
    source_raw: `estest/${eventId}`,
    payload: { _source_event_type: 'estest_event', n: eventId },
    entities: [{ canonical_id: 'ent_estest', type: 'system', name: `estest/${eventId}`, role: 'affected', resolution_method: 'exact' }],
    entity_resolution_status: 'resolved',
    routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' },
    resolution_time: new Date().toISOString(),
    category: 'operational',
    subcategory: 'logistics',
    preliminary_severity: 'info',
    ai_tags: [],
    classification_time: new Date().toISOString(),
    classification_rule_id: 'erp.operational.logistics.info',
    classified_route: 'bulk',
    ...overrides,
  });

  const envelope = (overrides: Record<string, unknown> = {}, omit: string[] = []): IHeaders => {
    const h: Record<string, unknown> = {
      schema_version: '1',
      organization_id: ORG_A,
      request_id: randomUUID(),
      service_name: 'orqentra-classify',
      produced_at: new Date().toISOString(),
      ...overrides,
    };
    for (const k of omit) delete h[k];
    return h as IHeaders;
  };

  const produce = async (value: string | Buffer | null, headers: IHeaders): Promise<number> => {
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
      'service_name=orqentra-classify', 'produced_at=NULLMARKER',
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
  const normalizedFor = (eventId: string) => normalized.filter((r) => r.value.event_id === eventId);
  const isNormalized = (eventId: string) => normalizedFor(eventId).length > 0;

  const startNormalizedObserver = async (suffix: string) => {
    normalizedObserver = kafka.consumer({ groupId: `${groupId}-normalized-observer-${suffix}` });
    await normalizedObserver.connect();
    await normalizedObserver.subscribe({ topics: [normalizedTopic], fromBeginning: true });
    await normalizedObserver.run({
      eachMessage: async ({ message }) => {
        const headers = Object.fromEntries(Object.entries(message.headers ?? {}).map(([k, v]) => [k, String(v)]));
        normalized.push({ key: message.key?.toString() ?? null, value: JSON.parse(message.value!.toString()), headers });
      },
    });
  };

  beforeAll(async () => {
    const brokerPorts = env.brokers!.split(',').map((b) => b.split(':').pop()!);
    if (brokerPorts.some((p) => REAL_DEV_PORTS.includes(p)) || REAL_DEV_CONTAINERS.includes(env.kafkaContainer!)
        || run.length < 8) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }

    kafka = new Kafka({ clientId: `estest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) {
      throw new Error('Refusing to run: the broker is not the harness\'s disposable cluster.');
    }

    // Input and normalized topics exist; the DLQ is deliberately ABSENT so the first refusal genuinely fails.
    await admin.createTopics({
      waitForLeaders: true,
      topics: [{ topic: inputTopic, numPartitions: 1 }, { topic: normalizedTopic, numPartitions: 1 }],
    });
    expect(await admin.listTopics()).not.toContain(dlqTopic);

    producer = kafka.producer();
    await producer.connect();

    // The service must reach all three topics by its OWN defaults.
    delete process.env.KAFKA_CLASSIFIED_TOPIC;
    delete process.env.KAFKA_NORMALIZED_TOPIC;
    delete process.env.KAFKA_DLQ_TOPIC;
    Object.assign(process.env, {
      KAFKA_BROKERS: env.brokers,
      KAFKA_CLIENT_ID: `orqentra-enrich-estest-${run}`,
      KAFKA_CONSUMER_GROUP: groupId,
    });

    app = await Test.createTestingModule({
      providers: [KafkaProducerService, GraphTraversalService, UesValidatorService, EnrichService, KafkaConsumerService],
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

    // The REAL graph placeholder, observed. For marked records a THROW or a MALFORMED RESULT is injected at this seam.
    const graph = app.get(GraphTraversalService);
    const realGraph = graph.getDownstreamEntities.bind(graph);
    jest.spyOn(graph, 'getDownstreamEntities').mockImplementation(async (event: ClassifiedEvent) => {
      graphCalls.push({ eventId: event.event_id, organizationId: event.organization_id });
      const fault = graphFaults.get(event.event_id);
      if (fault !== undefined) {
        graphFaultHits.push(event.event_id);
        if (fault === 'throw') throw new Error('injected graph failure');
        return [42, null] as unknown as string[];
      }
      return realGraph(event);
    });

    const service = app.get(EnrichService);
    const realHandle = service.handleRecord.bind(service);
    jest.spyOn(service, 'handleRecord').mockImplementation(async (record: ClassifiedKafkaRecord) => {
      const shapes: Record<string, string> = {};
      for (const [k, v] of Object.entries(record.headers ?? {})) shapes[k] = shapeOf(v);
      seen.push({ offset: record.offset, valueIsNull: record.value === null, shapes });
      return realHandle(record);
    });

    await startNormalizedObserver('a');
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
      if (Date.now() > deadline) throw new Error('the enrich consumer never became live');
    }
    await new Promise((r) => setTimeout(r, 3_000));
  });

  afterAll(async () => {
    await app?.close();
    await normalizedObserver?.disconnect();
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
    expect(isNormalized(SENTINEL_1)).toBe(false);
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
    await waitFor('the sentinel normalized', async () => (isNormalized(SENTINEL_1) ? true : undefined), 120_000);
    await waitFor('the offset past the sentinel', async () => ((await committedOffset()) === sentinel + 1 ? true : undefined), 60_000);

    expect(dlqFor(poison)[0].value.failure_reason).toBe('MESSAGE_NOT_JSON');
    expect(JSON.stringify(dlqFor(poison)[0])).not.toContain('not json');
  });

  // ── Every structural, ingress-body and final-UES defect, produced for real ────────────────────────

  const malformedUtf8 = (id: string): Buffer => {
    const json = Buffer.from(JSON.stringify(body(id, { source_raw: 'XX' })), 'utf8');
    const at = json.indexOf(Buffer.from('XX'));
    json[at] = 0xc3; json[at + 1] = 0x28;
    return json;
  };

  const cases: Array<{
    name: string; reason: string; detail: string | null; value: (id: string) => string | Buffer | null; headers: () => IHeaders;
    eventId: string; viaConsole?: boolean;
  }> = [];
  const add = (name: string, reason: string, detail: string | null, headers: () => IHeaders,
    value?: (id: string) => string | Buffer | null, viaConsole = false) => {
    const eventId = randomUUID();
    cases.push({ name, reason, detail, headers, eventId, value: value ?? ((id) => JSON.stringify(body(id))), viaConsole });
  };
  const bodyWith = (overrides: Record<string, unknown>) => (id: string) => JSON.stringify(body(id, overrides));
  add('missing request_id header', 'ENVELOPE_HEADER_MISSING', 'request_id', () => envelope({}, ['request_id']));
  add('missing schema_version header', 'ENVELOPE_HEADER_MISSING', 'schema_version', () => envelope({}, ['schema_version']));
  add('null produced_at header', 'ENVELOPE_HEADER_MALFORMED', 'produced_at', () => envelope(), undefined, true);
  add('empty organization_id header', 'ENVELOPE_HEADER_MALFORMED', 'organization_id', () => envelope({ organization_id: Buffer.alloc(0) }));
  add('repeated service_name header', 'ENVELOPE_HEADER_MALFORMED', 'service_name', () => envelope({ service_name: ['orqentra-classify', 'orqentra-classify'] }));
  add('schema_version "1.0"', 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version', () => envelope({ schema_version: '1.0' }));
  add('invalid request_id', 'ENVELOPE_HEADER_MALFORMED', 'request_id', () => envelope({ request_id: 'bad id, with spaces' }));
  add('wrong service_name', 'ENVELOPE_PRODUCER_UNEXPECTED', 'service_name', () => envelope({ service_name: 'orqentra-resolve' }));
  add('malformed produced_at', 'ENVELOPE_HEADER_MALFORMED', 'produced_at', () => envelope({ produced_at: '2026-09-29T10:00:00Z' }));
  add('header Org A / body Org B (priority)', 'ENVELOPE_ORGANIZATION_MISMATCH', 'organization_id', () => envelope(),
    bodyWith({ organization_id: ORG_B, classified_route: 'priority' }));
  add('null Kafka value', 'MESSAGE_VALUE_MISSING', null, () => envelope(), () => null);
  add('malformed UTF-8 value', 'MESSAGE_NOT_JSON', null, () => envelope(), malformedUtf8);
  add('primitive JSON body', 'SCHEMA_VALIDATION_FAILED', 'body', () => envelope(), () => '42');
  add('array JSON body', 'SCHEMA_VALIDATION_FAILED', 'body', () => envelope(), (id) => JSON.stringify([body(id)]));
  add('body missing category', 'SCHEMA_VALIDATION_FAILED', 'body.category', () => envelope(), bodyWith({ category: undefined }));
  add('entities not an array', 'SCHEMA_VALIDATION_FAILED', 'body.entities', () => envelope(), bodyWith({ entities: 'ent_1' }));
  add('entities containing null', 'SCHEMA_VALIDATION_FAILED', 'body.entities', () => envelope(), bodyWith({ entities: [null] }));
  add('payload a string', 'SCHEMA_VALIDATION_FAILED', 'body.payload', () => envelope(),
    bodyWith({ payload: 'CANARY-PAYLOAD', event_time: '2026-01-15 10:00:00' }));
  add('payload an array', 'SCHEMA_VALIDATION_FAILED', 'body.payload', () => envelope(),
    bodyWith({ payload: ['CANARY-PAYLOAD'], event_time: '2026-01-15 10:00:00' }));
  add('final UES failure (source_category outside the UES enum)', 'UES_VALIDATION_FAILURE', 'ues.source_category',
    () => envelope({ request_id: 'req-ues-1' }),
    bodyWith({ source_category: 'crm', source_raw: 'CANARY-RAW', payload: { note: 'CANARY-PAYLOAD' } }));

  const offsets = new Map<string, number>();
  const SENTINEL_2 = randomUUID();
  const OPAQUE = 'My-Trace.ID:42';
  const OPAQUE_EVENT = randomUUID();
  const PRIORITY_EVENT = randomUUID();

  it('3. every structural, ingress-body and final-UES defect is DLQ\'d with its closed reason, never normalized; no poison loop; the mismatch never reached the graph', async () => {
    for (const c of cases) {
      offsets.set(c.name, c.viaConsole ? await produceWithNullProducedAt(c.eventId) : await produce(c.value(c.eventId), c.headers()));
    }
    await produceValid(OPAQUE_EVENT, envelope({ request_id: OPAQUE }));
    await produceValid(PRIORITY_EVENT, envelope(), { classified_route: 'priority', preliminary_severity: 'warning' });
    const last = await produceValid(SENTINEL_2);

    // The offset moving past the final sentinel is itself the no-poison-loop proof for the malformed entities.
    await waitFor('the offset past the final sentinel', async () => ((await committedOffset()) === last + 1 ? true : undefined), 180_000);
    await waitFor('every poison DLQ record', async () => (cases.every((c) => dlqFor(offsets.get(c.name)!).length > 0) ? true : undefined), 60_000);
    await waitFor('the final sentinel normalized', async () => (isNormalized(SENTINEL_2) ? true : undefined), 60_000);

    for (const c of cases) {
      const records = dlqFor(offsets.get(c.name)!);
      expect({ name: c.name, reason: records[0].value.failure_reason, detail: records[0].value.failure_detail_code })
        .toEqual({ name: c.name, reason: c.reason, detail: c.detail });
      expect(isNormalized(c.eventId)).toBe(false);
    }
    // Refused BEFORE tenant-aware enrichment: the mismatch never reached the graph step.
    const mismatch = cases.find((c) => c.name.startsWith('header Org A / body Org B'))!;
    expect(graphCalls.some((g) => g.eventId === mismatch.eventId || g.organizationId === ORG_B)).toBe(false);
    // Anti-vacuity: a valid priority record DID reach the graph step, under the verified organization.
    expect(graphCalls).toContainEqual({ eventId: PRIORITY_EVENT, organizationId: ORG_A });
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

  it('5. every DLQ record is the CANONICAL record on orqentra.dlq.pipeline: schema, key, headers, verified-only organization, no canaries', () => {
    const toCheck: Array<[string, number]> = [['malformed JSON (outage record)', poison], ...[...offsets.entries()]];
    for (const [name, offset] of toCheck) {
      const record = dlqFor(offset)[0];
      const ok = conformsToContract(record.value);
      expect({ name, ok, errors: conformsToContract.errors ?? null }).toEqual({ name, ok: true, errors: null });
      expect(record.key).toBe(`${inputTopic}:0:${offset}`);
      expect(record.value.source_offset).toBe(String(offset));
      expect(record.value).not.toHaveProperty('raw_event');
      expect(record.value).not.toHaveProperty('failure_details');
      expect(record.value.refused_by).toBe('orqentra-enrich');
      expect(record.value.source_key).toBeNull();
      expect(record.headers.service_name).toBe('orqentra-enrich');
      expect(record.headers.schema_version).toBe('1');
      expect(record.headers.produced_at).toBe(record.value.refused_at);
      expect(JSON.stringify(record)).not.toContain('CANARY');
      if (record.value.failure_reason === 'UES_VALIDATION_FAILURE') {
        // Ingress passed and the organizations agreed: verified, with re-checked canonical identifiers.
        const c = cases.find((x) => x.name === name)!;
        expect(record.headers.organization_id).toBe(ORG_A);
        expect(record.value).toMatchObject({
          organization_id: ORG_A, organization_verified: true, connector_id: CONNECTOR,
          source_event_id: c.eventId, source_idempotency_key: idempotencyKey(c.eventId), source_request_id: 'req-ues-1',
        });
      } else {
        expect(record.headers).not.toHaveProperty('organization_id');
        expect(record.value).toMatchObject({
          organization_id: null, organization_verified: false, connector_id: null, source_event_id: null, source_idempotency_key: null,
        });
      }
    }
    expect(dlqFor(offsets.get('missing request_id header')!)[0].value.source_request_id).toBeNull();
    const mismatch = dlqFor(offsets.get('header Org A / body Org B (priority)')!)[0];
    expect(JSON.stringify(mismatch)).not.toContain(ORG_A);
    expect(JSON.stringify(mismatch)).not.toContain(ORG_B);
  });

  it('6. valid PRIORITY and BULK records are normalized on the ONE normalized topic, opaque request id verbatim', () => {
    const bulk = normalizedFor(OPAQUE_EVENT)[0];
    expect(bulk.headers.request_id).toBe(OPAQUE);
    expect(bulk.headers.service_name).toBe('orqentra-enrich');
    expect(bulk.headers.organization_id).toBe(ORG_A);
    expect(bulk.headers.schema_version).toBe('1');
    expect(bulk.headers.event_id).toBe(OPAQUE_EVENT);
    expect(bulk.headers.classified_route).toBe('bulk');
    expect(bulk.key).toBe(`${ORG_A}:${CONNECTOR}`);
    expect(bulk.value.schema_version).toBe('1.0.0'); // the UES BODY version
    expect(bulk.value.source_idempotency_key).toBe(idempotencyKey(OPAQUE_EVENT));
    expect((bulk.value.payload as Record<string, unknown>)._source_event_type).toBe('estest_event');
    expect(bulk.value).not.toHaveProperty('classified_route');
    expect((bulk.value.business_impact as Record<string, unknown>).downstream_entities).toEqual([]);
    expect(graphCalls.some((g) => g.eventId === OPAQUE_EVENT)).toBe(false); // bulk: no graph step

    const priority = normalizedFor(PRIORITY_EVENT)[0];
    expect(priority.headers.classified_route).toBe('priority');
    expect((priority.value.business_impact as Record<string, unknown>).downstream_entities).toEqual([]); // the placeholder
    expect(dlq.some((d) => d.value.source_event_id === OPAQUE_EVENT || d.value.source_event_id === PRIORITY_EVENT)).toBe(false);
  });

  const graphFault = async (fault: 'throw' | 'malformed') => {
    const eventId = randomUUID();
    const dlqBefore = dlq.length;
    graphFaults.set(eventId, fault);
    let offset = -1;
    try {
      offset = await produceValid(eventId, envelope(), { classified_route: 'priority', preliminary_severity: 'high' });
      await waitFor(`the ${fault} graph fault on redelivery (at least twice)`,
        async () => (graphFaultHits.filter((id) => id === eventId).length >= 2 ? true : undefined), 150_000);
      expect(await committedOffset()).toBe(offset);
      expect(isNormalized(eventId)).toBe(false);
      expect(dlq.length).toBe(dlqBefore); // enrich-owned failure: never DLQ'd, never blamed on the source record
    } finally {
      graphFaults.delete(eventId);
    }
    await waitFor('the record normalized after recovery', async () => (isNormalized(eventId) ? true : undefined), 240_000);
    await waitFor('the offset committed after recovery', async () => ((await committedOffset()) === offset + 1 ? true : undefined), 60_000);
    expect(dlqFor(offset)).toEqual([]);
  };

  it('7. INJECTED graph THROW: no DLQ, no commit, redelivery; after recovery it is normalized and committed', async () => {
    await graphFault('throw');
  });

  it('8. INJECTED malformed graph RESULT: no DLQ (never UES_VALIDATION_FAILURE), no commit, redelivery; then recovery', async () => {
    await graphFault('malformed');
  });

  const outage = async (route: 'priority' | 'bulk', observerSuffix: string) => {
    await normalizedObserver?.disconnect();
    normalizedObserver = undefined;
    await admin.deleteTopics({ topics: [normalizedTopic] });
    await waitFor('the normalized topic deleted', async () => (!(await admin.listTopics()).includes(normalizedTopic) ? true : undefined), 60_000);

    const eventId = randomUUID();
    const dlqBefore = dlq.length;
    const failuresBefore = publishFailures.filter((f) => f.topic === normalizedTopic && f.route === route).length;
    const offset = await produceValid(eventId, envelope(), { classified_route: route });

    await waitFor(`a real normalized-topic publish failure for the ${route} record`,
      async () => (publishFailures.filter((f) => f.topic === normalizedTopic && f.route === route).length > failuresBefore ? true : undefined), 150_000);
    expect(await committedOffset()).toBe(offset);
    expect(dlq.length).toBe(dlqBefore); // an output failure is never DLQ'd

    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: normalizedTopic, numPartitions: 1 }] });
    await startNormalizedObserver(observerSuffix);
    await waitFor(`the ${route} record normalized once the topic exists`, async () => (isNormalized(eventId) ? true : undefined), 240_000);
    await waitFor('the offset committed', async () => ((await committedOffset()) === offset + 1 ? true : undefined), 60_000);
    expect(normalizedFor(eventId)[0].headers.classified_route).toBe(route);
    expect(dlqFor(offset)).toEqual([]);
  };

  it('9. normalized topic ABSENT, PRIORITY record: neither DLQ\'d nor committed; once the topic exists it is normalized and committed', async () => {
    await outage('priority', 'b');
  });

  it('10. normalized topic ABSENT, BULK record: the same delivery path', async () => {
    await outage('bulk', 'c');
  });
});
