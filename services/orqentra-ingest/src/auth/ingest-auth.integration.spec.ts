import 'reflect-metadata';
import { generateKeyPairSync, KeyObject, randomUUID } from 'node:crypto';
import { INestApplication } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { sign as jwtSign } from 'jsonwebtoken';
import { Pool } from 'pg';
import { AppModule, IngestRuntime } from '../app.module';
import { configureIngestApp, prepareIngestRuntime } from '../bootstrap';
import { IngestStartupError } from '../config/ingest-env';
import { assertBindingDatabasePosture, createBindingPool } from '../database/binding-database';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';

/**
 * ITEM 12, S5a — THE MOUNTED INGEST BOUNDARY AGAINST REAL POSTGRESQL, AS THE LITERAL orqentra_ingest ROLE.
 *
 * Runs only inside scripts/test-ingest-auth-e2e-harness.ps1 (which reuses the S3b throwaway cluster: real
 * Flyway V001 → V040, the committed S2 grant script unmodified, the two-tenant fixture) — otherwise skipped,
 * never pointed at any other database. It proves:
 *   * the PRODUCTION startup path (prepareIngestRuntime) accepts the approved direct login;
 *   * the posture check REFUSES real defective roles and a privileged login that SET ROLEs;
 *   * the mounted application over the REAL pool and RLS: 202 for the own connector, byte-identical 403 for
 *     foreign and missing, 403 for disabled / source mismatch / organization mismatch, 401 for a bad token;
 *   * a real database failure is 503.
 * Kafka is a recorder (no request may reach development Kafka).
 */

const env = {
  host: process.env.INGEST_BINDING_RLS_HOST,
  port: process.env.INGEST_BINDING_RLS_PORT,
  database: process.env.INGEST_BINDING_RLS_DATABASE,
  user: process.env.INGEST_BINDING_RLS_USER,
  password: process.env.INGEST_BINDING_RLS_PASSWORD,
  defects: process.env.INGEST_S5_DEFECT_ROLES,
  ownerPassword: process.env.INGEST_S5_OWNER_PASSWORD,
};
const configured = [env.host, env.port, env.database, env.user, env.password, env.defects, env.ownerPassword]
  .every((v) => typeof v === 'string' && v.length > 0);

const ISSUER = 'orqentra-iam-s5a-integration';
const ORG_A = 'f0e10000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0e20000-0000-4000-8000-0000000000b2';
const A_ODOO = 'f0e1c000-0000-4000-8000-0000000000a1';
const A_OFF = 'f0e1c000-0000-4000-8000-0000000000a3';
const B_ODOO = 'f0e2c000-0000-4000-8000-0000000000b1';
const MISSING = 'f0e9c000-0000-4000-8000-0000000000ff';

const suite = configured ? describe : describe.skip;

suite('S5a mounted ingest — real PostgreSQL as orqentra_ingest', () => {
  let privateKey: KeyObject;
  let publicPem: string;

  const ingestEnv = (): NodeJS.ProcessEnv => ({
    JWT_PUBLIC_KEY: publicPem.replace(/\n/g, '\\n'),
    JWT_ISSUER: ISSUER,
    POSTGRES_HOST: env.host,
    POSTGRES_PORT: env.port,
    POSTGRES_DB: env.database,
    POSTGRES_USER: env.user,
    POSTGRES_PASSWORD: env.password,
  });

  const token = (org = ORG_A) => jwtSign(
    { sub: 'orqentra-api-connector-dispatch', org, token_use: 'service', scope: 'events:publish', jti: randomUUID() },
    privateKey, { algorithm: 'RS256', expiresIn: 300, audience: 'orqentra-ingest', issuer: ISSUER },
  );

  beforeAll(() => {
    expect(env.database).toBe('orqentra_ingest_rls_test');
    expect(env.user).toBe('orqentra_ingest');
    const pair = generateKeyPairSync('rsa', { modulusLength: 2048 });
    privateKey = pair.privateKey;
    publicPem = pair.publicKey.export({ type: 'spki', format: 'pem' }).toString();
    process.env.LOG_LEVEL = 'silent';
  });

  // ── The production startup path ─────────────────────────────────────────────────────────────────

  it('prepareIngestRuntime accepts the approved direct login (posture verified by PostgreSQL itself)', async () => {
    const runtime = await prepareIngestRuntime(ingestEnv());
    try {
      const { rows } = await runtime.pool.query('SELECT session_user::text AS s, current_user::text AS c');
      expect(rows[0]).toEqual({ s: 'orqentra_ingest', c: 'orqentra_ingest' });
    } finally {
      await runtime.pool.end();
    }
  });

  const defectRoles = () => Object.fromEntries(
    (env.defects ?? '').split(';').filter(Boolean).map((pair) => pair.split('=') as [string, string]),
  );

  it.each([
    ['orqentra_ingest_s5_bad_super', 'NOSUPERUSER'],
    ['orqentra_ingest_s5_bad_bypass', 'NOBYPASSRLS'],
    ['orqentra_ingest_s5_bad_inherit', 'NOINHERIT'],
    ['orqentra_ingest_s5_bad_inherit', 'no role memberships'],
    ['orqentra_ingest_s5_bad_writer', 'no write on connectors'],
    ['orqentra_ingest_s5_bad_owner', 'owns nothing'],
  ])('the posture check REFUSES the real defective role %s (%s)', async (role, property) => {
    const password = defectRoles()[role];
    expect(password).toBeTruthy();
    const pool = new Pool({ host: env.host, port: Number(env.port), database: env.database, user: role, password, max: 1 });
    try {
      const error = await assertBindingDatabasePosture(pool).then(() => undefined, (e: unknown) => e as Error);
      expect(error).toBeInstanceOf(IngestStartupError);
      expect(error?.message).toContain(property);
    } finally {
      await pool.end();
    }
  });

  it('the posture check REFUSES a privileged login that SET ROLEs to orqentra_ingest', async () => {
    const pool = new Pool({ host: env.host, port: Number(env.port), database: env.database, user: 'orqentra_dev', password: env.ownerPassword, max: 1 });
    const client = await pool.connect();
    try {
      await client.query('SET ROLE orqentra_ingest');
      const { rows } = await client.query('SELECT current_user::text AS c');
      expect(rows[0].c).toBe('orqentra_ingest'); // anti-vacuity: current_user alone would pass
      const error = await assertBindingDatabasePosture(client).then(() => undefined, (e: unknown) => e as Error);
      expect(error).toBeInstanceOf(IngestStartupError);
      expect(error?.message).toContain('session_user');
    } finally {
      client.release();
      await pool.end();
    }
  });

  // ── The mounted application over the real pool ─────────────────────────────────────────────────

  describe('HTTP over the real binding', () => {
    let app: INestApplication;
    let baseUrl: string;
    let runtime: IngestRuntime;
    const publish = jest.fn<Promise<void>, [KafkaPublishOptions]>();

    beforeAll(async () => {
      runtime = await prepareIngestRuntime(ingestEnv());
      app = await boot(runtime, publish);
      baseUrl = urlOf(app);
    });

    afterAll(async () => {
      await app?.close();
    });

    beforeEach(() => {
      publish.mockReset();
      publish.mockResolvedValue(undefined);
    });

    const post = async (auth: string | undefined, body: Record<string, unknown>) => {
      const res = await fetch(`${baseUrl}/v1/events`, {
        method: 'POST',
        headers: { 'content-type': 'application/json', ...(auth ? { authorization: auth } : {}) },
        body: JSON.stringify(body),
      });
      return { status: res.status, text: await res.text() };
    };
    const body = (overrides: Record<string, unknown> = {}) => ({
      organization_id: ORG_A, connector_id: A_ODOO, event_time: '2026-09-28T10:00:00.000Z',
      source_category: 'erp', source_system: 'odoo', source_raw: 'sale.order', payload: { id: 1 }, ...overrides,
    });

    it('own tenant, enabled connector, exact source → 202 and one Kafka record', async () => {
      const res = await post(`Bearer ${token()}`, body());
      expect(res.status).toBe(202);
      expect(publish).toHaveBeenCalledTimes(1);
      expect(publish.mock.calls[0][0].headers.organization_id).toBe(ORG_A);
    });

    it('another tenant (B) binds its own connector under its own token', async () => {
      const res = await post(`Bearer ${token(ORG_B)}`, body({ organization_id: ORG_B, connector_id: B_ODOO }));
      expect(res.status).toBe(202);
    });

    it('a FOREIGN connector and a MISSING one are byte-identical 403s under real RLS', async () => {
      const foreign = await post(`Bearer ${token()}`, body({ connector_id: B_ODOO }));
      const missing = await post(`Bearer ${token()}`, body({ connector_id: MISSING }));
      expect(foreign).toEqual({ status: 403, text: '{"statusCode":403,"message":"Forbidden"}' });
      expect(missing).toEqual(foreign);
      expect(publish).not.toHaveBeenCalled();
    });

    it.each([
      ['a disabled connector', { connector_id: A_OFF }],
      ['a persisted source_system mismatch', { source_system: 'dynamics365_business_central' }],
      ['a body organization that is not the token organization', { organization_id: ORG_B, connector_id: B_ODOO }],
    ])('%s → 403, no Kafka', async (_label, overrides) => {
      const res = await post(`Bearer ${token()}`, body(overrides));
      expect(res.status).toBe(403);
      expect(publish).not.toHaveBeenCalled();
    });

    it('a bad token → 401 before any database work', async () => {
      const res = await post(`Bearer ${token()}x`, body());
      expect(res).toEqual({ status: 401, text: '{"statusCode":401,"message":"Unauthorized"}' });
      expect(publish).not.toHaveBeenCalled();
    });
  });

  it('a real database failure during binding → 503, never an authorization answer', async () => {
    const config = (await prepareIngestRuntime(ingestEnv()));
    await config.pool.end();
    const brokenPool = createBindingPool({ ...config.config.database, password: `${env.password}-wrong` });
    const publish = jest.fn<Promise<void>, [KafkaPublishOptions]>().mockResolvedValue(undefined);
    const app = await boot({ config: config.config, pool: brokenPool }, publish);
    try {
      const res = await fetch(`${urlOf(app)}/v1/events`, {
        method: 'POST',
        headers: { 'content-type': 'application/json', authorization: `Bearer ${token()}` },
        body: JSON.stringify({
          organization_id: ORG_A, connector_id: A_ODOO, event_time: '2026-09-28T10:00:00.000Z',
          source_category: 'erp', source_system: 'odoo', source_raw: 'sale.order', payload: {},
        }),
      });
      expect(res.status).toBe(503);
      expect(await res.text()).toBe('{"statusCode":503,"message":"Service Unavailable"}');
      expect(publish).not.toHaveBeenCalled();
    } finally {
      await app.close();
    }
  });
});

async function boot(runtime: IngestRuntime, publish: jest.Mock): Promise<INestApplication> {
  const moduleRef = await Test.createTestingModule({ imports: [AppModule.forRoot(runtime)] })
    .overrideProvider(KafkaProducerService)
    .useValue({ publish, isConnected: () => true, getLastAcceptedAt: () => null, onModuleInit: async () => undefined, onModuleDestroy: async () => undefined })
    .compile();
  const app = moduleRef.createNestApplication({ logger: false });
  configureIngestApp(app);
  await app.listen(0, '127.0.0.1');
  return app;
}

function urlOf(app: INestApplication): string {
  return `http://127.0.0.1:${(app.getHttpServer().address() as { port: number }).port}`;
}
