import 'reflect-metadata';
import { generateKeyPairSync, KeyObject, randomUUID } from 'node:crypto';
import { connect } from 'node:net';
import { INestApplication, Logger } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { sign as jwtSign } from 'jsonwebtoken';
import type { Pool } from 'pg';
import { AppModule } from '../app.module';
import { configureIngestApp } from '../bootstrap';
import type { IngestConfig } from '../config/ingest-env';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { BoundConnectorRow, ConnectorBinder, ConnectorBindingLookup } from '../auth/connector-binding';
import { CONNECTOR_BINDER } from '../auth/ingest-auth.module';
import { RAW_EVENT_TYPE_FENCE_HEADER } from './event-type-fence';

/**
 * RUNTIME EVENT-TYPE H1c-F4 — THE MOUNTED FENCE, over real HTTP (raw sockets, so duplicate and differently cased
 * header lines reach Node's parser exactly as sent), the REAL AppModule, guard, ValidationPipe, binder and
 * controller. Two seams: the binder's lookup is an in-memory table (the real PostgreSQL/RLS read is proved as
 * orqentra_ingest by scripts/test-ingest-fence-harness.ps1), and Kafka is a recorder with an optional barrier.
 */

const ISSUER = 'orqentra-iam-fence-test';
const ORG_A = 'f0f10000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0f20000-0000-4000-8000-0000000000b2';
const CONN_A = 'f0f1c000-0000-4000-8000-0000000000a1';
const CONN_OFF = 'f0f1c000-0000-4000-8000-0000000000a3';
const CONN_BIG = 'f0f1c000-0000-4000-8000-0000000000a4';
const CONN_MAX = 'f0f1c000-0000-4000-8000-0000000000a5';
const CONN_FOREIGN = 'f0f2c000-0000-4000-8000-0000000000b1';
const CONN_MISSING = 'f0f9c000-0000-4000-8000-0000000000ff';

/** Canary generations: unmistakable digits that must never appear in a response or a log. */
const CANARY_CURRENT = '8675309001';
const CANARY_REQUEST = '8675309002';

class TableLookup implements ConnectorBindingLookup {
  readonly calls: Array<[string, string]> = [];
  failWith?: Error;
  readonly rows = new Map<string, BoundConnectorRow>();

  reset() {
    this.calls.length = 0;
    this.failWith = undefined;
    this.rows.clear();
    this.rows.set(`${ORG_A}/${CONN_A}`, { enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '2' });
    this.rows.set(`${ORG_A}/${CONN_OFF}`, { enabled: false, sourceSystem: 'odoo', eventTypeFenceGeneration: '2' });
    this.rows.set(`${ORG_A}/${CONN_BIG}`, { enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '9007199254740993' });
    this.rows.set(`${ORG_A}/${CONN_MAX}`, { enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '9223372036854775807' });
    this.rows.set(`${ORG_B}/${CONN_FOREIGN}`, { enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '5' });
  }

  async findConnector(organizationId: string, connectorId: string) {
    this.calls.push([organizationId, connectorId]);
    if (this.failWith) throw this.failWith;
    return this.rows.get(`${organizationId}/${connectorId}`) ?? null;
  }

  setGeneration(connectorId: string, generation: string) {
    const key = `${ORG_A}/${connectorId}`;
    this.rows.set(key, { ...this.rows.get(key)!, eventTypeFenceGeneration: generation });
  }
}

function eventBody(overrides: Record<string, unknown> = {}) {
  return {
    organization_id: ORG_A, connector_id: CONN_A, event_time: '2026-10-01T10:00:00.000Z',
    source_category: 'erp', source_system: 'odoo', source_raw: 'sale.order', payload: { id: 1 },
    ...overrides,
  };
}

describe('H1c-F4 — the mounted event-type fence', () => {
  let app: INestApplication;
  let port: number;
  let privateKey: KeyObject;
  const publish = jest.fn<Promise<void>, [KafkaPublishOptions]>();
  const lookup = new TableLookup();
  const logged: string[] = [];

  const token = (org = ORG_A) => jwtSign(
    { sub: 'orqentra-api-connector-dispatch', org, token_use: 'service', scope: 'events:publish', jti: randomUUID() },
    privateKey, { algorithm: 'RS256', expiresIn: 300, audience: 'orqentra-ingest', issuer: ISSUER },
  );

  beforeAll(async () => {
    const pair = generateKeyPairSync('rsa', { modulusLength: 2048 });
    privateKey = pair.privateKey;
    process.env.LOG_LEVEL = 'silent';
    const config: IngestConfig = {
      jwtPublicKeyPem: pair.publicKey.export({ type: 'spki', format: 'pem' }).toString(), jwtIssuer: ISSUER,
      database: { host: '127.0.0.1', port: 1, database: 'never', user: 'orqentra_ingest', password: 'never' },
    };
    const moduleRef = await Test.createTestingModule({
      imports: [AppModule.forRoot({ config, pool: { end: async () => undefined } as unknown as Pool })],
    })
      .overrideProvider(KafkaProducerService)
      .useValue({ publish, isConnected: () => true, getLastAcceptedAt: () => null, onModuleInit: async () => undefined, onModuleDestroy: async () => undefined })
      .overrideProvider(CONNECTOR_BINDER)
      .useValue(new ConnectorBinder(lookup))
      .compile();
    app = moduleRef.createNestApplication({ logger: false });
    configureIngestApp(app);
    await app.listen(0, '127.0.0.1');
    port = (app.getHttpServer().address() as { port: number }).port;

    for (const level of ['log', 'warn', 'error', 'debug', 'verbose'] as const) {
      jest.spyOn(Logger.prototype, level).mockImplementation((...args: unknown[]) => { logged.push(JSON.stringify(args)); });
    }
  });

  afterAll(async () => {
    jest.restoreAllMocks();
    await app?.close();
  });

  beforeEach(() => {
    publish.mockReset();
    publish.mockResolvedValue(undefined);
    lookup.reset();
    logged.length = 0;
  });

  /** One raw HTTP/1.1 POST; `fenceLines` are written verbatim (none, one, duplicates, any case). */
  function post(fenceLines: string[], opts: { authorization?: string | null; body?: Record<string, unknown> } = {}) {
    const json = JSON.stringify(opts.body ?? eventBody());
    const authorization = opts.authorization === undefined ? `Bearer ${token()}` : opts.authorization;
    const lines = [
      'POST /v1/events HTTP/1.1', `Host: 127.0.0.1:${port}`, 'Content-Type: application/json',
      `Content-Length: ${Buffer.byteLength(json)}`, 'Connection: close', 'X-Request-Id: req-fence-1',
      ...(authorization === null ? [] : [`Authorization: ${authorization}`]),
      ...fenceLines,
    ];
    return new Promise<{ status: number; text: string }>((resolve, reject) => {
      const socket = connect(port, '127.0.0.1', () => socket.end(`${lines.join('\r\n')}\r\n\r\n${json}`));
      const chunks: Buffer[] = [];
      socket.on('data', (c: Buffer) => chunks.push(c));
      socket.on('error', reject);
      socket.on('close', () => {
        const response = Buffer.concat(chunks).toString('utf8');
        resolve({ status: Number(response.split(' ')[1]), text: response.slice(response.indexOf('\r\n\r\n') + 4) });
      });
    });
  }

  const fence = (value: string) => [`X-Orqentra-Event-Type-Fence: ${value}`];
  const REJECTED = JSON.stringify({ statusCode: 409, message: 'Conflict', error: 'event_type_fence_rejected' });

  // ── Outcomes ─────────────────────────────────────────────────────────────────────────────────────

  it('current generation → 202, ONE publish, stamped with exactly the verified generation', async () => {
    const res = await post(fence('2'));
    expect(res.status).toBe(202);
    expect(publish).toHaveBeenCalledTimes(1);
    const headers = publish.mock.calls[0][0].headers;
    expect(headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe('2');
    expect(Object.keys(headers).sort()).toEqual(
      ['event_id', 'event_type_fence_generation', 'organization_id', 'produced_at', 'request_id', 'schema_version', 'service_name']);
    expect(lookup.calls).toHaveLength(1);
  });

  it.each([
    ['stale', fence('1')],
    ['future', fence('3')],
    ['missing', []],
    ['malformed (leading zero)', fence('02')],
    ['malformed (sign)', fence('+2')],
    ['malformed (above BIGINT)', fence('9223372036854775808')],
    ['repeated (same case)', [...fence('2'), ...fence('2')]],
    ['repeated (different case)', ['x-orqentra-event-type-fence: 2', 'X-ORQENTRA-EVENT-TYPE-FENCE: 2']],
    ['repeated (proxy comma-joined)', fence('2, 2')],
  ])('%s → the ONE fixed 409, and Kafka is never called', async (_label, lines) => {
    const res = await post(lines);
    expect(res.status).toBe(409);
    expect(res.text).toBe(REJECTED);
    expect(publish).not.toHaveBeenCalled();
  });

  it('stale and future are byte-identical answers', async () => {
    const stale = await post(fence('1'));
    const future = await post(fence('3'));
    expect(stale).toEqual(future);
  });

  // ── BIGINT exactness ─────────────────────────────────────────────────────────────────────────────

  it.each([
    [CONN_BIG, '9007199254740993'],
    [CONN_MAX, '9223372036854775807'],
  ])('a generation above Number.MAX_SAFE_INTEGER survives HTTP → comparison → Kafka exactly (%s)', async (connector, generation) => {
    const res = await post(fence(generation), { body: eventBody({ connector_id: connector }) });
    expect(res.status).toBe(202);
    expect(publish.mock.calls[0][0].headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe(generation);
  });

  it('a value Number would round to the persisted one is still a mismatch', async () => {
    const res = await post(fence('9007199254740992'), { body: eventBody({ connector_id: CONN_BIG }) });
    expect(res.status).toBe(409);
    expect(publish).not.toHaveBeenCalled();
  });

  // ── Security ordering: the fence never outranks authentication or binding ────────────────────────

  it.each([
    ['invalid authentication + bad fence', { authorization: 'Bearer garbage' }, fence('99'), 401],
    ['no authentication + no fence', { authorization: null }, [], 401],
    ['foreign connector + bad fence', { body: eventBody({ connector_id: CONN_FOREIGN }) }, fence('99'), 403],
    ['foreign connector + its REAL generation', { body: eventBody({ connector_id: CONN_FOREIGN }) }, fence('5'), 403],
    ['missing connector + any fence', { body: eventBody({ connector_id: CONN_MISSING }) }, fence('2'), 403],
    ['source mismatch + current fence', { body: eventBody({ source_system: 'dynamics365_business_central' }) }, fence('2'), 403],
    ['disabled connector + current fence', { body: eventBody({ connector_id: CONN_OFF }) }, fence('2'), 403],
    ['organization mismatch + current fence', { body: eventBody({ organization_id: ORG_B }) }, fence('2'), 403],
    ['malformed connector id + bad fence', { body: eventBody({ connector_id: 'nope' }) }, fence('x'), 400],
  ])('%s → the EXISTING answer (%s), never a fence answer', async (_label, opts, lines, status) => {
    const res = await post(lines, opts as never);
    expect(res.status).toBe(status);
    expect(res.text).not.toContain('event_type_fence');
    expect(publish).not.toHaveBeenCalled();
  });

  it('a foreign connector is indistinguishable from a missing one, whatever fence is guessed', async () => {
    const answers = await Promise.all([
      post(fence('5'), { body: eventBody({ connector_id: CONN_FOREIGN }) }),
      post(fence('6'), { body: eventBody({ connector_id: CONN_FOREIGN }) }),
      post([], { body: eventBody({ connector_id: CONN_FOREIGN }) }),
      post(fence('5'), { body: eventBody({ connector_id: CONN_MISSING }) }),
    ]);
    expect(new Set(answers.map((a) => `${a.status}|${a.text}`)).size).toBe(1);
  });

  it('a database failure is the existing 503 — never a 409, never a publish', async () => {
    lookup.failWith = new Error(`db down ${CANARY_CURRENT}`);
    const res = await post(fence('2'));
    expect(res.status).toBe(503);
    expect(res.text).not.toContain(CANARY_CURRENT);
    expect(publish).not.toHaveBeenCalled();
  });

  // ── The raw event: verified value only, body unchanged, no caller control ────────────────────────

  it('stamps the PERSISTED value, never a body-supplied one, and the body never carries the fence', async () => {
    const res = await post(fence('2'), { body: eventBody({ event_type_fence_generation: '999', fence: '999' }) });
    expect(res.status).toBe(202);
    const published = publish.mock.calls[0][0];
    expect(published.headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe('2');
    expect(JSON.stringify(published.value)).not.toMatch(/fence|999/);
  });

  it('the event body is byte-identical whatever the generation (1 or BIGINT max)', async () => {
    lookup.setGeneration(CONN_A, '1');
    await post(fence('1'));
    lookup.setGeneration(CONN_A, '9223372036854775807');
    await post(fence('9223372036854775807'));
    const strip = (v: unknown) => {
      const { event_id: _e, processing_time: _p, arrival_lag_sec: _a, ...rest } = v as Record<string, unknown>;
      return JSON.stringify(rest);
    };
    expect(publish).toHaveBeenCalledTimes(2);
    expect(strip(publish.mock.calls[0][0].value)).toBe(strip(publish.mock.calls[1][0].value));
    expect(publish.mock.calls.map((c) => c[0].headers[RAW_EVENT_TYPE_FENCE_HEADER])).toEqual(['1', '9223372036854775807']);
  });

  // ── Verify → narrow → publish: the verified generation is published, nothing re-reads ─────────────

  it('a narrowing committed AFTER verification and BEFORE publish does not change the published generation', async () => {
    let release!: () => void;
    let entered!: () => void;
    const atBarrier = new Promise<void>((r) => { entered = r; });
    publish.mockImplementationOnce(() => { entered(); return new Promise<void>((r) => { release = r; }); });

    const inFlight = post(fence('2'));
    await atBarrier;                       // verified at G2, paused before Kafka resolves
    lookup.setGeneration(CONN_A, '3');     // the declaration advances meanwhile
    release();
    const res = await inFlight;

    expect(res.status).toBe(202);
    expect(publish.mock.calls[0][0].headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe('2');
    expect(lookup.calls).toHaveLength(1);  // one generation read for that event

    const after = await post(fence('2'));  // the same, now superseded, fence
    expect(after.status).toBe(409);
    expect(publish).toHaveBeenCalledTimes(1);

    const current = await post(fence('3'));
    expect(current.status).toBe(202);
    expect(publish.mock.calls[1][0].headers[RAW_EVENT_TYPE_FENCE_HEADER]).toBe('3');
  });

  it('a Kafka failure after a valid fence keeps the existing failure answer — never 409', async () => {
    publish.mockRejectedValueOnce(new Error('broker down'));
    const res = await post(fence('2'));
    expect(res.status).not.toBe(409);
    expect(res.status).toBeGreaterThanOrEqual(500);
  });

  it('a retry of the same request is accepted while current, refused once superseded', async () => {
    expect((await post(fence('2'))).status).toBe(202);
    expect((await post(fence('2'))).status).toBe(202);
    lookup.setGeneration(CONN_A, '3');
    expect((await post(fence('2'))).status).toBe(409);
    expect(publish).toHaveBeenCalledTimes(2);
  });

  // ── Canaries: no response and no log ever carries a generation ───────────────────────────────────

  it('neither the requested nor the current generation appears in any response or log line', async () => {
    lookup.setGeneration(CONN_A, CANARY_CURRENT);
    const answers = [
      await post(fence(CANARY_REQUEST)),
      await post([...fence(CANARY_REQUEST), ...fence(CANARY_CURRENT)]),
      await post(fence(`${CANARY_REQUEST}x`)),
      await post(fence(CANARY_REQUEST), { body: eventBody({ source_system: 'CANARYsource77' }) }),
      await post(fence(CANARY_CURRENT)),
    ];
    for (const a of answers) {
      expect(a.text).not.toContain(CANARY_CURRENT);
      expect(a.text).not.toContain(CANARY_REQUEST);
      expect(a.text).not.toContain('CANARYsource77');
    }
    const logs = logged.join('\n');
    expect(logs).toContain('Event-type fence rejected');
    expect(logs).not.toContain(CANARY_CURRENT);
    expect(logs).not.toContain(CANARY_REQUEST);
    expect(logs).toMatch(/"category\\?":\\?"(mismatch|repeated|malformed)/);
  });
});
