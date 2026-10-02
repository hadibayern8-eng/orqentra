import 'reflect-metadata';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { INestApplication, Logger } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import Ajv from 'ajv';
import { Admin, Consumer, Kafka, Producer } from 'kafkajs';
import Redis from 'ioredis';
import { Pool, PoolClient } from 'pg';
import { AppModule } from '../app.module';
import { prepareValidateRuntime } from '../bootstrap';
import { ValidateStartupError } from '../config/validate-env';
import { CONNECTOR_CONTRACT_LOOKUP } from '../database/contract-database.module';
import { PgConnectorContractLookup } from '../contract/pg-connector-contract-lookup';
import { HealthController } from '../health/health.controller';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { ValidationService } from './validation.service';

/**
 * E3 / H1c-F5 — runtime event-type enforcement, MOUNTED, end to end at the validate CONSUMER boundary, judged against
 * the immutable declaration history of each record's own fencing generation.
 *
 * Runs only under scripts/test-validate-enforcement-harness.ps1, which starts a THROWAWAY PostgreSQL (the F2a fence
 * owner, Flyway V001 → V042, the literal orqentra_validate created out-of-band, the committed F5 grant script applied
 * unmodified, a two-tenant fixture at generation 1), a DISPOSABLE Kafka (per-run cluster id, auto topic creation OFF)
 * and a DISPOSABLE Redis. Without
 * that environment the suite is skipped; it refuses any target that is not unmistakably disposable, so it never
 * touches real development.
 *
 * The application is the PRODUCTION composition: prepareValidateRuntime(process.env) — the same function main.ts
 * runs — then AppModule.forRoot(runtime), whose consumer, ValidationService, PgConnectorContractLookup, producer and
 * Redis are all real. Offsets are observed through the broker's committed group offset: KafkaJS commits only after
 * eachMessage resolves, so "commit-eligible" is the committed offset moving and "not committed" is it standing still.
 *
 * The disposable OWNER connection is used ONLY to inject faults the runtime role cannot cause itself (a narrowed or
 * widened grant, a table lock, a canary policy, unusable declarations) and to move declarations through V042's own
 * triggers (a narrowing that opens a new generation, a widening in place). Every lookup runs as orqentra_validate.
 */

const env = {
  pgHost: process.env.VALIDATE_ENFORCEMENT_PG_HOST,
  pgPort: process.env.VALIDATE_ENFORCEMENT_PG_PORT,
  pgDatabase: process.env.VALIDATE_ENFORCEMENT_PG_DATABASE,
  pgPassword: process.env.VALIDATE_ENFORCEMENT_PG_PASSWORD,
  ownerPassword: process.env.VALIDATE_ENFORCEMENT_OWNER_PASSWORD,
  pgContainer: process.env.VALIDATE_ENFORCEMENT_PG_CONTAINER,
  brokers: process.env.VALIDATE_ENFORCEMENT_KAFKA_BROKERS,
  clusterId: process.env.VALIDATE_ENFORCEMENT_CLUSTER_ID,
  redisPort: process.env.VALIDATE_ENFORCEMENT_REDIS_PORT,
  runId: process.env.VALIDATE_ENFORCEMENT_RUN_ID,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const suite = configured ? describe : describe.skip;

const REAL_DEV_PORTS = ['5432', '5433', '9092', '29092', '6379'];
const REAL_DEV_CONTAINERS = ['orqentra-postgres', 'orqentra-kafka', 'orqentra-redis'];
const OWNER = 'orqentra_dev';
const ROLE = 'orqentra_validate';

// ── Fixture — seeded by the harness (owner), every declaration VALID; two are made unusable here ─────────────────
const ORG_A = 'e3a10000-0000-4000-8000-0000000000a1';
const ORG_B = 'e3b20000-0000-4000-8000-0000000000b2';
const A_ODOO = 'e3a1c000-0000-4000-8000-0000000000a1'; // G1 odoo: sale_order_created, invoice_paid (narrowed in F)
const A_EMPTY = 'e3a1c000-0000-4000-8000-0000000000a2'; // G1 valid; made '[]' in beforeAll → G2 unusable
const A_MALFORMED = 'e3a1c000-0000-4000-8000-0000000000a3'; // G1 valid; made malformed in beforeAll → G2 unusable
const B_ODOO = 'e3b2c000-0000-4000-8000-0000000000b1'; // org B
const MISSING = 'e3f9c000-0000-4000-8000-0000000000ff'; // exists nowhere

// Canaries: none of these may reach a DLQ record, a log line or a thrown error's text.
const CANARY = {
  eventType: 'CANARY_EVENT_TYPE_e3',
  payload: 'CANARY_PAYLOAD_e3',
  sourceRaw: 'CANARY_SOURCE_RAW_e3',
  credentialRef: 'CANARY_CREDENTIAL_REF_e3', // seeded by the harness in credential_ref
  configuration: 'CANARY_CONFIGURATION_e3', // seeded by the harness in configuration
  declaration: 'CANARY_DECLARATION_e3', // planted in a malformed stored declaration
  pgError: 'CANARY_PG_ERROR_e3', // raised by a canary RLS policy function
  // H1c-F5: an unknown fencing generation above 2^53 — it must never be echoed anywhere.
  fenceGeneration: '9007199254740993',
};

const VALIDATED = 'orqentra.pipeline.validated';
const DLQ = 'orqentra.dlq.pipeline';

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

suite('E3 mounted event-type enforcement — real PostgreSQL + Kafka + Redis (disposable)', () => {
  jest.setTimeout(900_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  const rawTopic = `orqentra.raw.events.enftest${run}`;
  const groupId = `orqentra-validate-enftest-${run}`;

  const runtimeEnv = (overrides: Record<string, string | undefined> = {}): NodeJS.ProcessEnv => ({
    POSTGRES_HOST: env.pgHost,
    POSTGRES_PORT: env.pgPort,
    POSTGRES_DB: env.pgDatabase,
    POSTGRES_USER: ROLE,
    POSTGRES_PASSWORD: env.pgPassword,
    ...overrides,
  });

  let owner: Pool;
  let kafka: Kafka;
  let admin: Admin;
  let rawProducer: Producer;
  let redisProbe: Redis;
  let app: INestApplication;
  const observers: Consumer[] = [];

  // What the system did — observed, never assumed.
  const timeline: string[] = [];
  const logs: string[] = [];
  const thrown: unknown[] = [];
  const validated = new Map<string, Record<string, unknown>>();
  const validatedHeaders = new Map<string, string[]>();
  const lookups: Array<{ org: string; conn: string; generation: string }> = [];
  // A one-shot gate the lookup recorder waits on: lets a record be CONSUMED, then its lookup held while the owner
  // moves the declaration, then released — the already-accepted race, deterministically.
  let gate: { armed: boolean; reached: () => void; release: Promise<void> } | null = null;
  const dlq = new Map<string, Record<string, unknown>>();
  const allDlq: Array<Record<string, unknown>> = [];

  const conformsToContract = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(
    JSON.parse(readFileSync(join(__dirname, '..', '..', '..', '..', 'contracts', 'pipeline-dlq-record.schema.json'), 'utf8')),
  );

  const ownerSql = (text: string, values?: unknown[]) => owner.query(text, values);

  const committedOffset = async (): Promise<number> => {
    let lastError: unknown;
    for (let i = 0; i < 60; i++) {
      try {
        const [t] = await admin.fetchOffsets({ groupId, topics: [rawTopic] });
        return Number(t.partitions.find((p) => p.partition === 0)?.offset ?? '-1');
      } catch (e) {
        lastError = e;
        await sleep(500);
      }
    }
    throw lastError;
  };

  const rawEvent = (over: Record<string, unknown> = {}) => ({
    event_id: randomUUID(),
    source_idempotency_key: `enf-${randomUUID()}`,
    processing_time: new Date().toISOString(),
    arrival_lag_sec: 1,
    organization_id: ORG_A,
    connector_id: A_ODOO,
    event_time: new Date().toISOString(),
    source_category: 'erp',
    source_system: 'odoo',
    source_raw: CANARY.sourceRaw,
    payload: { _source_event_type: 'sale_order_created', note: CANARY.payload },
    ...over,
  });
  type RawEvent = ReturnType<typeof rawEvent>;

  /** The raw-hop fence F4 ingest stamps. `null` omits the header (a pre-F4 record); an array repeats it. */
  type Fence = string | string[] | null;
  const produce = async (ev: RawEvent, fence: Fence = '1') => {
    const headers: Record<string, string | string[]> = {
      schema_version: '1',
      organization_id: String(ev.organization_id),
      request_id: randomUUID(),
      service_name: 'orqentra-ingest',
      produced_at: new Date().toISOString(),
    };
    if (fence !== null) headers.event_type_fence_generation = fence;
    const [meta] = await rawProducer.send({
      topic: rawTopic,
      messages: [{ key: `${ev.organization_id}:${ev.connector_id}`, value: JSON.stringify(ev), headers }],
    });
    return meta.baseOffset!;
  };

  /** Produce ONE record and wait until the group commits past it; returns what the service did for it. */
  const deliver = async (ev: RawEvent, expect: 'validated' | 'dlq', fence: Fence = '1') => {
    const before = await committedOffset();
    timeline.length = 0;
    await produce(ev, fence);
    await waitFor('the record committed', async () => ((await committedOffset()) === before + 1 ? true : undefined), 180_000);
    const map = expect === 'validated' ? validated : dlq;
    const out = await waitFor(`the ${expect} output`, async () => map.get(ev.event_id), 60_000);
    return { out, timeline: [...timeline] };
  };

  /** Produce ONE structurally broken record; wait for its commit; return its DLQ record, found by source offset. */
  const deliverStructural = async (ev: RawEvent, fence: Fence) => {
    const before = await committedOffset();
    timeline.length = 0;
    const offset = await produce(ev, fence);
    await waitFor('the record committed', async () => ((await committedOffset()) === before + 1 ? true : undefined), 180_000);
    const out = await waitFor('its DLQ record', async () => allDlq.find((d) => d.source_topic === rawTopic && d.source_offset === offset), 60_000);
    return { out, timeline: [...timeline] };
  };

  /** Produce ONE record whose processing must FAIL TRANSIENTLY; asserts nothing moved, then returns the baseline. */
  const deliverDuringFault = async (ev: RawEvent, holdMs: number) => {
    const before = await committedOffset();
    timeline.length = 0;
    await produce(ev);
    await waitFor('a failed attempt', async () => (timeline.some((t) => t.startsWith('lookup:failed') || t.startsWith('publish-failed')) ? true : undefined), 120_000);
    await sleep(holdMs);
    expect(await committedOffset()).toBe(before);
    expect(validated.has(ev.event_id)).toBe(false);
    expect(dlq.has(ev.event_id)).toBe(false);
    expect(await redisProbe.exists(`dedup:${ev.source_idempotency_key}`)).toBe(0);
    expect(timeline.filter((t) => t.startsWith('mark:'))).toEqual([]);
    return before;
  };

  const awaitRecovery = async (ev: RawEvent, before: number, expect: 'validated' | 'dlq') => {
    await waitFor('the redelivered record committed after recovery', async () => ((await committedOffset()) === before + 1 ? true : undefined), 300_000);
    const map = expect === 'validated' ? validated : dlq;
    return waitFor(`the ${expect} output after recovery`, async () => map.get(ev.event_id), 60_000);
  };

  const startObserver = async (topics: string[], suffix: string) => {
    const c = kafka.consumer({ groupId: `${groupId}-observer-${suffix}` });
    await c.connect();
    await c.subscribe({ topics, fromBeginning: true });
    await c.run({
      eachMessage: async ({ topic, message }) => {
        const value = JSON.parse(message.value!.toString()) as Record<string, unknown>;
        if (topic === VALIDATED) validatedHeaders.set(String(value.event_id), Object.keys(message.headers ?? {}).sort());
        if (topic === VALIDATED) validated.set(String(value.event_id), value);
        if (topic === DLQ) {
          allDlq.push(value);
          if (typeof value.source_event_id === 'string') dlq.set(value.source_event_id, value);
        }
      },
    });
    observers.push(c);
  };

  beforeAll(async () => {
    // ── Disposable-target fence ────────────────────────────────────────────────────────────────────────────────
    const ports = [env.pgPort!, env.redisPort!, ...env.brokers!.split(',').map((b) => b.split(':').pop()!)];
    if (ports.some((p) => REAL_DEV_PORTS.includes(p)) || REAL_DEV_CONTAINERS.includes(env.pgContainer!)
        || !env.pgDatabase!.endsWith('_test') || env.pgHost !== '127.0.0.1' || run.length < 8) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }
    owner = new Pool({ host: env.pgHost, port: Number(env.pgPort), database: env.pgDatabase, user: OWNER, password: env.ownerPassword, max: 2 });
    owner.on('error', () => undefined);

    kafka = new Kafka({ clientId: `enftest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) {
      throw new Error("Refusing to run: the broker is not the harness's disposable cluster.");
    }
    await admin.createTopics({
      waitForLeaders: true,
      topics: [rawTopic, VALIDATED, DLQ].map((topic) => ({ topic, numPartitions: 1 })),
    });
    rawProducer = kafka.producer();
    await rawProducer.connect();
    redisProbe = new Redis({ host: '127.0.0.1', port: Number(env.redisPort), maxRetriesPerRequest: 1 });

    // Two stored declarations made UNUSABLE on purpose, at test time (the harness seeds only valid fixtures).
    await ownerSql('UPDATE connectors SET event_type_definitions = $1::jsonb WHERE id = $2', ['[]', A_EMPTY]);
    await ownerSql('UPDATE connectors SET event_type_definitions = $1::jsonb WHERE id = $2', [
      JSON.stringify([{ event_type: 'sale_order_created', note: CANARY.declaration }, { event_type: '' }]),
      A_MALFORMED,
    ]);

    // Every log line the service writes, through Nest's Logger (ValidationService, consumer, producer).
    for (const m of ['log', 'warn', 'error', 'debug', 'verbose'] as const) {
      jest.spyOn(Logger.prototype, m).mockImplementation((...args: unknown[]) => {
        logs.push(args.map((a) => (typeof a === 'string' ? a : JSON.stringify(a))).join(' '));
      });
    }
  });

  afterAll(async () => {
    await app?.close();
    for (const c of observers) await c.disconnect().catch(() => undefined);
    await rawProducer?.disconnect();
    redisProbe?.disconnect();
    await admin?.disconnect();
    await owner?.end();
    jest.restoreAllMocks();
  });

  // ── A. Startup: the production prepareValidateRuntime against the real role ──────────────────────────────────
  describe('A. startup fails closed unless configuration AND the F5 posture hold', () => {
    const refusal = async (e: NodeJS.ProcessEnv) =>
      prepareValidateRuntime(e).then(
        async (r) => {
          await r.pool.end();
          return undefined;
        },
        (err: unknown) => err as Error,
      );

    it('A1. no database configuration → refused, naming the variables', async () => {
      const error = await refusal({});
      expect(error).toBeInstanceOf(ValidateStartupError);
      expect(error!.message).toContain('POSTGRES_HOST, POSTGRES_PORT, POSTGRES_DB, POSTGRES_USER, POSTGRES_PASSWORD');
    });

    it('A2. the OWNER as POSTGRES_USER (with its real password) → refused before connecting', async () => {
      const error = await refusal(runtimeEnv({ POSTGRES_USER: OWNER, POSTGRES_PASSWORD: env.ownerPassword }));
      expect(error!.message).toContain('POSTGRES_USER must be orqentra_validate');
      expect(error!.message).not.toContain(env.ownerPassword!);
    });

    it('A3. the right user with a WRONG password → refused with a fixed message (real SCRAM login)', async () => {
      const error = await refusal(runtimeEnv({ POSTGRES_PASSWORD: `wrong-${CANARY.pgError}` }));
      expect(error!.message).toBe('orqentra-validate could not verify its database posture (connection or query failed).');
      expect(String(error!.stack)).not.toContain(CANARY.pgError);
    });

    it.each([
      ['a forbidden column grant (credential_ref)', `GRANT SELECT (credential_ref) ON connectors TO ${ROLE}`, `REVOKE SELECT (credential_ref) ON connectors FROM ${ROLE}`, 'SELECT on exactly the three approved connectors columns'],
      ['the OLD E1 grant (current declaration readable)', `GRANT SELECT (event_type_definitions) ON connectors TO ${ROLE}`, `REVOKE SELECT (event_type_definitions) ON connectors FROM ${ROLE}`, 'SELECT on exactly the three approved connectors columns'],
      ['the current generation readable', `GRANT SELECT (event_type_fence_generation) ON connectors TO ${ROLE}`, `REVOKE SELECT (event_type_fence_generation) ON connectors FROM ${ROLE}`, 'SELECT on exactly the three approved connectors columns'],
      ['table-level SELECT', `GRANT SELECT ON connectors TO ${ROLE}`, `REVOKE SELECT ON connectors FROM ${ROLE}; GRANT SELECT (id, organization_id, source_system) ON connectors TO ${ROLE}`, 'no table-level privilege on connectors'],
      ['a narrowed history grant (declaration revoked)', `REVOKE SELECT (event_type_definitions) ON connector_event_type_declaration_generations FROM ${ROLE}`, `GRANT SELECT (event_type_definitions) ON connector_event_type_declaration_generations TO ${ROLE}`, 'SELECT on exactly the four approved declaration history columns'],
      ['the history hash readable', `GRANT SELECT (declaration_sha256) ON connector_event_type_declaration_generations TO ${ROLE}`, `REVOKE SELECT (declaration_sha256) ON connector_event_type_declaration_generations FROM ${ROLE}`, 'SELECT on exactly the four approved declaration history columns'],
      ['table-level SELECT on the history', `GRANT SELECT ON connector_event_type_declaration_generations TO ${ROLE}`, `REVOKE SELECT ON connector_event_type_declaration_generations FROM ${ROLE}; GRANT SELECT (organization_id, connector_id, fence_generation, event_type_definitions) ON connector_event_type_declaration_generations TO ${ROLE}`, 'no table-level privilege on the declaration history'],
      ['a history write grant', `GRANT INSERT ON connector_event_type_declaration_generations TO ${ROLE}`, `REVOKE INSERT ON connector_event_type_declaration_generations FROM ${ROLE}`, 'no table-level privilege on the declaration history'],
      ['RLS not forced on the history', 'ALTER TABLE connector_event_type_declaration_generations NO FORCE ROW LEVEL SECURITY', 'ALTER TABLE connector_event_type_declaration_generations FORCE ROW LEVEL SECURITY', 'declaration history RLS enabled and forced'],
      ['the history table missing (a V041 schema)', 'ALTER TABLE connector_event_type_declaration_generations RENAME TO enftest_history_hidden', 'ALTER TABLE enftest_history_hidden RENAME TO connector_event_type_declaration_generations', 'declaration history table present (V042)'],
      ['a column write grant', `GRANT UPDATE (source_system) ON connectors TO ${ROLE}`, `REVOKE UPDATE (source_system) ON connectors FROM ${ROLE}`, 'no column write on connectors'],
      ['another table readable', `GRANT SELECT ON users TO ${ROLE}`, `REVOKE SELECT ON users FROM ${ROLE}`, 'no privilege on any other relation'],
      ['BYPASSRLS', `ALTER ROLE ${ROLE} BYPASSRLS`, `ALTER ROLE ${ROLE} NOBYPASSRLS`, 'NOBYPASSRLS'],
      ['INHERIT', `ALTER ROLE ${ROLE} INHERIT`, `ALTER ROLE ${ROLE} NOINHERIT`, 'NOINHERIT'],
      ['a role membership', `GRANT pg_read_all_data TO ${ROLE}`, `REVOKE pg_read_all_data FROM ${ROLE}`, 'no role memberships'],
      ['CREATE on public', `GRANT CREATE ON SCHEMA public TO ${ROLE}`, `REVOKE CREATE ON SCHEMA public FROM ${ROLE}`, 'no CREATE on public'],
      ['RLS not forced on connectors', 'ALTER TABLE connectors NO FORCE ROW LEVEL SECURITY', 'ALTER TABLE connectors FORCE ROW LEVEL SECURITY', 'connectors RLS enabled and forced'],
    ])('A4. a drifted posture — %s — refuses startup, naming the property', async (_l, widen, restore, property) => {
      await ownerSql(widen);
      try {
        const error = await refusal(runtimeEnv());
        expect(error).toBeInstanceOf(ValidateStartupError);
        expect(error!.message).toContain('required posture not met');
        expect(error!.message).toContain(property);
      } finally {
        await ownerSql(restore);
      }
    });

    it('A5. the compliant F5 posture → a verified runtime', async () => {
      const runtime = await prepareValidateRuntime(runtimeEnv());
      expect(runtime.status).toEqual({ verified: true });
      await runtime.pool.end();
    });
  });

  // ── B. The mounted application ────────────────────────────────────────────────────────────────────────────────
  describe('B. the production AppModule, consuming real records', () => {
    beforeAll(async () => {
      Object.assign(process.env, runtimeEnv(), {
        KAFKA_BROKERS: env.brokers,
        KAFKA_CLIENT_ID: `orqentra-validate-enftest-${run}`,
        KAFKA_CONSUMER_GROUP: groupId,
        REDIS_HOST: '127.0.0.1',
        REDIS_PORT: env.redisPort,
        DEDUP_TTL_SEC: '3600',
      });
      delete process.env.KAFKA_VALIDATED_TOPIC; // the production defaults: the canonical topics
      delete process.env.KAFKA_DLQ_TOPIC;

      const runtime = await prepareValidateRuntime(process.env);
      const moduleRef = await Test.createTestingModule({ imports: [AppModule.forRoot(runtime)] }).compile();

      // Pass-through recorders: the REAL lookup, publish and mark run; only their order and outcome are noted.
      const lookup = moduleRef.get(CONNECTOR_CONTRACT_LOOKUP) as PgConnectorContractLookup;
      const realLookup = lookup.lookup.bind(lookup);
      jest.spyOn(lookup, 'lookup').mockImplementation(async (org: string, conn: string, generation: string) => {
        lookups.push({ org, conn, generation });
        if (gate?.armed) {
          const g = gate;
          g.armed = false;
          g.reached();
          await g.release;
        }
        try {
          const result = await realLookup(org, conn, generation);
          timeline.push(`lookup:${result.kind}`);
          return result;
        } catch (e) {
          timeline.push('lookup:failed');
          throw e;
        }
      });
      const producer = moduleRef.get(KafkaProducerService);
      const realPublish = producer.publish.bind(producer);
      jest.spyOn(producer, 'publish').mockImplementation(async (opts: KafkaPublishOptions) => {
        try {
          await realPublish(opts);
          timeline.push(`publish:${opts.topic}`);
        } catch (e) {
          timeline.push(`publish-failed:${opts.topic}`);
          throw e;
        }
      });
      const redis = moduleRef.get(RedisService);
      const realMark = redis.markProcessed.bind(redis);
      jest.spyOn(redis, 'markProcessed').mockImplementation(async (key: string, ttl: number) => {
        await realMark(key, ttl);
        timeline.push(`mark:${key}`);
      });
      const service = moduleRef.get(ValidationService);
      const realHandle = service.handleRecord.bind(service);
      jest.spyOn(service, 'handleRecord').mockImplementation(async (record) => {
        try {
          return await realHandle(record);
        } catch (e) {
          thrown.push(e);
          throw e;
        }
      });

      app = moduleRef.createNestApplication();
      await app.init();
      await startObserver([VALIDATED, DLQ], 'main');

      // WARM-UP: fromBeginning:false, so produce structurally-invalid records (DLQ'd, nothing marked) until the
      // group commits past one: only then is the consumer live and positioned.
      let base = 0;
      const deadline = Date.now() + 120_000;
      while (base <= 0) {
        await rawProducer.send({ topic: rawTopic, messages: [{ key: 'warmup', value: '{"warmup":true}' }] });
        const until = Date.now() + 5_000;
        while (Date.now() < until && base <= 0) {
          base = await committedOffset();
          if (base <= 0) await sleep(250);
        }
        if (Date.now() > deadline) throw new Error('the validate consumer never became live');
      }
      await sleep(3_000);
    });

    it('B0. the mounted lookup is the real PgConnectorContractLookup, and readiness reports the verified database', () => {
      expect(app.get(CONNECTOR_CONTRACT_LOOKUP)).toBeInstanceOf(PgConnectorContractLookup);
      const ready = app.get(HealthController).ready();
      expect(ready).toMatchObject({ ready: true, kafka_connected: true, redis_connected: true, contract_database_verified: true });
    });

    it('B1. a DECLARED event: lookup → validated publish → dedup mark → committed', async () => {
      const ev = rawEvent();
      const { out, timeline: t } = await deliver(ev, 'validated');
      expect(t).toEqual(['lookup:Found', `publish:${VALIDATED}`, `mark:dedup:${ev.source_idempotency_key}`]);
      expect(out.payload).toEqual(ev.payload);
      expect(dlq.has(ev.event_id)).toBe(false);
      expect(await redisProbe.exists(`dedup:${ev.source_idempotency_key}`)).toBe(1);
    });

    it('B2. an UNDECLARED event: lookup → canonical DLQ (event_type_contract) → mark → committed; never validated', async () => {
      const ev = rawEvent({ payload: { _source_event_type: CANARY.eventType, note: CANARY.payload } });
      const { out, timeline: t } = await deliver(ev, 'dlq');
      expect(t).toEqual(['lookup:Found', `publish:${DLQ}`, `mark:dedup:${ev.source_idempotency_key}`]);
      expect(conformsToContract(out)).toBe(true);
      expect(out).toMatchObject({
        refused_by: 'orqentra-validate',
        failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE',
        failure_detail_code: 'event_type_contract',
        organization_id: ORG_A,
        organization_verified: true,
        connector_id: A_ODOO,
        source_event_id: ev.event_id,
        source_topic: rawTopic,
      });
      expect(validated.has(ev.event_id)).toBe(false);
    });

    it.each<[string, unknown]>([
      ['a non-object payload', 'sale_order_created'],
      ['a missing carrier', { note: 'x' }],
      ['a non-string carrier', { _source_event_type: 42 }],
      ['an empty carrier', { _source_event_type: '' }],
      ['a whitespace-only literal (exact, never trimmed)', { _source_event_type: '   ' }],
      ['a case variant', { _source_event_type: 'SALE_ORDER_CREATED' }],
      ['a padded declared type', { _source_event_type: 'sale_order_created ' }],
    ])('B3. %s → DLQ event_type_contract', async (_l, payload) => {
      const ev = rawEvent({ payload });
      const { out } = await deliver(ev, 'dlq');
      expect(out).toMatchObject({ failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE', failure_detail_code: 'event_type_contract' });
    });

    it('B3b. NO source_raw FALLBACK: a declared type only in source_raw is refused', async () => {
      const ev = rawEvent({ source_raw: 'sale_order_created', payload: { note: 'x' } });
      expect((await deliver(ev, 'dlq')).out.failure_detail_code).toBe('event_type_contract');
    });

    it('B4. TENANT/RLS: a foreign connector and a missing one are the SAME connector_contract refusal', async () => {
      const foreign = await deliver(rawEvent({ connector_id: B_ODOO }), 'dlq');
      const missing = await deliver(rawEvent({ connector_id: MISSING }), 'dlq');
      expect(foreign.timeline[0]).toBe('lookup:NotFound');
      expect(missing.timeline[0]).toBe('lookup:NotFound');
      const strip = (v: Record<string, unknown>) => {
        const { dlq_event_id: _a, refused_at: _b, source_event_id: _c, source_idempotency_key: _d, source_offset: _e,
                source_key: _f, source_request_id: _g, connector_id: _h, ...rest } = v;
        return rest;
      };
      expect(strip(foreign.out)).toEqual(strip(missing.out));
      expect(foreign.out).toMatchObject({ failure_detail_code: 'connector_contract', organization_id: ORG_A });
    });

    it('B4b. the org-B connector, under org B, IS found — the refusal above is tenancy, not data', async () => {
      const ev = rawEvent({ organization_id: ORG_B, connector_id: B_ODOO });
      const { timeline: t } = await deliver(ev, 'validated');
      expect(t[0]).toBe('lookup:Found');
    });

    it.each([
      ['an EMPTY generation declaration', A_EMPTY],
      ['a MALFORMED generation declaration', A_MALFORMED],
    ])('B5. %s (G2) → DLQ connector_contract (never "accept all")', async (_l, connector) => {
      const { out, timeline: t } = await deliver(rawEvent({ connector_id: connector }), 'dlq', '2');
      expect(t[0]).toBe('lookup:Unusable');
      expect(out.failure_detail_code).toBe('connector_contract');
    });

    it.each([
      ['an EMPTY', A_EMPTY],
      ['a MALFORMED', A_MALFORMED],
    ])('B5b. %s CURRENT declaration does not touch an event of the earlier, usable G1 — it validates under G1', async (_l, connector) => {
      const { timeline: t } = await deliver(rawEvent({ connector_id: connector }), 'validated', '1');
      expect(t[0]).toBe('lookup:Found');
    });

    it('B6. a source-system mismatch → DLQ body.source_system', async () => {
      const { out } = await deliver(rawEvent({ source_system: 'dynamics365_business_central' }), 'dlq');
      expect(out.failure_detail_code).toBe('body.source_system');
    });

    it('B7. PERMISSION fault (grant narrowed) → throw; no publish, no DLQ, no mark, NOT committed; recovers', async () => {
      const ev = rawEvent();
      await ownerSql(`REVOKE SELECT (event_type_definitions) ON connector_event_type_declaration_generations FROM ${ROLE}`);
      let before: number;
      try {
        before = await deliverDuringFault(ev, 8_000);
        expect(logs.join('\n')).toContain('"lookup_failure":"statement"');
      } finally {
        await ownerSql(`GRANT SELECT (event_type_definitions) ON connector_event_type_declaration_generations TO ${ROLE}`);
      }
      await awaitRecovery(ev, before!, 'validated');
    });

    it('B8. STATEMENT TIMEOUT (table locked past the 3 s statement_timeout) → throw; nothing moves; recovers', async () => {
      const ev = rawEvent();
      const locker: PoolClient = await owner.connect();
      let before: number;
      try {
        await locker.query('BEGIN');
        await locker.query('LOCK TABLE connector_event_type_declaration_generations IN ACCESS EXCLUSIVE MODE');
        before = await deliverDuringFault(ev, 8_000);
      } finally {
        await locker.query('COMMIT').catch(() => undefined);
        locker.release();
      }
      await awaitRecovery(ev, before!, 'validated');
    });

    it('B9. SERVER ERROR TEXT (a canary-raising policy) → throw; the text reaches no log or error; recovers', async () => {
      const ev = rawEvent();
      await ownerSql(`CREATE OR REPLACE FUNCTION enftest_canary() RETURNS boolean LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION '${CANARY.pgError}'; END $$`);
      await ownerSql(`CREATE POLICY enftest_canary ON connectors AS RESTRICTIVE FOR SELECT TO ${ROLE} USING (enftest_canary())`);
      let before: number;
      try {
        before = await deliverDuringFault(ev, 5_000);
      } finally {
        await ownerSql('DROP POLICY enftest_canary ON connectors');
        await ownerSql('DROP FUNCTION enftest_canary()');
      }
      await awaitRecovery(ev, before!, 'validated');
    });

    it('B10. DATABASE UNAVAILABLE (PostgreSQL stopped) → throw; nothing moves; recovers after restart', async () => {
      const ev = rawEvent();
      execFileSync('docker', ['stop', env.pgContainer!], { stdio: 'ignore' });
      let before: number;
      try {
        before = await deliverDuringFault(ev, 8_000);
        expect(logs.join('\n')).toMatch(/"lookup_failure":"(connect|begin|statement)"/);
      } finally {
        execFileSync('docker', ['start', env.pgContainer!], { stdio: 'ignore' });
      }
      await waitFor('PostgreSQL back', async () => (await owner.query('SELECT 1').then(() => true, () => undefined)), 120_000);
      await awaitRecovery(ev, before!, 'validated');
    });

    it('B11. DLQ PUBLISH FAILURE on a declaration refusal → throw; NO mark; NOT committed; recovers once the DLQ exists', async () => {
      const ev = rawEvent({ payload: { _source_event_type: 'purchase_order_created' } });
      await admin.deleteTopics({ topics: [DLQ] });
      await waitFor('DLQ topic gone', async () => (!(await admin.listTopics()).includes(DLQ) ? true : undefined), 60_000);
      let before: number;
      try {
        before = await deliverDuringFault(ev, 8_000);
        expect(timeline).toContain(`publish-failed:${DLQ}`);
        expect(timeline.some((t) => t === 'lookup:Found')).toBe(true);
      } finally {
        await admin.createTopics({ waitForLeaders: true, topics: [{ topic: DLQ, numPartitions: 1 }] });
      }
      await startObserver([DLQ], 'after-recreate');
      const out = await awaitRecovery(ev, before!, 'dlq');
      expect(out.failure_detail_code).toBe('event_type_contract');
      expect(await redisProbe.exists(`dedup:${ev.source_idempotency_key}`)).toBe(1);
    });

    // ── F. H1c-F5: the generation decides WHICH declaration ─────────────────────────────────────────────────────
    const entry = (eventType: string) => ({ event_type: eventType, default_category: 'commercial', default_subcategory: 'sales', default_severity: 'info' });
    const generationOf = async (conn: string) =>
      (await ownerSql('SELECT event_type_fence_generation::text AS g FROM connectors WHERE id = $1', [conn])).rows[0].g as string;

    it('F1. CURRENT generation: connector G1, history G1 current, event G1, declared → validated', async () => {
      expect(await generationOf(A_ODOO)).toBe('1');
      lookups.length = 0;
      const { timeline: t } = await deliver(rawEvent({ payload: { _source_event_type: 'invoice_paid' } }), 'validated', '1');
      expect(t[0]).toBe('lookup:Found');
      expect(lookups).toEqual([{ org: ORG_A, conn: A_ODOO, generation: '1' }]);
    });

    it('F2. THE ALREADY-ACCEPTED RACE: X consumed under G1, the declaration narrows to G2 before its lookup, X validates under G1', async () => {
      const X = rawEvent({ payload: { _source_event_type: 'invoice_paid' } });
      let reached!: () => void;
      let release!: () => void;
      const atLookup = new Promise<void>((r) => (reached = r));
      gate = { armed: true, reached, release: new Promise<void>((r) => (release = r)) };
      lookups.length = 0;
      const before = await committedOffset();
      timeline.length = 0;
      await produce(X, '1'); // A-C: ingest accepted X under G1; the raw record carries G1
      await atLookup; // F: validate has consumed X and is about to look it up
      try {
        // D-E: the declaration NARROWS (invoice_paid removed, sale_order_cancelled added) → V042 opens G2, G1 superseded.
        await ownerSql('UPDATE connectors SET event_type_definitions = $1::jsonb WHERE id = $2', [
          JSON.stringify([entry('sale_order_created'), entry('sale_order_cancelled')]), A_ODOO,
        ]);
        expect(await generationOf(A_ODOO)).toBe('2');
        const { rows } = await ownerSql(
          'SELECT fence_generation::text AS g, superseded_at IS NOT NULL AS superseded FROM connector_event_type_declaration_generations WHERE connector_id = $1 ORDER BY fence_generation',
          [A_ODOO],
        );
        expect(rows).toEqual([{ g: '1', superseded: true }, { g: '2', superseded: false }]);
      } finally {
        release(); // G-H: the lookup now runs, AFTER the narrowing
        gate = null;
      }
      await waitFor('X committed', async () => ((await committedOffset()) === before + 1 ? true : undefined), 180_000);
      const out = await waitFor('X validated', async () => validated.get(X.event_id), 60_000);
      expect(out.event_id).toBe(X.event_id);
      expect(dlq.has(X.event_id)).toBe(false);
      expect(timeline).toEqual(['lookup:Found', `publish:${VALIDATED}`, `mark:dedup:${X.source_idempotency_key}`]);
      // ONE lookup, for the event's own generation — the current declaration (G2) was never consulted.
      expect(lookups).toEqual([{ org: ORG_A, conn: A_ODOO, generation: '1' }]);
    });

    it('F3. SUPERSEDED generation, permanently: a later G1 event of a type G2 removed still validates under G1', async () => {
      expect(await generationOf(A_ODOO)).toBe('2');
      const { timeline: t } = await deliver(rawEvent({ payload: { _source_event_type: 'invoice_paid' } }), 'validated', '1');
      expect(t[0]).toBe('lookup:Found');
    });

    it('F4. WRONG TYPE IN THE OLD GENERATION: G2 declares sale_order_cancelled, G1 never did → a G1 event of it is refused', async () => {
      const { out, timeline: t } = await deliver(rawEvent({ payload: { _source_event_type: 'sale_order_cancelled' } }), 'dlq', '1');
      expect(t[0]).toBe('lookup:Found');
      expect(out).toMatchObject({ failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE', failure_detail_code: 'event_type_contract' });
    });

    it('F5. the CURRENT generation judges its own events: G2 sale_order_cancelled → validated; G2 invoice_paid → refused', async () => {
      expect((await deliver(rawEvent({ payload: { _source_event_type: 'sale_order_cancelled' } }), 'validated', '2')).timeline[0]).toBe('lookup:Found');
      const { out } = await deliver(rawEvent({ payload: { _source_event_type: 'invoice_paid' } }), 'dlq', '2');
      expect(out.failure_detail_code).toBe('event_type_contract');
    });

    it('F6. WIDENING the current generation in place: same generation, an event of the added type validates under G2', async () => {
      await ownerSql('UPDATE connectors SET event_type_definitions = $1::jsonb WHERE id = $2', [
        JSON.stringify([entry('sale_order_created'), entry('sale_order_cancelled'), entry('purchase_order_created')]), A_ODOO,
      ]);
      expect(await generationOf(A_ODOO)).toBe('2');
      expect((await deliver(rawEvent({ payload: { _source_event_type: 'purchase_order_created' } }), 'validated', '2')).timeline[0]).toBe('lookup:Found');
      // ... and an event accepted under G2 BEFORE the widening is unaffected (widening removes nothing).
      expect((await deliver(rawEvent({ payload: { _source_event_type: 'sale_order_created' } }), 'validated', '2')).timeline[0]).toBe('lookup:Found');
    });

    it('F7. UNKNOWN generation (syntactically valid, no history row) → DLQ connector_contract / fence_generation_unknown; number never echoed', async () => {
      const ev = rawEvent();
      const { out, timeline: t } = await deliver(ev, 'dlq', CANARY.fenceGeneration);
      expect(t).toEqual(['lookup:GenerationUnknown', `publish:${DLQ}`, `mark:dedup:${ev.source_idempotency_key}`]);
      expect(conformsToContract(out)).toBe(true);
      expect(out).toMatchObject({
        failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE', failure_detail_code: 'connector_contract',
        organization_id: ORG_A, organization_verified: true, connector_id: A_ODOO,
      });
      expect(logs.join('\n')).toContain('"refusal_cause":"fence_generation_unknown"');
    });

    it('F8. a foreign connector at a generation it HAS is the same NotFound as a missing connector (no generation oracle)', async () => {
      const foreign = await deliver(rawEvent({ connector_id: B_ODOO }), 'dlq', '1');
      expect(foreign.timeline[0]).toBe('lookup:NotFound');
      expect(foreign.out.failure_detail_code).toBe('connector_contract');
    });

    it.each<[string, Fence, string]>([
      ['an UNFENCED (pre-F4) record', null, 'ENVELOPE_HEADER_MISSING'],
      ['a fence with a leading zero', '01', 'ENVELOPE_HEADER_MALFORMED'],
      ['a fence of zero', '0', 'ENVELOPE_HEADER_MALFORMED'],
      ['a fence above BIGINT', '9223372036854775808', 'ENVELOPE_HEADER_MALFORMED'],
      ['a REPEATED fence (two headers on the wire)', ['1', '1'], 'ENVELOPE_HEADER_MALFORMED'],
    ])('F9. %s → a structural DLQ refusal before dedup and lookup; committed', async (_l, fence, reason) => {
      lookups.length = 0;
      const { out, timeline: t } = await deliverStructural(rawEvent(), fence);
      expect(out).toMatchObject({ failure_reason: reason, failure_detail_code: 'event_type_fence_generation', organization_verified: false });
      expect(conformsToContract(out)).toBe(true);
      expect(t).toEqual([`publish:${DLQ}`]); // no lookup, no validated publish, no dedup mark
      expect(lookups).toEqual([]);
    });

    it('F10. the validated hop carries NO fence: exactly the five pipeline headers + event_id', () => {
      expect(validatedHeaders.size).toBeGreaterThan(5);
      for (const names of validatedHeaders.values()) {
        expect(names).toEqual(['event_id', 'organization_id', 'produced_at', 'request_id', 'schema_version', 'service_name']);
      }
      for (const v of validated.values()) expect(JSON.stringify(v)).not.toContain('fence');
    });

    it('B12. PRIVACY: no canary in any DLQ record, any log line, or any thrown error', () => {
      expect(allDlq.length).toBeGreaterThan(10);
      expect(thrown.length).toBeGreaterThan(0);
      const surfaces = {
        dlq: JSON.stringify(allDlq),
        logs: logs.join('\n'),
        errors: thrown
          .map((e) => {
            let json = '';
            try {
              json = JSON.stringify(e);
            } catch {
              json = '[unserializable]';
            }
            return `${String(e)} ${(e as Error)?.stack ?? ''} ${json}`;
          })
          .join('\n'),
      };
      for (const [surface, text] of Object.entries(surfaces)) {
        for (const [name, canary] of Object.entries(CANARY)) {
          expect({ surface, name, leaked: text.includes(canary) }).toEqual({ surface, name, leaked: false });
        }
        expect({ surface, leaked: /vault:\/\/|password|permission denied|canceling statement/i.test(text) }).toEqual({ surface, leaked: false });
      }
      for (const record of allDlq) expect(conformsToContract(record)).toBe(true);
    });
  });
});
