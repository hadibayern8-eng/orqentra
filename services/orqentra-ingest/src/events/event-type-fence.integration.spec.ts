import 'reflect-metadata';
import { generateKeyPairSync, KeyObject, randomUUID } from 'node:crypto';
import { INestApplication } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { sign as jwtSign } from 'jsonwebtoken';
import { Pool } from 'pg';
import { AppModule, IngestRuntime } from '../app.module';
import { configureIngestApp, prepareIngestRuntime } from '../bootstrap';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { PgConnectorBindingLookup } from '../auth/pg-connector-binding-lookup';
import { RAW_EVENT_TYPE_FENCE_HEADER } from './event-type-fence';

/**
 * RUNTIME EVENT-TYPE H1c-F4 — THE FENCE AGAINST REAL POSTGRESQL (V042), AS THE LITERAL orqentra_ingest ROLE.
 *
 * Runs only under scripts/test-ingest-fence-harness.ps1: a THROWAWAY cluster (never real development) with the F2a
 * fence-owner bootstrap, Flyway V001 -> V042, orqentra_ingest created out-of-band and granted by the committed
 * grant script unmodified, and a two-tenant fixture. A second, OWNER session advances generations exactly as a
 * declaration narrowing does (the V042 trigger). Kafka is a recorder with a barrier. Without the harness: skipped.
 */

const env = {
  host: process.env.INGEST_FENCE_PG_HOST,
  port: process.env.INGEST_FENCE_PG_PORT,
  database: process.env.INGEST_FENCE_PG_DATABASE,
  user: process.env.INGEST_FENCE_PG_USER,
  password: process.env.INGEST_FENCE_PG_PASSWORD,
  ownerUser: process.env.INGEST_FENCE_PG_OWNER_USER,
  ownerPassword: process.env.INGEST_FENCE_PG_OWNER_PASSWORD,
};
const configured = Object.values(env).every((v) => typeof v === 'string' && v.length > 0);
const suite = configured ? describe : describe.skip;

const ISSUER = 'orqentra-iam-fence-integration';
const ORG_A = 'f0f50000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0f60000-0000-4000-8000-0000000000b2';
const A_ODOO = 'f0f5c000-0000-4000-8000-0000000000a1';
const A_BIG = 'f0f5c000-0000-4000-8000-0000000000a2';
const B_ODOO = 'f0f6c000-0000-4000-8000-0000000000b1';
const MISSING = 'f0f9c000-0000-4000-8000-0000000000ff';

suite('H1c-F4 — the fence over real PostgreSQL as orqentra_ingest', () => {
  let privateKey: KeyObject;
  let publicPem: string;
  let owner: Pool;

  const ingestEnv = (): NodeJS.ProcessEnv => ({
    JWT_PUBLIC_KEY: publicPem.replace(/\n/g, '\\n'), JWT_ISSUER: ISSUER,
    POSTGRES_HOST: env.host, POSTGRES_PORT: env.port, POSTGRES_DB: env.database,
    POSTGRES_USER: env.user, POSTGRES_PASSWORD: env.password,
  });
  const token = (org = ORG_A) => jwtSign(
    { sub: 'orqentra-api-connector-dispatch', org, token_use: 'service', scope: 'events:publish', jti: randomUUID() },
    privateKey, { algorithm: 'RS256', expiresIn: 300, audience: 'orqentra-ingest', issuer: ISSUER },
  );
  const generationOf = async (id: string) =>
    (await owner.query('SELECT event_type_fence_generation::text AS g FROM connectors WHERE id = $1', [id])).rows[0].g as string;
  /** A declaration NARROWING, exactly as any writer commits one: V042's trigger advances the generation. */
  const narrow = (id: string) =>
    owner.query('UPDATE connectors SET event_type_definitions = event_type_definitions - 0 WHERE id = $1', [id]);

  beforeAll(async () => {
    expect(env.database).toBe('orqentra_ingest_fence_test');
    expect(env.user).toBe('orqentra_ingest');
    const pair = generateKeyPairSync('rsa', { modulusLength: 2048 });
    privateKey = pair.privateKey;
    publicPem = pair.publicKey.export({ type: 'spki', format: 'pem' }).toString();
    process.env.LOG_LEVEL = 'silent';
    owner = new Pool({ host: env.host, port: Number(env.port), database: env.database, user: env.ownerUser, password: env.ownerPassword, max: 2 });
  });

  afterAll(async () => { await owner?.end(); });

  // ── Posture and RLS, as PostgreSQL itself reports them ──────────────────────────────────────────

  it('the ingest role reads the generation column under its existing grant, and nothing of the history', async () => {
    const ingest = new Pool({ host: env.host, port: Number(env.port), database: env.database, user: env.user, password: env.password, max: 1 });
    try {
      const { rows } = await ingest.query(`
        SELECT has_column_privilege('connectors', 'event_type_fence_generation', 'SELECT') AS col,
               has_table_privilege('connector_event_type_declaration_generations', 'SELECT,INSERT,UPDATE,DELETE') AS hist,
               has_table_privilege('connectors', 'INSERT,UPDATE,DELETE,TRUNCATE') AS write`);
      expect(rows[0]).toEqual({ col: true, hist: false, write: false });
      await expect(ingest.query('SELECT count(*) FROM connector_event_type_declaration_generations')).rejects.toThrow(/permission denied/);
      // No tenant context: RLS hides every row, so no generation is readable at all.
      const none = await ingest.query('SELECT count(*)::int AS n FROM connectors');
      expect(none.rows[0].n).toBe(0);
    } finally {
      await ingest.end();
    }
  });

  it('the binding lookup returns the exact generation in the tenant, and nothing across it', async () => {
    const pool = new Pool({ host: env.host, port: Number(env.port), database: env.database, user: env.user, password: env.password, max: 1 });
    try {
      const lookup = new PgConnectorBindingLookup(pool);
      expect((await lookup.findConnector(ORG_A, A_ODOO))?.eventTypeFenceGeneration).toBe(await generationOf(A_ODOO));
      expect(await lookup.findConnector(ORG_A, B_ODOO)).toBeNull();   // another tenant's row: invisible
      expect(await lookup.findConnector(ORG_B, A_ODOO)).toBeNull();
    } finally {
      await pool.end();
    }
  });

  // ── HTTP over the real binding ───────────────────────────────────────────────────────────────────

  describe('HTTP over the real pool', () => {
    let app: INestApplication;
    let runtime: IngestRuntime;
    let baseUrl: string;
    const publish = jest.fn<Promise<void>, [KafkaPublishOptions]>();
    let reads: jest.SpyInstance;

    beforeAll(async () => {
      runtime = await prepareIngestRuntime(ingestEnv());
      const moduleRef = await Test.createTestingModule({ imports: [AppModule.forRoot(runtime)] })
        .overrideProvider(KafkaProducerService)
        .useValue({ publish, isConnected: () => true, getLastAcceptedAt: () => null, onModuleInit: async () => undefined, onModuleDestroy: async () => undefined })
        .compile();
      app = moduleRef.createNestApplication({ logger: false });
      configureIngestApp(app);
      await app.listen(0, '127.0.0.1');
      baseUrl = `http://127.0.0.1:${(app.getHttpServer().address() as { port: number }).port}`;
      reads = jest.spyOn(PgConnectorBindingLookup.prototype, 'findConnector');
    });

    afterAll(async () => {
      reads?.mockRestore();
      await app?.close();
    });

    beforeEach(() => {
      publish.mockReset();
      publish.mockResolvedValue(undefined);
      reads.mockClear();
    });

    const post = (fence: string | null, connectorId = A_ODOO, org = ORG_A) => fetch(`${baseUrl}/v1/events`, {
      method: 'POST',
      headers: {
        'content-type': 'application/json', authorization: `Bearer ${token(org)}`,
        ...(fence === null ? {} : { 'x-orqentra-event-type-fence': fence }),
      },
      body: JSON.stringify({
        organization_id: org, connector_id: connectorId, event_time: '2026-10-01T10:00:00.000Z',
        source_category: 'erp', source_system: 'odoo', source_raw: 'sale.order', payload: { id: randomUUID() },
      }),
    }).then(async (r) => ({ status: r.status, text: await r.text() }));

    it('verify → narrow (another session) → publish: the event carries the VERIFIED generation; one read; then 409', async () => {
      const g1 = await generationOf(A_ODOO);

      let release!: () => void;
      let entered!: () => void;
      const atBarrier = new Promise<void>((r) => { entered = r; });
      publish.mockImplementationOnce(() => { entered(); return new Promise<void>((r) => { release = r; }); });

      const inFlight = post(g1);
      await atBarrier;                        // A–C: verified at G1 in a committed read, paused before Kafka
      await narrow(A_ODOO);                   // D: another DB session advances the connector
      const g2 = await generationOf(A_ODOO);
      expect(BigInt(g2)).toBe(BigInt(g1) + 1n);
      release();                              // E
      const res = await inFlight;

      expect(res.status).toBe(202);
      expect(publish.mock.calls[0][0].headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe(g1);   // F
      expect(reads).toHaveBeenCalledTimes(1); // no re-read before publish

      const stale = await post(g1);           // G–H
      expect(stale.status).toBe(409);
      expect(publish).toHaveBeenCalledTimes(1);

      const current = await post(g2);
      expect(current.status).toBe(202);
      expect(publish.mock.calls[1][0].headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe(g2);
    });

    it.each(['9007199254740993', '9223372036854775807'])('a stored BIGINT generation %s is compared and stamped exactly', async (big) => {
      await owner.query(
        `BEGIN; SET LOCAL session_replication_role = replica;
         UPDATE connectors SET event_type_fence_generation = ${big} WHERE id = '${A_BIG}'; COMMIT;`);
      expect(await generationOf(A_BIG)).toBe(big);

      const ok = await post(big, A_BIG);
      expect(ok.status).toBe(202);
      expect(publish.mock.calls[0][0].headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe(big);

      const off = await post((BigInt(big) - 1n).toString(), A_BIG);
      expect(off.status).toBe(409);
      expect(publish).toHaveBeenCalledTimes(1);
    });

    it('a foreign connector, even with its REAL generation, is the existing 403 — identical to a missing one', async () => {
      const foreignGeneration = await generationOf(B_ODOO);
      const foreign = await post(foreignGeneration, B_ODOO);
      const guessed = await post('1', B_ODOO);
      const missing = await post('1', MISSING);
      expect(foreign.status).toBe(403);
      expect(new Set([foreign, guessed, missing].map((r) => `${r.status}|${r.text}`)).size).toBe(1);
      expect(publish).not.toHaveBeenCalled();
    });

    it('a missing fence after a valid binding is the fence 409, with no publish', async () => {
      const res = await post(null);
      expect(res.status).toBe(409);
      expect(res.text).toBe(JSON.stringify({ statusCode: 409, message: 'Conflict', error: 'event_type_fence_rejected' }));
      expect(publish).not.toHaveBeenCalled();
    });

    it('a real database failure is 503, never 409, never a publish (runs last: it ends the pool)', async () => {
      const g = await generationOf(A_ODOO);
      await runtime.pool.end();
      const res = await post(g);
      expect(res.status).toBe(503);
      expect(publish).not.toHaveBeenCalled();
    });
  });
});
