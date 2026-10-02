import 'reflect-metadata';
import { spawnSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { INestApplication, Logger } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { Admin, Consumer, Kafka, Producer } from 'kafkajs';
import { Pool } from 'pg';
import { AppModule } from '../../src/app.module';
import { prepareValidateRuntime } from '../../src/bootstrap';

/**
 * H1c-F4 → H1c-F5 ACTIVATION, END TO END, DISPOSABLE ONLY.
 *
 *   A. a PRE-F4 raw event (no fence) exists on a raw partition;
 *   B. the barrier is captured (legacy ingest quiesced: nothing else produces);
 *   C. the PRE-F5 validate processes it — modelled by a stand-in member of the SAME consumer group that handles the
 *      record and lets KafkaJS commit after eachMessage resolves, exactly the commit path validate uses. While the
 *      group is below the barrier the activation gate is REFUSED;
 *   D. F4 ingest produces a FENCED event under G1 (after the barrier);
 *   E. the group has committed past the barrier;
 *   F. the activation gate is READY;
 *   H. the declaration NARROWS (G1's type removed) and V042 opens G2 — before F5 consumes anything;
 *   G. the PRODUCTION F5 validate (prepareValidateRuntime + AppModule) joins the group and consumes the fenced event;
 *   I. the already-accepted G1 event VALIDATES under G1 history — and the unfenced pre-F4 event never reached F5.
 *
 * Runs only under scripts/test-validate-fence-harness.ps1 (a throwaway PostgreSQL with the F2a owner, V042 and the
 * committed F5 grant; a throwaway KRaft broker; a throwaway Redis). It seeds its own organization and connector as the
 * disposable OWNER, which is also the only identity that moves the declaration.
 */

const env = {
  pgHost: process.env.VALIDATE_FENCE_PG_HOST,
  pgPort: process.env.VALIDATE_FENCE_PG_PORT,
  pgDatabase: process.env.VALIDATE_FENCE_PG_DATABASE,
  pgPassword: process.env.VALIDATE_FENCE_PG_PASSWORD,
  ownerPassword: process.env.VALIDATE_FENCE_OWNER_PASSWORD,
  brokers: process.env.VALIDATE_FENCE_KAFKA_BROKERS,
  clusterId: process.env.VALIDATE_FENCE_CLUSTER_ID,
  redisPort: process.env.VALIDATE_FENCE_REDIS_PORT,
  runId: process.env.VALIDATE_FENCE_RUN_ID,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const suite = configured ? describe : describe.skip;

const ORG = 'f5e20000-0000-4000-8000-0000000000a1';
const CONN = 'f5e2c000-0000-4000-8000-0000000000a1';
const VALIDATED = 'orqentra.pipeline.validated';
const DLQ = 'orqentra.dlq.pipeline';
const VALIDATE_DIR = join(__dirname, '..', '..');
const CLI = join(__dirname, 'cli.ts');

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
async function waitFor<T>(what: string, probe: () => Promise<T | undefined>, timeoutMs: number): Promise<T> {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    const v = await probe();
    if (v !== undefined) return v;
    if (Date.now() > deadline) throw new Error(`timed out waiting for: ${what}`);
    await sleep(250);
  }
}
const entry = (eventType: string) => ({ event_type: eventType, default_category: 'commercial', default_subcategory: 'sales', default_severity: 'info' });

suite('H1c-F4 → F5 activation through the raw-backlog barrier (disposable PostgreSQL + Kafka + Redis)', () => {
  jest.setTimeout(900_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  const RAW = `orqentra.raw.events.e2e${run}`;
  const GROUP = `orqentra-validate-e2e-${run}`;
  const dir = mkdtempSync(join(tmpdir(), 'orq-f5-e2e-'));
  const artifact = join(dir, 'barrier.json');

  let owner: Pool;
  let kafka: Kafka;
  let admin: Admin;
  let producer: Producer;
  let observer: Consumer;
  let app: INestApplication | undefined;
  const validated = new Map<string, Record<string, unknown>>();
  const dlq: Array<Record<string, unknown>> = [];
  const lookups: string[] = [];

  const gate = () => {
    const r = spawnSync(process.execPath, ['-r', 'ts-node/register/transpile-only', CLI, 'verify', '--brokers', env.brokers!, '--group', GROUP, '--artifact', artifact], {
      cwd: VALIDATE_DIR, encoding: 'utf8', timeout: 120_000,
    });
    return { code: r.status, out: (r.stdout ?? '').trim() };
  };
  const committed = async () => {
    const [t] = await admin.fetchOffsets({ groupId: GROUP, topics: [RAW] });
    return t.partitions.find((p) => p.partition === 0)!.offset; // a decimal STRING, '-1' when none
  };
  const rawEvent = (eventType: string) => ({
    event_id: randomUUID(),
    source_idempotency_key: randomUUID().replace(/-/g, '').padEnd(64, '0'),
    processing_time: new Date().toISOString(),
    arrival_lag_sec: 1,
    organization_id: ORG,
    connector_id: CONN,
    event_time: new Date().toISOString(),
    source_category: 'erp',
    source_system: 'odoo',
    source_raw: 'sale.order,1',
    payload: { _source_event_type: eventType },
  });
  const produce = async (ev: ReturnType<typeof rawEvent>, fence: string | null) => {
    const headers: Record<string, string> = {
      schema_version: '1', organization_id: ORG, request_id: randomUUID(), service_name: 'orqentra-ingest',
      produced_at: new Date().toISOString(),
    };
    if (fence !== null) headers.event_type_fence_generation = fence;
    const [meta] = await producer.send({ topic: RAW, messages: [{ partition: 0, key: `${ORG}:${CONN}`, value: JSON.stringify(ev), headers }] });
    return meta.baseOffset!;
  };

  beforeAll(async () => {
    if (run.length < 8 || /:(9092|29092)$/.test(env.brokers!) || ['5432', '5433'].includes(env.pgPort!) || env.redisPort === '6379'
        || !env.pgDatabase!.endsWith('_test') || env.pgHost !== '127.0.0.1') {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }
    owner = new Pool({ host: env.pgHost, port: Number(env.pgPort), database: env.pgDatabase, user: 'orqentra_dev', password: env.ownerPassword, max: 2 });
    owner.on('error', () => undefined);
    await owner.query(
      `INSERT INTO organizations (id, name, slug, region, plan_id)
       SELECT $1, 'F5 E2E Org', 'f5-e2e-org', 'eu-west', id FROM tenant_plans ORDER BY id LIMIT 1`, [ORG]);
    await owner.query(
      `INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions, ues_mapping, enabled)
       VALUES ($1, $2, 'erp', 'odoo', 'vault://f5-e2e/a1', 'polling', $3::jsonb, '{}', true)`,
      [CONN, ORG, JSON.stringify([entry('sale_order_created'), entry('invoice_paid')])]);

    kafka = new Kafka({ clientId: `f5e2e-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => undefined });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) throw new Error("Refusing to run: not the harness's disposable cluster.");
    expect((await admin.listTopics()).filter((t) => t.startsWith('orqentra.raw.events.'))).toEqual([]);
    await admin.createTopics({ waitForLeaders: true, topics: [RAW, VALIDATED, DLQ].map((topic) => ({ topic, numPartitions: 1 })) });
    producer = kafka.producer();
    await producer.connect();
    observer = kafka.consumer({ groupId: `${GROUP}-observer` });
    await observer.connect();
    await observer.subscribe({ topics: [VALIDATED, DLQ], fromBeginning: true });
    await observer.run({
      eachMessage: async ({ topic, message }) => {
        const value = JSON.parse(message.value!.toString()) as Record<string, unknown>;
        if (topic === VALIDATED) validated.set(String(value.event_id), value);
        else dlq.push(value);
      },
    });
    for (const m of ['log', 'warn', 'error', 'debug', 'verbose'] as const) jest.spyOn(Logger.prototype, m).mockImplementation(() => undefined);
  });

  afterAll(async () => {
    await app?.close();
    await observer?.disconnect().catch(() => undefined);
    await producer?.disconnect().catch(() => undefined);
    await admin?.deleteTopics({ topics: [RAW] }).catch(() => undefined);
    await admin?.disconnect().catch(() => undefined);
    await owner?.end();
    rmSync(dir, { recursive: true, force: true });
    jest.restoreAllMocks();
  });

  const U = rawEvent('sale_order_created'); // pre-F4, unfenced
  const X = rawEvent('invoice_paid'); // F4, fenced G1 — a type the narrowing removes

  it('A-B. a pre-F4 UNFENCED record exists; the barrier is captured over it', async () => {
    expect(await produce(U, null)).toBe('0');
    const r = spawnSync(process.execPath, ['-r', 'ts-node/register/transpile-only', CLI, 'capture', '--brokers', env.brokers!, '--group', GROUP, '--out', artifact], {
      cwd: VALIDATE_DIR, encoding: 'utf8', timeout: 120_000,
    });
    expect((r.stdout ?? '').trim()).toBe('BARRIER_CAPTURED partitions=1');
    expect(gate()).toEqual({ code: 2, out: `BARRIER_REFUSED group_offset_missing ${RAW}/0` });
  });

  it('C. the PRE-F5 validate stand-in processes the unfenced record in the SAME group and commits after eachMessage', async () => {
    const legacy = kafka.consumer({ groupId: GROUP });
    const handled: string[] = [];
    await legacy.connect();
    await legacy.subscribe({ topics: [RAW], fromBeginning: true });
    await legacy.run({
      eachMessage: async ({ message }) => {
        handled.push(String(JSON.parse(message.value!.toString()).event_id));
        // The pre-F5 envelope verifier ignores a missing fence; its durable handoff completes before this resolves.
        expect(message.headers?.event_type_fence_generation).toBeUndefined();
      },
    });
    await waitFor('the stand-in committed past the unfenced record', async () => ((await committed()) === '1' ? true : undefined), 120_000);
    await legacy.disconnect();
    expect(handled).toEqual([U.event_id]);
  });

  it('D-F. F4 ingest produces a FENCED G1 event after the barrier; the group is at the barrier → the gate is READY', async () => {
    expect(await produce(X, '1')).toBe('1');
    expect(await committed()).toBe('1');
    expect(gate()).toEqual({ code: 0, out: 'BARRIER_DRAINED partitions=1 vacuous=0' });
  });

  it('H. the declaration NARROWS (invoice_paid removed) → V042 opens G2, G1 superseded — before F5 consumes anything', async () => {
    await owner.query('UPDATE connectors SET event_type_definitions = $1::jsonb WHERE id = $2', [JSON.stringify([entry('sale_order_created')]), CONN]);
    const { rows } = await owner.query(
      'SELECT fence_generation::text AS g, superseded_at IS NOT NULL AS superseded FROM connector_event_type_declaration_generations WHERE connector_id = $1 ORDER BY fence_generation', [CONN]);
    expect(rows).toEqual([{ g: '1', superseded: true }, { g: '2', superseded: false }]);
  });

  it('G-I. the PRODUCTION F5 validate joins the group, consumes ONLY the fenced event, and validates it under G1', async () => {
    Object.assign(process.env, {
      POSTGRES_HOST: env.pgHost, POSTGRES_PORT: env.pgPort, POSTGRES_DB: env.pgDatabase, POSTGRES_USER: 'orqentra_validate',
      POSTGRES_PASSWORD: env.pgPassword, KAFKA_BROKERS: env.brokers, KAFKA_CLIENT_ID: `orqentra-validate-e2e-${run}`,
      KAFKA_CONSUMER_GROUP: GROUP, REDIS_HOST: '127.0.0.1', REDIS_PORT: env.redisPort, DEDUP_TTL_SEC: '3600',
    });
    delete process.env.KAFKA_VALIDATED_TOPIC;
    delete process.env.KAFKA_DLQ_TOPIC;
    const runtime = await prepareValidateRuntime(process.env); // the F5 startup posture against the real role
    const moduleRef = await Test.createTestingModule({ imports: [AppModule.forRoot(runtime)] }).compile();
    const { CONNECTOR_CONTRACT_LOOKUP } = await import('../../src/database/contract-database.module');
    const lookup = moduleRef.get(CONNECTOR_CONTRACT_LOOKUP);
    const real = lookup.lookup.bind(lookup);
    jest.spyOn(lookup, 'lookup').mockImplementation(async (org: string, conn: string, generation: string) => {
      lookups.push(generation);
      return real(org, conn, generation);
    });
    app = moduleRef.createNestApplication();
    await app.init();

    await waitFor('the fenced event committed by F5', async () => ((await committed()) === '2' ? true : undefined), 180_000);
    const out = await waitFor('the fenced event validated', async () => validated.get(X.event_id), 60_000);
    expect(out.event_id).toBe(X.event_id);
    expect(lookups).toEqual(['1']); // judged under G1 history; the current G2 was never consulted
    // The unfenced pre-F4 record never reached F5: no structural refusal exists for it, and it was validated by no one here.
    expect(dlq).toEqual([]);
    expect(validated.has(U.event_id)).toBe(false);
  });
});
