import 'reflect-metadata';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { Logger } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import Redis from 'ioredis';
import { Admin, Consumer, IHeaders, Kafka, Producer } from 'kafkajs';
import { Pool } from 'pg';
import { AppModule } from '../app.module';
import { prepareResolveRuntime } from '../bootstrap';
import { ResolveStartupError } from '../config/resolve-env';
import { decodeEntityCacheValue, entityCacheKey } from '../entity-registry/entity-cache';
import { proposalEvidenceFingerprint, subjectEvidenceDigest } from '../entity-registry/evidence-digest';
import type { EntityType } from '../entity-registry/entity-vocabulary';
import { entityNameKey } from '../entity-registry/name-key';
import type { EntitySubject } from '../entity-registry/subject-carrier';
import { HealthController } from '../health/health.controller';
import type { ResolveRuntime } from './entity-mount.module';

/**
 * S13-4 — THE MOUNTED RESOLVER, END TO END, against REAL disposable Kafka (KRaft, auto-create OFF), Redis and
 * PostgreSQL 16 at V045 (S12-G3: the per-organization graph route), through the PRODUCTION startup path: prepareResolveRuntime(env) →
 * AppModule.forRoot(runtime) → KafkaConsumerService → ResolutionService → (persistent) PgEntityRegistry as the literal
 * orqentra_resolve login. Every assertion is read back from the broker (resolved topic, committed offsets), Redis and
 * PostgreSQL (through the disposable OWNER, used only to seed and inspect).
 *
 * Runs only under scripts/test-resolve-mount-harness.ps1; otherwise skipped. Real development is never contacted.
 */

const env = {
  brokers: process.env.RESOLVE_MOUNT_KAFKA_BROKERS,
  clusterId: process.env.RESOLVE_MOUNT_CLUSTER_ID,
  redisPort: process.env.RESOLVE_MOUNT_REDIS_PORT,
  redisContainer: process.env.RESOLVE_MOUNT_REDIS_CONTAINER,
  pgContainer: process.env.RESOLVE_MOUNT_PG_CONTAINER,
  pgPort: process.env.RESOLVE_MOUNT_PG_PORT,
  database: process.env.RESOLVE_MOUNT_PG_DATABASE,
  v043Database: process.env.RESOLVE_MOUNT_PG_V043_DATABASE,
  password: process.env.RESOLVE_MOUNT_PG_PASSWORD,
  ownerPassword: process.env.RESOLVE_MOUNT_PG_OWNER_PASSWORD,
  runId: process.env.RESOLVE_MOUNT_RUN_ID,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const suite = configured ? describe : describe.skip;

const REAL_DEV_PORTS = ['9092', '29092', '6379', '5432', '5433'];
const ORG_A = '5e140000-0000-4000-8000-0000000000a1';
const ORG_B = '5e140000-0000-4000-8000-0000000000b2';
const A1 = '5e14c000-0000-4000-8000-0000000000a1';
const A2 = '5e14c000-0000-4000-8000-0000000000a2';
const B1 = '5e14c000-0000-4000-8000-0000000000b1';
const USER_A = '5e14f000-0000-4000-8000-0000000000a1';
const STALE = 'v1:' + '0'.repeat(64);
const ent = (n: number) => `ent_5e14e000-0000-4000-8000-${n.toString(16).padStart(12, '0')}`;
const aliasId = (n: number) => `5e14a000-0000-4000-8000-${n.toString(16).padStart(12, '0')}`;
const proposalId = (n: number) => `5e14b000-0000-4000-8000-${n.toString(16).padStart(12, '0')}`;
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

async function waitFor<T>(what: string, probe: () => Promise<T | undefined>, timeoutMs = 120_000): Promise<T> {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    const v = await probe().catch(() => undefined);
    if (v !== undefined) return v;
    if (Date.now() > deadline) throw new Error(`timed out waiting for: ${what}`);
    await sleep(250);
  }
}

interface SubjectInput {
  org?: string;
  connector?: string;
  model?: string;
  id?: string;
  type?: EntityType;
  name?: string;
}

const subjectOf = (s: SubjectInput): EntitySubject => ({
  organizationId: s.org ?? ORG_A,
  connectorId: s.connector ?? A1,
  sourceSystem: 'odoo',
  sourceModel: s.model ?? 'res.partner',
  sourceId: s.id ?? '7',
  entityType: s.type ?? 'party',
  subjectName: s.name ?? 'Acme Trading',
});
const digestOf = (s: EntitySubject) =>
  subjectEvidenceDigest({
    organizationId: s.organizationId, connectorId: s.connectorId, sourceModel: s.sourceModel, sourceId: s.sourceId,
    registryEntityType: s.entityType, nameKey: entityNameKey(s.subjectName),
  });

suite('S13-4 mounted resolver — real Kafka, Redis and PostgreSQL (disposable)', () => {
  jest.setTimeout(900_000);

  const run = (env.runId ?? '').replace(/[^a-z0-9]/gi, '').toLowerCase();
  let kafka: Kafka;
  let admin: Admin;
  let producer: Producer;
  let redis: Redis;
  let owner: Pool;
  const logLines: string[] = [];
  const resolved = new Map<string, Array<Record<string, unknown>>>(); // topic → messages
  const observers = new Map<string, Consumer>(); // topic → its one observer

  const q = async (sql: string, params: unknown[] = []) => (await owner.query(sql, params)).rows;
  const counts = async (org = ORG_A) =>
    (await q(`SELECT (SELECT count(*) FROM entity_canonical WHERE organization_id = $1)::int AS canonicals,
                     (SELECT count(*) FROM entity_aliases WHERE organization_id = $1)::int AS aliases,
                     (SELECT count(*) FROM entity_merge_proposals WHERE organization_id = $1)::int AS proposals`, [org]))[0];

  const envelope = (org: string): IHeaders => ({
    schema_version: '1', organization_id: org, request_id: randomUUID(), service_name: 'orqentra-validate',
    produced_at: new Date().toISOString(),
  });
  const validated = (eventId: string, org: string, connector: string, sourceSystem: string, payload: Record<string, unknown>) => ({
    event_id: eventId, source_idempotency_key: `k-${eventId}`, processing_time: new Date().toISOString(), arrival_lag_sec: 1,
    is_late_arrival: false, validation_time: new Date().toISOString(), organization_id: org, connector_id: connector,
    event_time: new Date().toISOString(), source_category: 'erp', source_system: sourceSystem,
    source_raw: `Display: ${eventId}`, payload,
  });
  const carriers = (s: EntitySubject) => ({
    _source_event_type: 'customer_upserted', _source_record_model: s.sourceModel, _source_record_id: s.sourceId,
    _source_entity_type: s.entityType, _source_entity_name: s.subjectName,
  });

  async function produce(topic: string, body: Record<string, unknown>): Promise<void> {
    await producer.send({
      topic,
      messages: [{ key: `${body.organization_id}:${body.connector_id}`, value: JSON.stringify(body), headers: envelope(body.organization_id as string) }],
    });
  }

  async function observe(topic: string): Promise<Consumer> {
    await observers.get(topic)?.disconnect().catch(() => undefined);
    resolved.set(topic, []);
    const c = kafka.consumer({ groupId: `obs-${run}-${randomUUID()}` });
    await c.connect();
    await c.subscribe({ topics: [topic], fromBeginning: true });
    await c.run({ eachMessage: async ({ message }) => void resolved.get(topic)!.push(JSON.parse(message.value!.toString())) });
    observers.set(topic, c);
    return c;
  }
  const outputs = (topic: string, eventId: string) => (resolved.get(topic) ?? []).filter((m) => m.event_id === eventId);
  const awaitOutput = (topic: string, eventId: string, timeoutMs = 120_000) =>
    waitFor(`resolved ${eventId}`, async () => outputs(topic, eventId)[0], timeoutMs);
  const entityOf = (m: Record<string, unknown>) => (m.entities as Array<Record<string, unknown>>)[0];

  const committed = async (group: string, topic: string): Promise<number> => {
    const [t] = await admin.fetchOffsets({ groupId: group, topics: [topic] });
    return Number(t.partitions.find((p) => p.partition === 0)?.offset ?? '-1');
  };
  const highWater = async (topic: string) => Number((await admin.fetchTopicOffsets(topic)).find((p) => p.partition === 0)!.high);

  const docker = (...args: string[]) => execFileSync('docker', args, { stdio: 'ignore' });

  async function seedCanonical(id: string, name: string, type: EntityType = 'party', org = ORG_A, mergedInto?: string) {
    await q(`INSERT INTO entity_canonical (id, organization_id, name, name_key, type, status, merged_into_id, merged_at)
             VALUES ($1, $2, $3, $4, $5, $6, $7, $8)`,
      [id, org, name, entityNameKey(name), type, mergedInto ? 'merged' : 'active', mergedInto ?? null, mergedInto ? new Date() : null]);
  }
  async function seedAlias(id: string, canonical: string, s: EntitySubject, digest = digestOf(s)) {
    await q(`INSERT INTO entity_aliases (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system,
               source_model, source_id, confidence_score, link_method, subject_evidence_digest)
             VALUES ($1, $2, $2, $3, $4, 'odoo', $5, $6, 1.0, 'created', $7)`,
      [id, canonical, s.organizationId, s.connectorId, s.sourceModel, s.sourceId, digest]);
  }
  async function seedProposal(id: string, src: string, tgt: string, alias: string, fp: string, status = 'pending') {
    const reviewed = status === 'rejected';
    await q(`INSERT INTO entity_merge_proposals (id, organization_id, source_entity_id, target_entity_id, subject_alias_id,
               confidence_score, status, proposed_by, reviewed_by, reviewed_at, evidence_fingerprint, origin)
             VALUES ($1, $2, $3, $4, $5, 0.8, $6, 'system', $7, $8, $9, 'canonical_birth')`,
      [id, ORG_A, src, tgt, alias, status, reviewed ? USER_A : null, reviewed ? new Date() : null, fp]);
  }
  const rowImage = async (id: string) => (await q('SELECT to_jsonb(p)::text AS i FROM entity_merge_proposals p WHERE id = $1', [id]))[0]?.i;
  const fp = (a: [string, string], b: [string, string]) =>
    proposalEvidenceFingerprint(ORG_A, 'party', { canonicalId: a[0], nameKey: entityNameKey(a[1]) }, { canonicalId: b[0], nameKey: entityNameKey(b[1]) });

  // ── Mode composition ────────────────────────────────────────────────────────────────────────────────────────
  interface Mode {
    app: TestingModule;
    input: string;
    output: string;
    group: string;
    runtime: ResolveRuntime;
  }

  async function startMode(name: 'a' | 'b', runtime: ResolveRuntime): Promise<Mode> {
    const input = `orqentra.rmtest.${run}.${name}.validated`;
    const output = `orqentra.rmtest.${run}.${name}.resolved`;
    const group = `orqentra-rmtest-${run}-${name}`;
    await admin.createTopics({ waitForLeaders: true, topics: [{ topic: input, numPartitions: 1 }, { topic: output, numPartitions: 1 }] });
    Object.assign(process.env, {
      KAFKA_BROKERS: env.brokers, KAFKA_CLIENT_ID: `orqentra-resolve-rmtest-${run}-${name}`, KAFKA_CONSUMER_GROUP: group,
      KAFKA_VALIDATED_TOPIC: input, KAFKA_RESOLVED_TOPIC: output, REDIS_HOST: '127.0.0.1', REDIS_PORT: env.redisPort, LOG_LEVEL: 'error',
    });
    const app = await Test.createTestingModule({ imports: [AppModule.forRoot(runtime)] }).compile();
    await observe(output);
    await app.init();
    // Warm-up with an INELIGIBLE record: the consumer is live once it resolves.
    await waitFor('the resolve consumer to go live', async () => {
      const id = `warmup-${randomUUID()}`;
      await produce(input, validated(id, ORG_A, A1, 'odoo', { _source_record_model: 'sale.order', _source_record_id: 'w' }));
      return waitFor('warm-up output', async () => outputs(output, id)[0], 8_000).then(() => true).catch(() => undefined);
    }, 180_000);
    return { app, input, output, group, runtime };
  }

  const send = async (mode: Mode, s: EntitySubject, eventId = `evt-${randomUUID()}`) => {
    await produce(mode.input, validated(eventId, s.organizationId, s.connectorId, 'odoo', carriers(s)));
    return entityOf(await awaitOutput(mode.output, eventId));
  };
  const sendFull = async (mode: Mode, s: EntitySubject, eventId = `evt-${randomUUID()}`) => {
    await produce(mode.input, validated(eventId, s.organizationId, s.connectorId, 'odoo', carriers(s)));
    return awaitOutput(mode.output, eventId);
  };

  beforeAll(async () => {
    const ports = [...env.brokers!.split(',').map((b) => b.split(':').pop()!), env.redisPort!, env.pgPort!];
    if (ports.some((p) => REAL_DEV_PORTS.includes(p)) || run.length < 8 || !/_test$/.test(env.database!) || !/disposable/.test(env.pgContainer!)) {
      throw new Error('Refusing to run: the configured target is not unmistakably disposable.');
    }
    kafka = new Kafka({ clientId: `rmtest-${run}`, brokers: env.brokers!.split(','), logCreator: () => () => {} });
    admin = kafka.admin();
    await admin.connect();
    if ((await admin.describeCluster()).clusterId !== env.clusterId) throw new Error('Refusing to run: not the disposable cluster.');
    producer = kafka.producer();
    await producer.connect();
    redis = new Redis({ host: '127.0.0.1', port: Number(env.redisPort), maxRetriesPerRequest: 1 });
    owner = new Pool({ host: '127.0.0.1', port: Number(env.pgPort), database: env.database, user: 'orqentra_dev', password: env.ownerPassword, max: 2 });
    owner.on('error', () => undefined);

    for (const spy of (['log', 'warn', 'error', 'debug', 'verbose'] as const).map((m) =>
      jest.spyOn(Logger.prototype, m).mockImplementation((...args: unknown[]) => void logLines.push(args.map(String).join(' '))))) void spy;

    await q(`INSERT INTO organizations (id, name, slug, region, plan_id)
             SELECT v.id, v.name, v.slug, 'eu-west', (SELECT id FROM tenant_plans WHERE plan_code = 'growth')
               FROM (VALUES ($1::uuid, 'Mount Org A', 'mount-org-a'), ($2::uuid, 'Mount Org B', 'mount-org-b')) v(id, name, slug)
             ON CONFLICT (id) DO NOTHING`, [ORG_A, ORG_B]);
    // S12-G3: V045 created both routes (growth → age, unprovisioned); an unprovisioned route fails closed, so the
    // disposable proof marks them provisioned — the explicit, legal unprovisioned → ready transition.
    await q(`UPDATE organization_graph_routing SET routing_state = 'ready'
              WHERE organization_id IN ($1::uuid, $2::uuid) AND routing_state = 'unprovisioned'`, [ORG_A, ORG_B]);
    await q(`INSERT INTO users (id, organization_id, email, role) VALUES ($1, $2, 'reviewer@resolve-mount.invalid', 'admin')
             ON CONFLICT (id) DO NOTHING`, [USER_A, ORG_A]);
    const declaration = JSON.stringify([{ event_type: 'sale_order_created', default_category: 'commercial', default_subcategory: 'sales', default_severity: 'info' }]);
    for (const [id, org, ref] of [[A1, ORG_A, 'a1'], [A2, ORG_A, 'a2'], [B1, ORG_B, 'b1']]) {
      await q(`INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions)
               VALUES ($1, $2, 'erp', 'odoo', $3, 'polling', $4::jsonb) ON CONFLICT (id) DO NOTHING`, [id, org, `vault://resolve-mount/${ref}`, declaration]);
    }
  });

  afterAll(async () => {
    for (const o of observers.values()) await o.disconnect().catch(() => undefined);
    await producer?.disconnect().catch(() => undefined);
    await admin?.disconnect().catch(() => undefined);
    redis?.disconnect();
    await owner?.end().catch(() => undefined);
    jest.restoreAllMocks();
  });

  const enabledEnv = (overrides: Record<string, string | undefined> = {}) => ({
    ENTITY_REGISTRY_PERSISTENT_ENABLED: 'true', POSTGRES_HOST: '127.0.0.1', POSTGRES_PORT: env.pgPort, POSTGRES_DB: env.database,
    POSTGRES_USER: 'orqentra_resolve', POSTGRES_PASSWORD: env.password, ENTITY_CACHE_TTL_SEC: '300', ...overrides,
  });
  const resolverSessions = async () => (await q(`SELECT count(*)::int AS n FROM pg_stat_activity WHERE usename = 'orqentra_resolve'`))[0].n;

  // ── MODE A — disabled (the checked-in default) ─────────────────────────────────────────────────────────────

  describe('MODE A — persistent registry DISABLED', () => {
    let mode: Mode;
    beforeAll(async () => {
      await q('TRUNCATE entity_merge_proposals, entity_aliases, entity_canonical');
      await redis.flushdb();
      await waitFor('no resolver session yet', async () => ((await resolverSessions()) === 0 ? true : undefined), 30_000);
      // S12-G3: disabled still needs its database — graph routing reads the per-organization route through it.
      mode = await startMode('a', await prepareResolveRuntime(enabledEnv({ ENTITY_REGISTRY_PERSISTENT_ENABLED: 'false' })));
    });
    afterAll(async () => mode?.app.close());

    it('an ELIGIBLE event keeps the legacy placeholder; no registry row (the pool serves graph routing only)', async () => {
      const entity = await send(mode, subjectOf({}));
      expect(entity.canonical_id).toMatch(/^ent_proposed_/);
      expect(entity.type).toBe('unknown');
      expect(await counts()).toEqual({ canonicals: 0, aliases: 0, proposals: 0 });
      expect(mode.app.get(HealthController).ready()).not.toHaveProperty('entity_registry_persistent');
    });
  });

  // ── Startup refusals (production startup path) ─────────────────────────────────────────────────────────────

  describe('startup — enabled fails closed', () => {
    it.each([
      ['missing database configuration', { POSTGRES_HOST: undefined, POSTGRES_PASSWORD: undefined }],
      ['a V043-only database', { POSTGRES_DB: env.v043Database }],
      ['the owner role instead of orqentra_resolve', { POSTGRES_USER: 'orqentra_dev' }],
      ['an unreachable database', { POSTGRES_PORT: '1' }],
      ['a wrong password', { POSTGRES_PASSWORD: 'wrong-password' }],
    ])('%s', async (_label, overrides) => {
      await expect(prepareResolveRuntime(enabledEnv(overrides))).rejects.toBeInstanceOf(ResolveStartupError);
    });

    it('orqentra_resolve made SUPERUSER (or BYPASSRLS) is refused by the PostgreSQL-reported posture', async () => {
      for (const [drift, undo] of [['SUPERUSER', 'NOSUPERUSER'], ['BYPASSRLS', 'NOBYPASSRLS']]) {
        await q(`ALTER ROLE orqentra_resolve ${drift}`);
        try {
          const error = await prepareResolveRuntime(enabledEnv()).catch((e) => e);
          expect(error).toBeInstanceOf(ResolveStartupError);
          expect(error.message).toContain(`NO${drift}`);
        } finally {
          await q(`ALTER ROLE orqentra_resolve ${undo}`);
        }
      }
    });

    it('no orqentra_resolve session survives a refused startup', async () => {
      await waitFor('sessions closed', async () => ((await resolverSessions()) === 0 ? true : undefined), 15_000);
    });
  });

  // ── MODE B — enabled ───────────────────────────────────────────────────────────────────────────────────────

  describe('MODE B — persistent registry ENABLED', () => {
    let mode: Mode;
    beforeAll(async () => {
      const runtime = await prepareResolveRuntime(enabledEnv());
      expect(runtime.persistentRegistry).toBe(true);
      const pool = (runtime as { pool: Pool }).pool;
      const { rows } = await pool.query(`SELECT session_user::text AS s, current_user::text AS c, rolsuper, rolbypassrls
                                           FROM pg_roles WHERE rolname = current_user`);
      expect(rows).toEqual([{ s: 'orqentra_resolve', c: 'orqentra_resolve', rolsuper: false, rolbypassrls: false }]);
      mode = await startMode('b', runtime);
    });
    afterAll(async () => mode?.app.close());
    beforeEach(async () => {
      await q('TRUNCATE entity_merge_proposals, entity_aliases, entity_canonical');
      await redis.flushdb();
    });

    it('new identity → a persisted ent_<uuid> canonical in the resolved event; replay → the SAME id (exact)', async () => {
      const s = subjectOf({});
      const first = await sendFull(mode, s);
      const e1 = entityOf(first);
      expect(e1.canonical_id).toMatch(/^ent_[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
      expect(e1).toMatchObject({ type: 'party', name: 'Acme Trading', resolution_method: 'proposed', role: 'affected' });
      expect(first.entity_resolution_status).toBe('new');
      const [alias] = await q('SELECT canonical_id FROM entity_aliases');
      expect(alias.canonical_id).toBe(e1.canonical_id);

      const replay = await sendFull(mode, s);
      expect(entityOf(replay)).toMatchObject({ canonical_id: e1.canonical_id, resolution_method: 'exact' });
      expect(replay.entity_resolution_status).toBe('resolved');
      expect(await counts()).toEqual({ canonicals: 1, aliases: 1, proposals: 0 });
    });

    it('cache-assisted exact hit: the cached canonical is CONFIRMED by PostgreSQL and emitted', async () => {
      const s = subjectOf({});
      const e1 = await send(mode, s);
      const cached = decodeEntityCacheValue((await redis.get(entityCacheKey(s)))!);
      expect(cached?.canonicalId).toBe(e1.canonical_id);
      expect(await send(mode, s)).toMatchObject({ canonical_id: e1.canonical_id, resolution_method: 'exact' });
    });

    it('HARD GATE — a cached canonical merged away is NEVER emitted: the survivor is, and the cache converges', async () => {
      const s = subjectOf({});
      const e1 = await send(mode, s);
      const survivor = ent(0x777);
      await seedCanonical(survivor, 'Acme Group');
      await q(`UPDATE entity_canonical SET status = 'merged', merged_into_id = $1, merged_at = now() WHERE id = $2`, [survivor, e1.canonical_id]);
      expect(decodeEntityCacheValue((await redis.get(entityCacheKey(s)))!)?.canonicalId).toBe(e1.canonical_id); // stale cache

      const after = await sendFull(mode, s);
      expect(entityOf(after)).toMatchObject({ canonical_id: survivor, name: 'Acme Group' });
      expect(JSON.stringify(after)).not.toContain(e1.canonical_id as string);
      expect(decodeEntityCacheValue((await redis.get(entityCacheKey(s)))!)?.canonicalId).toBe(survivor);
    });

    it('a merged canonical (no cache) resolves one hop to the survivor', async () => {
      const s = subjectOf({ id: '70' });
      await seedCanonical(ent(1), 'Acme Trading');
      await seedCanonical(ent(2), 'Acme Trading Old', 'party', ORG_A, ent(1));
      await seedAlias(aliasId(1), ent(2), s);
      expect(await send(mode, s)).toMatchObject({ canonical_id: ent(1) });
    });

    it('safe auto-link across connectors: the existing canonical, method fuzzy, no new canonical', async () => {
      await seedCanonical(ent(1), 'Acme Trading');
      await seedAlias(aliasId(1), ent(1), subjectOf({ id: '1' }));
      const e = await send(mode, subjectOf({ connector: A2, id: '55', name: 'Acme Trading GmbH' }));
      expect(e).toMatchObject({ canonical_id: ent(1), resolution_method: 'fuzzy' });
      expect(e.similarity).toBeCloseTo(0.9411764705882353, 12);
      expect(await counts()).toEqual({ canonicals: 1, aliases: 2, proposals: 0 });
    });

    it('proposal-band birth emits the NEW subject canonical — never the proposed merge candidate', async () => {
      await seedCanonical(ent(1), 'Acme Traders');
      const out = await sendFull(mode, subjectOf({}));
      const e = entityOf(out);
      expect(e.canonical_id).not.toBe(ent(1));
      expect(out.entity_resolution_status).toBe('unresolved');
      const [p] = await q('SELECT source_entity_id, target_entity_id, status, origin FROM entity_merge_proposals');
      expect(p).toEqual({ source_entity_id: e.canonical_id, target_entity_id: ent(1), status: 'pending', origin: 'canonical_birth' });
    });

    it('below threshold: a new canonical, status new, no proposal', async () => {
      await seedCanonical(ent(1), 'Trading Acme'); // retrieved by pg_trgm, Jaro-Winkler 0.67
      const out = await sendFull(mode, subjectOf({}));
      expect(entityOf(out).canonical_id).not.toBe(ent(1));
      expect(out.entity_resolution_status).toBe('new');
      expect((await counts()).proposals).toBe(0);
    });

    it('same-connector high score → a new canonical + proposal, never a link', async () => {
      await seedCanonical(ent(1), 'Acme Trading');
      await seedAlias(aliasId(1), ent(1), subjectOf({ id: '1' }));
      const out = await sendFull(mode, subjectOf({ id: '2' }));
      expect(entityOf(out).canonical_id).not.toBe(ent(1));
      expect(out.entity_resolution_status).toBe('unresolved');
    });

    it('high-score tie → proposal against the lowest id; the event carries its own new canonical', async () => {
      await seedCanonical(ent(9), 'Acme Trading');
      await seedCanonical(ent(3), 'Acme Trading');
      const e = await send(mode, subjectOf({ connector: A2 }));
      expect([ent(3), ent(9)]).not.toContain(e.canonical_id);
      expect((await q('SELECT target_entity_id FROM entity_merge_proposals'))[0].target_entity_id).toBe(ent(3));
    });

    describe('evidence change (existing alias X on S; candidates A "Acme Traders", B "Blue Harbor Foods")', () => {
      const S = ent(0x10), A = ent(0x20), B = ent(0x30), X = aliasId(0x10), Z = aliasId(0x20);
      const x = subjectOf({});
      beforeEach(async () => {
        await seedCanonical(S, 'Acme Trading');
        await seedCanonical(A, 'Acme Traders');
        await seedCanonical(B, 'Blue Harbor Foods');
        await seedAlias(X, S, x);
      });
      const fpSA = () => fp([S, 'Acme Trading'], [A, 'Acme Traders']);
      const ofX = () => q('SELECT target_entity_id, status, origin, superseded_reason FROM entity_merge_proposals WHERE subject_alias_id = $1 ORDER BY created_at, id', [X]);

      it('unchanged evidence (case / whitespace only) → resolved to S, nothing re-evaluated', async () => {
        await seedProposal(proposalId(1), S, A, X, fpSA());
        const before = await rowImage(proposalId(1));
        expect(await send(mode, subjectOf({ name: '  ACME trading ' }))).toMatchObject({ canonical_id: S, resolution_method: 'exact' });
        expect(await rowImage(proposalId(1))).toBe(before);
      });

      it('changed, same candidate → event still S; P1 superseded(evidence_changed), one new pending to A', async () => {
        await seedProposal(proposalId(1), S, A, X, fpSA());
        expect(await send(mode, subjectOf({ name: 'Acme Trading Inc' }))).toMatchObject({ canonical_id: S });
        expect(await ofX()).toEqual([
          { target_entity_id: A, status: 'superseded', origin: 'canonical_birth', superseded_reason: 'evidence_changed' },
          { target_entity_id: A, status: 'pending', origin: 'evidence_change', superseded_reason: null },
        ]);
      });

      it('changed, different candidate → event still S; P1 superseded, P2 to B; digest advanced', async () => {
        await seedProposal(proposalId(1), S, A, X, fpSA());
        const renamed = subjectOf({ name: 'Green Harbor Foods' });
        expect(await send(mode, renamed)).toMatchObject({ canonical_id: S });
        expect((await ofX()).map((p) => [p.target_entity_id, p.status])).toEqual([[A, 'superseded'], [B, 'pending']]);
        expect((await q('SELECT subject_evidence_digest AS d FROM entity_aliases WHERE id = $1', [X]))[0].d).toBe(digestOf(renamed));
      });

      it('auto-link band on re-evaluation → the alias is NOT re-pointed; the event stays S', async () => {
        await seedProposal(proposalId(1), S, B, X, 'v1:' + 'f'.repeat(64));
        expect(await send(mode, subjectOf({ name: 'Acme Traders.' }))).toMatchObject({ canonical_id: S });
        expect((await q('SELECT canonical_id FROM entity_aliases WHERE id = $1', [X]))[0].canonical_id).toBe(S);
        expect((await ofX()).filter((p) => p.status === 'pending')).toEqual([]);
      });

      it('rejected with the SAME evidence → suppressed; the rejected row is untouched', async () => {
        await q('UPDATE entity_aliases SET subject_evidence_digest = $1 WHERE id = $2', [STALE, X]);
        await seedProposal(proposalId(1), A, S, X, fpSA(), 'rejected');
        const before = await rowImage(proposalId(1));
        expect(await send(mode, x)).toMatchObject({ canonical_id: S });
        expect(await rowImage(proposalId(1))).toBe(before);
        expect(await ofX()).toHaveLength(1);
      });

      it('rejected, then CHANGED evidence → exactly one new pending; the rejected row is untouched', async () => {
        await seedProposal(proposalId(1), S, A, X, fpSA(), 'rejected');
        const before = await rowImage(proposalId(1));
        await send(mode, subjectOf({ name: 'Acme Trading Inc' }));
        expect(await rowImage(proposalId(1))).toBe(before);
        expect((await ofX()).filter((p) => p.status === 'pending')).toHaveLength(1);
      });

      it('U2 conservative limit: Z holds the pair → X gets none, is not linked, Z untouched', async () => {
        await seedAlias(Z, S, subjectOf({ connector: A2, id: '31' }));
        await seedProposal(proposalId(2), S, A, Z, 'v1:' + 'e'.repeat(64));
        const zRow = await rowImage(proposalId(2));
        expect(await send(mode, subjectOf({ name: 'Acme Trading Inc' }))).toMatchObject({ canonical_id: S });
        expect(await ofX()).toEqual([]);
        expect(await rowImage(proposalId(2))).toBe(zRow);
      });
    });

    it('tenant isolation: the same connector-local model / id in two organizations → two isolated canonicals', async () => {
      const a = await send(mode, subjectOf({}));
      const b = await send(mode, subjectOf({ org: ORG_B, connector: B1 }));
      expect(a.canonical_id).not.toBe(b.canonical_id);
      expect((await counts(ORG_A)).aliases).toBe(1);
      expect((await counts(ORG_B)).aliases).toBe(1);
      expect((await q('SELECT organization_id FROM entity_canonical WHERE id = $1', [b.canonical_id]))[0].organization_id).toBe(ORG_B);
    });

    it('same source system, two connector instances, same model / id → two exact identities', async () => {
      const one = await send(mode, subjectOf({ name: 'Acme Trading' }));
      const two = await send(mode, subjectOf({ connector: A2, name: 'Zeta Pumps' }));
      expect(one.canonical_id).not.toBe(two.canonical_id);
      expect((await q(`SELECT connector_id FROM entity_aliases WHERE source_model = 'res.partner' AND source_id = '7' ORDER BY connector_id`))
        .map((r) => r.connector_id)).toEqual([A1, A2]);
    });

    it.each([
      ['an ineligible Odoo model', 'odoo', { _source_event_type: 'sale_order_created', _source_record_model: 'sale.order', _source_record_id: '12' }],
      ['a Business Central event', 'dynamics365_business_central', { _source_record_model: 'salesOrders', _source_record_id: 'SO-1' }],
      ['no carriers', 'odoo', { anything: true }],
    ])('ENABLED + %s → legacy placeholder, no registry write', async (_l, sourceSystem, payload) => {
      const id = `evt-${randomUUID()}`;
      await produce(mode.input, validated(id, ORG_A, A1, sourceSystem, payload));
      const e = entityOf(await awaitOutput(mode.output, id));
      expect(e.canonical_id).toMatch(/^ent_proposed_/);
      expect(e.type).toBe('unknown');
      expect(await counts()).toEqual({ canonicals: 0, aliases: 0, proposals: 0 });
    });

    it('Redis outage: the entity decision still commits through PostgreSQL; the event publishes the same canonical once Redis (routing) returns', async () => {
      const s = subjectOf({ id: '501' });
      const id = `evt-${randomUUID()}`;
      docker('stop', env.redisContainer!);
      try {
        await produce(mode.input, validated(id, ORG_A, A1, 'odoo', carriers(s)));
        const [alias] = await waitFor('alias committed with Redis down', async () => {
          const rows = await q(`SELECT canonical_id FROM entity_aliases WHERE source_id = '501'`);
          return rows.length === 1 ? rows : undefined;
        });
        expect(outputs(mode.output, id)).toEqual([]); // routing (pre-existing Redis dependency) holds publication
        docker('start', env.redisContainer!);
        const e = entityOf(await awaitOutput(mode.output, id, 240_000));
        expect(e.canonical_id).toBe(alias.canonical_id);
        expect(await counts()).toEqual({ canonicals: 1, aliases: 1, proposals: 0 });
      } finally {
        docker('start', env.redisContainer!);
      }
      await waitFor('redis back', async () => ((await redis.ping().catch(() => '')) === 'PONG' ? true : undefined));
    });

    it('PostgreSQL outage: no fallback, no ent_proposed, no publish, offset held; after recovery the persistent id', async () => {
      const s = subjectOf({ id: '601' });
      const id = `evt-${randomUUID()}`;
      const health = mode.app.get(HealthController);
      const before = await highWater(mode.input);
      docker('stop', env.pgContainer!);
      try {
        await produce(mode.input, validated(id, ORG_A, A1, 'odoo', carriers(s)));
        await waitFor('registry reported unhealthy', async () => ((health.ready() as Record<string, unknown>).entity_registry_database_healthy === false ? true : undefined), 90_000);
        await sleep(5_000);
        expect(outputs(mode.output, id)).toEqual([]);
        expect(await committed(mode.group, mode.input)).toBeLessThanOrEqual(before);
      } finally {
        docker('start', env.pgContainer!);
      }
      await waitFor('postgres back', async () => ((await q('SELECT 1 AS one'))[0].one === 1 ? true : undefined));
      const all = await waitFor('resolved after recovery', async () => (outputs(mode.output, id).length > 0 ? outputs(mode.output, id) : undefined), 240_000);
      expect(all).toHaveLength(1);
      expect(entityOf(all[0]).canonical_id).toMatch(/^ent_[0-9a-f]{8}-/);
      expect(entityOf(all[0]).canonical_id).not.toMatch(/proposed/);
      expect((health.ready() as Record<string, unknown>).entity_registry_database_healthy).toBe(true);
    });

    it('RLS failure (tenant policy removed by the owner): nothing created, nothing published; after repair it resolves', async () => {
      const s = subjectOf({ id: '701' });
      const id = `evt-${randomUUID()}`;
      await q('DROP POLICY tenant_isolation ON entity_canonical');
      try {
        await produce(mode.input, validated(id, ORG_A, A1, 'odoo', carriers(s)));
        await sleep(15_000);
        expect(outputs(mode.output, id)).toEqual([]);
        expect(await counts()).toEqual({ canonicals: 0, aliases: 0, proposals: 0 });
      } finally {
        await q(`CREATE POLICY tenant_isolation ON entity_canonical AS PERMISSIVE FOR ALL
                   USING (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
                   WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)`);
      }
      const e = entityOf(await awaitOutput(mode.output, id, 240_000));
      expect(e.canonical_id).not.toMatch(/proposed/);
      expect(await counts()).toMatchObject({ canonicals: 1, aliases: 1 });
    });

    it('publish failure after the DB commit → redelivered → the SAME canonical, one alias, one proposal, one publish', async () => {
      await seedCanonical(ent(1), 'Acme Traders');
      const s = subjectOf({ id: '801' });
      const id = `evt-${randomUUID()}`;
      await admin.deleteTopics({ topics: [mode.output] });
      await waitFor('resolved topic deleted', async () => (!(await admin.listTopics()).includes(mode.output) ? true : undefined));
      const sourceOffset = await highWater(mode.input);
      await produce(mode.input, validated(id, ORG_A, A1, 'odoo', carriers(s)));
      const [alias] = await waitFor('alias committed before the failed publish', async () => {
        const rows = await q(`SELECT canonical_id FROM entity_aliases WHERE source_id = '801'`);
        return rows.length === 1 ? rows : undefined;
      });
      // Keep the topic absent well past the producer's own retry budget (KafkaJS gives up within ~30 s), so the publish
      // GENUINELY fails and the handler throws: nothing is published and the source offset must stay uncommitted.
      await sleep(60_000);
      expect(outputs(mode.output, id)).toEqual([]);
      expect(await committed(mode.group, mode.input)).toBeLessThanOrEqual(sourceOffset);
      await admin.createTopics({ waitForLeaders: true, topics: [{ topic: mode.output, numPartitions: 1 }] });
      await observe(mode.output);
      const all = await waitFor('the redelivered publish', async () => (outputs(mode.output, id).length > 0 ? outputs(mode.output, id) : undefined), 240_000);
      await sleep(3_000);
      expect(outputs(mode.output, id)).toHaveLength(1);
      expect(entityOf(all[0]).canonical_id).toBe(alias.canonical_id);
      expect(await counts()).toEqual({ canonicals: 2, aliases: 1, proposals: 1 });
    });

    it('logs never carry a subject name, source id, digest or fingerprint', () => {
      const text = logLines.join('\n');
      expect(text).toContain('"entity_resolution_path":"persistent"');
      for (const forbidden of ['Acme', 'Zeta', 'Harbor', 'res.partner', 'v1:', '"_source_']) expect(text).not.toContain(forbidden);
    });
  });
});
