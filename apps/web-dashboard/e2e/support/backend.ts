import { execFileSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { randomUUID, sign } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { s138 } from './env';
// Pure production modules, imported read-only so the E2E computes exactly what the services compute.
import { entityCacheKey, decodeEntityCacheValue } from '../../../../services/orqentra-resolve/src/entity-registry/entity-cache';
import { generateIdempotencyKey } from '../../../../services/orqentra-ingest/src/common/idempotency.util';

/**
 * S13-8 — the backend half of the disposable E2E driver: real Kafka (validated in, resolved out), the disposable
 * PostgreSQL read back as the OWNER (inspection and the fixed world rows only — never an application path), the
 * resolver's Redis cache, the resolver's readiness, docker stop / start of the disposable containers, and per-run JWTs.
 *
 * NO NEW DEPENDENCY. kafkajs, pg and ioredis are borrowed read-only from orqentra-resolve's installed dependencies
 * (createRequire), the same versions the resolver itself runs.
 */

const HERE = dirname(fileURLToPath(import.meta.url));
const REPO = resolve(HERE, '../../../..');
const fromResolve = createRequire(join(REPO, 'services/orqentra-resolve/package.json'));
/* eslint-disable @typescript-eslint/no-explicit-any -- the borrowed modules' types live in another package */
const { Kafka, logLevel } = fromResolve('kafkajs') as any;
const { Pool } = fromResolve('pg') as any;
const Redis = fromResolve('ioredis') as any;
interface KafkaConsumer { connect(): Promise<void>; subscribe(o: unknown): Promise<void>; run(o: unknown): Promise<void>; disconnect(): Promise<void> }
interface KafkaAdmin {
  connect(): Promise<void>; disconnect(): Promise<void>; listTopics(): Promise<string[]>;
  createTopics(o: unknown): Promise<boolean>; deleteTopics(o: unknown): Promise<void>;
  fetchOffsets(o: unknown): Promise<Array<{ partitions: Array<{ partition: number; offset: string }> }>>;
  fetchTopicOffsets(t: string): Promise<Array<{ partition: number; high: string }>>;
}

// ── world (fixed, synthetic) ─────────────────────────────────────────────────────────────────────────────────────
export const ORG_A = '5e180000-0000-4000-8000-0000000000a1';
export const ORG_B = '5e180000-0000-4000-8000-0000000000b2';
export const A1 = '5e18c000-0000-4000-8000-0000000000a1';
export const A2 = '5e18c000-0000-4000-8000-0000000000a2';
export const B1 = '5e18c000-0000-4000-8000-0000000000b1';
export const ADMIN_A = '5e18a000-0000-4000-8000-0000000000a1';
export const ANALYST_A = '5e18a000-0000-4000-8000-0000000000a2';
export const MANAGER_A = '5e18a000-0000-4000-8000-0000000000a3';
export const ADMIN_B = '5e18a000-0000-4000-8000-0000000000b1';
export const ALL_ORGS = [ORG_A, ORG_B];

export interface Principal { userId: string; org: string; role: string }
export const adminA: Principal = { userId: ADMIN_A, org: ORG_A, role: 'admin' };
export const analystA: Principal = { userId: ANALYST_A, org: ORG_A, role: 'analyst' };
export const managerA: Principal = { userId: MANAGER_A, org: ORG_A, role: 'manager' };
export const adminB: Principal = { userId: ADMIN_B, org: ORG_B, role: 'admin' };

export const VALIDATED_TOPIC = 'orqentra.pipeline.validated';
export const RESOLVED_TOPIC = 'orqentra.pipeline.resolved';
export const RESOLVER_GROUP = 'orqentra-resolve';

// ── JWT (RS256, the per-run key; the API holds only the public half) ─────────────────────────────────────────────
const b64url = (b: Buffer) => b.toString('base64').replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');

export function mintToken(p: Principal, overrides: Record<string, unknown> = {}): string {
  const env = s138();
  const now = Math.floor(Date.now() / 1000);
  const header = b64url(Buffer.from(JSON.stringify({ alg: 'RS256', typ: 'JWT' })));
  const payload = b64url(Buffer.from(JSON.stringify({
    sub: p.userId, org: p.org, role: p.role, jti: randomUUID(), aud: ['orqentra-api', 'orqentra-iam'], token_use: 'user',
    iss: env.jwtIssuer, iat: now, nbf: now - 60, exp: now + 900, ...overrides,
  })));
  const signature = sign('RSA-SHA256', Buffer.from(`${header}.${payload}`), readFileSync(env.jwtPrivateKeyFile, 'utf8'));
  return `${header}.${payload}.${b64url(signature)}`;
}

/** A direct call to the REAL API (not through the browser): used for authorization and tenant probes. */
export async function apiCall(p: Principal | null, method: 'GET' | 'POST', path: string, body?: string) {
  const res = await fetch(`${s138().apiOrigin}${path}`, {
    method,
    headers: { ...(p ? { Authorization: `Bearer ${mintToken(p)}` } : {}), ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}) },
    body,
  });
  const text = await res.text();
  let json: unknown = null;
  try { json = JSON.parse(text); } catch { /* not JSON */ }
  return { status: res.status, text, json: json as { data?: unknown; errors?: Array<{ code?: string }> } | null };
}

// ── the S13-1 fixture (real mapper output, parity-pinned by EntityRegistryE2eFixtureTests) ──────────────────────
interface FixtureRecord {
  model: string;
  record_id: string;
  event_type: string;
  entity_subject_type: string | null;
  envelope: { event_time: string; source_category: string; source_system: string; source_raw: string; payload: Record<string, unknown> };
  pre_s13_1_envelope: { payload: Record<string, unknown> };
}
const FIXTURE = JSON.parse(readFileSync(join(HERE, '../fixtures/odoo-entity-subjects.json'), 'utf8')) as {
  records: Record<string, FixtureRecord>;
};
export function fixture(label: string): FixtureRecord {
  const r = FIXTURE.records[label];
  if (!r) throw new Error(`no S13-1 fixture record ${label}`);
  return r;
}
export { generateIdempotencyKey };

// ── the backend handle ─────────────────────────────────────────────────────────────────────────────────────────
export type Resolved = Record<string, unknown> & {
  event_id: string;
  entities: Array<{ canonical_id: string; type: string; name: string; resolution_method: string; similarity?: number }>;
  entity_resolution_status: string;
};

const sleep = (ms: number) => new Promise(r => setTimeout(r, ms));

export async function waitFor<T>(what: string, probe: () => Promise<T | undefined>, timeoutMs = 120_000): Promise<T> {
  const deadline = Date.now() + timeoutMs;
  for (;;) {
    const v = await probe().catch(() => undefined);
    if (v !== undefined) return v;
    if (Date.now() > deadline) throw new Error(`timed out waiting for: ${what}`);
    await sleep(300);
  }
}

export class Backend {
  private kafka = new Kafka({ clientId: `s138-driver-${s138().runId}`, brokers: [s138().kafkaBroker], logLevel: logLevel.NOTHING });
  readonly admin: KafkaAdmin = this.kafka.admin();
  private producer = this.kafka.producer();
  private observer: KafkaConsumer | null = null;
  readonly resolved: Resolved[] = [];
  readonly owner: { query(sql: string, params?: unknown[]): Promise<{ rows: unknown[] }>; on(e: string, f: () => void): void; end(): Promise<void> } = new Pool({
    host: '127.0.0.1', port: s138().pgPort, database: s138().pgDatabase, user: s138().pgOwner, password: s138().pgOwnerPassword, max: 3,
  });
  readonly redis: {
    connect(): Promise<void>; disconnect(): void; on(e: string, f: () => void): void; get(k: string): Promise<string | null>;
    set(k: string, v: string, ...a: unknown[]): Promise<unknown>; del(k: string): Promise<number>; ping(): Promise<string>;
  } = new Redis({ host: '127.0.0.1', port: s138().redisPort, password: s138().redisPassword, maxRetriesPerRequest: 1, lazyConnect: true });

  async connect() {
    this.owner.on('error', () => undefined);
    this.redis.on('error', () => undefined);
    await this.admin.connect();
    await this.producer.connect();
    await this.redis.connect().catch(() => undefined);
    await this.observe();
  }

  async close() {
    await this.observer?.disconnect().catch(() => undefined);
    await this.producer.disconnect().catch(() => undefined);
    await this.admin.disconnect().catch(() => undefined);
    this.redis.disconnect();
    await this.owner.end().catch(() => undefined);
  }

  /** (Re)subscribes the one observer of the resolved topic from the beginning (after a topic re-creation too). */
  async observe() {
    await this.observer?.disconnect().catch(() => undefined);
    this.resolved.length = 0;
    const c: KafkaConsumer = this.kafka.consumer({ groupId: `s138-observer-${s138().runId}-${randomUUID()}` });
    await c.connect();
    await c.subscribe({ topics: [RESOLVED_TOPIC], fromBeginning: true });
    await c.run({ eachMessage: async ({ message }: { message: { value: Buffer | null } }) => void this.resolved.push(JSON.parse(message.value!.toString())) });
    this.observer = c;
  }

  outputs(eventId: string) {
    return this.resolved.filter(m => m.event_id === eventId);
  }

  awaitResolved(eventId: string, timeoutMs = 120_000) {
    return waitFor(`resolved ${eventId}`, async () => this.outputs(eventId)[0], timeoutMs);
  }

  /**
   * Publishes one VALIDATED event for an S13-1 fixture record, exactly as orqentra-validate emits it: the five-header
   * envelope, the UES fields, the mapper's payload bytes, and the source idempotency key computed by ingest's own
   * function. `org` / `connector` choose the binding; the payload is never altered.
   */
  async publish(label: string, org: string, connector: string, eventId = `s138-${s138().runId}-${randomUUID()}`): Promise<string> {
    const r = fixture(label);
    const now = new Date().toISOString();
    const body = {
      event_id: eventId,
      source_idempotency_key: generateIdempotencyKey(r.envelope.source_system, connector, r.envelope.event_time, r.envelope.payload),
      processing_time: now, arrival_lag_sec: 1, is_late_arrival: false, validation_time: now,
      organization_id: org, connector_id: connector, event_time: r.envelope.event_time,
      source_category: r.envelope.source_category, source_system: r.envelope.source_system, source_raw: r.envelope.source_raw,
      payload: r.envelope.payload,
    };
    await this.producer.send({
      topic: VALIDATED_TOPIC,
      messages: [{
        key: `${org}:${connector}`,
        value: JSON.stringify(body),
        headers: { schema_version: '1', organization_id: org, request_id: randomUUID(), service_name: 'orqentra-validate', produced_at: now },
      }],
    });
    return eventId;
  }

  /** Publish and wait for the resolver's real output for that event. */
  async resolve(label: string, org: string, connector: string, eventId?: string): Promise<Resolved> {
    const id = await this.publish(label, org, connector, eventId);
    return this.awaitResolved(id);
  }

  async q<T = Record<string, unknown>>(sql: string, params: unknown[] = []): Promise<T[]> {
    return (await this.owner.query(sql, params)).rows as T[];
  }

  async counts(org: string) {
    return (await this.q<Record<string, number>>(`
      SELECT (SELECT count(*) FROM entity_canonical WHERE organization_id = $1)::int AS canonicals,
             (SELECT count(*) FROM entity_canonical WHERE organization_id = $1 AND status = 'active')::int AS active,
             (SELECT count(*) FROM entity_canonical WHERE organization_id = $1 AND status = 'merged')::int AS merged,
             (SELECT count(*) FROM entity_aliases WHERE organization_id = $1)::int AS aliases,
             (SELECT count(*) FROM entity_merge_proposals WHERE organization_id = $1 AND status = 'pending')::int AS pending,
             (SELECT count(*) FROM entity_merge_proposals WHERE organization_id = $1 AND status = 'approved')::int AS approved,
             (SELECT count(*) FROM entity_merge_proposals WHERE organization_id = $1 AND status = 'rejected')::int AS rejected,
             (SELECT count(*) FROM entity_merge_proposals WHERE organization_id = $1 AND status = 'superseded')::int AS superseded,
             (SELECT count(*) FROM audit_log WHERE organization_id = $1 AND resource_type = 'entity_merge_proposal')::int AS audits`, [org]))[0];
  }

  /** The alias of one exact source identity (connector-scoped), with its canonical. */
  async alias(org: string, connector: string, model: string, sourceId: string) {
    return (await this.q<{ id: string; canonical_id: string; founding_canonical_id: string; link_method: string; confidence_score: number }>(
      `SELECT id, canonical_id, founding_canonical_id, link_method, confidence_score::float AS confidence_score FROM entity_aliases
        WHERE organization_id = $1 AND connector_id = $2 AND source_model = $3 AND source_id = $4`, [org, connector, model, sourceId]))[0];
  }

  async canonical(id: string) {
    return (await this.q<{ id: string; name: string; type: string; status: string; merged_into_id: string | null }>(
      'SELECT id, name, type, status, merged_into_id FROM entity_canonical WHERE id = $1', [id]))[0];
  }

  async proposals(org: string, where = 'TRUE', params: unknown[] = []) {
    return this.q<{ id: string; source_entity_id: string; target_entity_id: string; status: string; origin: string; superseded_reason: string | null; confidence_score: number }>(
      `SELECT id::text, source_entity_id, target_entity_id, status, origin, superseded_reason, confidence_score::float AS confidence_score
         FROM entity_merge_proposals WHERE organization_id = $1 AND ${where} ORDER BY created_at, id`, [org, ...params]);
  }

  async cacheOf(org: string, connector: string, model: string, sourceId: string) {
    const raw = await this.redis.get(entityCacheKey({ organizationId: org, connectorId: connector, sourceModel: model, sourceId }));
    return raw === null ? null : decodeEntityCacheValue(raw);
  }

  async cacheDel(org: string, connector: string, model: string, sourceId: string) {
    await this.redis.del(entityCacheKey({ organizationId: org, connectorId: connector, sourceModel: model, sourceId }));
  }

  async resolverReady(): Promise<Record<string, unknown>> {
    const res = await fetch(s138().resolverHealthUrl);
    return (await res.json()) as Record<string, unknown>;
  }

  async committedOffset(): Promise<number> {
    const [t] = await this.admin.fetchOffsets({ groupId: RESOLVER_GROUP, topics: [VALIDATED_TOPIC] });
    return Number(t.partitions.find(p => p.partition === 0)?.offset ?? '-1');
  }

  async highWater(topic = VALIDATED_TOPIC): Promise<number> {
    return Number((await this.admin.fetchTopicOffsets(topic)).find(p => p.partition === 0)!.high);
  }
}

/** docker stop / start of a DISPOSABLE container (names validated by s138()). */
export function docker(...args: string[]) {
  const name = args[args.length - 1];
  const env = s138();
  if (![env.pgContainer, env.redisContainer, env.kafkaContainer].includes(name)) throw new Error(`refusing docker ${args.join(' ')}`);
  execFileSync('docker', args, { stdio: 'ignore', timeout: 120_000 });
}

export { sleep };
