import 'reflect-metadata';
import { randomUUID } from 'crypto';
import type { Pool } from 'pg';
import { prepareResolveRuntime } from '../bootstrap';
import type { EntityRegistryService } from '../entity/entity-registry.service';
import type { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { ResolutionService } from '../resolution/resolution.service';
import type { ValidatedEnvelope } from '../resolution/validated-envelope';
import { GraphRoutingError } from './graph-route';
import { PgGraphRouteReader } from './pg-graph-route-reader';
import { RoutingConfigService } from './routing-config.service';

/**
 * BUILD ORDER STEP 12, S12-G3 — the PRODUCTION resolver routing path against a disposable PostgreSQL 16 at V045 with the
 * committed orqentra_resolve grants: prepareResolveRuntime (the posture check) → PgGraphRouteReader → RoutingConfigService
 * → ResolutionService. Kafka is a recording fake (no publication anywhere); the legacy entity path is a fake (no Redis).
 *
 * Runs ONLY under scripts/test-graph-routing-harness.ps1, which provides a disposable database and synthetic
 * organizations: one READY AGE route, one READY Neo4j route (endpoint + Vault reference, never contacted) and one
 * UNPROVISIONED route. Skipped otherwise.
 */
const env = {
  host: process.env.ORQENTRA_ROUTING_TEST_HOST,
  port: process.env.ORQENTRA_ROUTING_TEST_PORT,
  database: process.env.ORQENTRA_ROUTING_TEST_DATABASE,
  password: process.env.ORQENTRA_ROUTING_TEST_RESOLVE_PASSWORD,
  readyAge: process.env.ORQENTRA_ROUTING_TEST_ORG_READY_AGE,
  readyNeo4j: process.env.ORQENTRA_ROUTING_TEST_ORG_READY_NEO4J,
  unprovisioned: process.env.ORQENTRA_ROUTING_TEST_ORG_UNPROVISIONED,
};
const enabled = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const suite = enabled ? describe : describe.skip;

suite('S12-G3 resolver graph routing against PostgreSQL (disposable)', () => {
  let pool: Pool;
  let published: KafkaPublishOptions[];
  let service: ResolutionService;

  const envelope = (organizationId: string): ValidatedEnvelope => ({
    schemaVersion: '1', organizationId, requestId: randomUUID(), serviceName: 'orqentra-validate', producedAt: new Date().toISOString(),
  });
  const body = (organizationId: string) => ({
    event_id: `evt-${randomUUID()}`, source_idempotency_key: 'a'.repeat(64), processing_time: new Date().toISOString(),
    arrival_lag_sec: 1, is_late_arrival: false, validation_time: new Date().toISOString(), organization_id: organizationId,
    connector_id: randomUUID(), event_time: new Date().toISOString(), source_category: 'erp', source_system: 'odoo',
    source_raw: 'sale.order', payload: {},
  });
  const resolve = (org: string) => service.resolve(body(org), envelope(org), { topic: 'orqentra.pipeline.validated', partition: 0, offset: '1' });
  const failureOf = async (p: Promise<unknown>) => {
    const error = await p.catch((e) => e);
    expect(error).toBeInstanceOf(GraphRoutingError);
    return (error as GraphRoutingError).failure;
  };

  beforeAll(async () => {
    // RS-POSTURE: the production startup check proves the exact role posture, column matrix and V045 authority.
    const runtime = await prepareResolveRuntime({
      POSTGRES_HOST: env.host, POSTGRES_PORT: env.port, POSTGRES_DB: env.database,
      POSTGRES_USER: 'orqentra_resolve', POSTGRES_PASSWORD: env.password,
    });
    pool = runtime.pool;
    published = [];
    const kafka = { publish: jest.fn(async (o: KafkaPublishOptions) => void published.push(o)) } as unknown as KafkaProducerService;
    const legacy = { lookup: jest.fn().mockResolvedValue(null) } as unknown as EntityRegistryService;
    service = new ResolutionService(kafka, legacy, new RoutingConfigService(new PgGraphRouteReader(pool)), null);
  });

  afterAll(async () => {
    await pool?.end();
  });

  beforeEach(() => {
    published.length = 0;
  });

  it('RS-POSTURE: prepareResolveRuntime accepted the disposable V045 database (legacy entity path, routing pool)', () => {
    expect(pool).toBeDefined();
  });

  it('RS-AGE: a READY AGE route → the resolved event carries routing_config.graph_engine = age', async () => {
    await resolve(env.readyAge!);
    expect(published).toHaveLength(1);
    expect((published[0].value as { routing_config: unknown }).routing_config).toEqual({ graph_engine: 'age', kafka_topic_mode: 'bulk' });
  });

  it('RS-NEO4J: a READY Neo4j route → graph_engine = neo4j (never AGE); the endpoint / reference never reach the wire', async () => {
    await resolve(env.readyNeo4j!);
    expect(published).toHaveLength(1);
    expect((published[0].value as { routing_config: unknown }).routing_config).toEqual({ graph_engine: 'neo4j', kafka_topic_mode: 'bulk' });
    expect(JSON.stringify(published[0])).not.toMatch(/neo4j\+s|vault:|graph\/neo4j/);
  });

  it('RS-NOT-READY: an UNPROVISIONED route → route_not_ready; nothing is published', async () => {
    expect(await failureOf(resolve(env.unprovisioned!))).toBe('route_not_ready');
    expect(published).toHaveLength(0);
  });

  it('RS-MISSING: an organization with no route → route_missing; nothing is published (no plan, no AGE fallback)', async () => {
    expect(await failureOf(resolve(randomUUID()))).toBe('route_missing');
    expect(published).toHaveLength(0);
  });

  it("RS-CROSS-ORG: under one organization's context the role sees no other organization's route", async () => {
    const client = await pool.connect();
    try {
      await client.query('BEGIN READ ONLY');
      await client.query("SELECT set_config('app.current_organization_id', $1, true)", [env.readyAge]);
      const all = await client.query('SELECT organization_id::text AS o FROM public.organization_graph_routing');
      const other = await client.query('SELECT count(*)::int AS n FROM public.organization_graph_routing WHERE organization_id = $1::uuid', [env.readyNeo4j]);
      await client.query('ROLLBACK');
      expect(all.rows).toEqual([{ o: env.readyAge }]);
      expect(other.rows[0].n).toBe(0);
    } finally {
      client.release();
    }
  });

  it('RS-NO-REF: the resolver role cannot read the Vault reference, the endpoint or tenant_plans (42501)', async () => {
    for (const sql of [
      'SELECT neo4j_credential_ref FROM public.organization_graph_routing',
      'SELECT neo4j_uri FROM public.organization_graph_routing',
      'SELECT graph_engine FROM public.tenant_plans',
    ]) {
      const error = await pool.query(sql).catch((e) => e);
      expect([sql, error?.code]).toEqual([sql, '42501']);
    }
  });
});
