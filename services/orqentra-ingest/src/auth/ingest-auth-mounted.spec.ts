import 'reflect-metadata';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { connect } from 'node:net';
import { join, relative, sep } from 'node:path';
import { createHmac, generateKeyPairSync, KeyObject, randomUUID, sign as cryptoSign } from 'node:crypto';
import { INestApplication, Logger } from '@nestjs/common';
import { GUARDS_METADATA } from '@nestjs/common/constants';
import { ModulesContainer } from '@nestjs/core';
import { Test } from '@nestjs/testing';
import { sign as jwtSign } from 'jsonwebtoken';
import type { Pool } from 'pg';
import { AppModule } from '../app.module';
import { configureIngestApp } from '../bootstrap';
import type { IngestConfig } from '../config/ingest-env';
import { EventsController } from '../events/events.controller';
import { HealthController } from '../health/health.controller';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { BoundConnectorRow, ConnectorBinder, ConnectorBindingLookup } from './connector-binding';
import { CONNECTOR_BINDER } from './ingest-auth.module';
import { ServiceTokenGuard, verifiedPrincipalOf } from './service-token.guard';

/**
 * ITEM 12, S5a — S3a AND S3b ARE MOUNTED, ON POST /v1/events ONLY, AND FAIL CLOSED.
 *
 * This file was service-token-unmounted.spec.ts (S3a/S3b) and is INVERTED, not deleted: where it pinned that
 * an unauthenticated POST was accepted, it now pins that one is refused — while /health and /health/ready
 * stay anonymous.
 *
 * The composed application is the REAL AppModule.forRoot with the real guard, the real S3a verifier and the
 * real S3b ConnectorBinder. Two seams only: the binder's LOOKUP is a recording in-memory table (the real
 * PostgreSQL/RLS lookup is proved as orqentra_ingest in the disposable harness), and Kafka is a recorder.
 */

const ISSUER = 'orqentra-iam-mounted-test';
const ORG_A = 'f0e10000-0000-4000-8000-0000000000a1';
const ORG_B = 'f0e20000-0000-4000-8000-0000000000b2';
const CONN_A = 'f0e1c000-0000-4000-8000-0000000000a1';
const CONN_OFF = 'f0e1c000-0000-4000-8000-0000000000a3';
const CONN_FOREIGN = 'f0e2c000-0000-4000-8000-0000000000b1';
const CONN_MISSING = 'f0e9c000-0000-4000-8000-0000000000ff';

const CANARY_ORG = 'aaaaaaaa-0000-4000-8000-00000000cafe';
const CANARY_SOURCE = 'CANARYsource83b1';

let iamPrivate: KeyObject;
let otherPrivate: KeyObject;
let publicPem: string;

const b64 = (text: string) => Buffer.from(text, 'utf8').toString('base64url');

function claims(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  const now = Math.floor(Date.now() / 1000);
  return {
    sub: 'orqentra-api-connector-dispatch', org: ORG_A, token_use: 'service', scope: 'events:publish',
    jti: randomUUID(), iat: now - 5, exp: now + 295, aud: 'orqentra-ingest', iss: ISSUER, ...overrides,
  };
}

function raw(payload: Record<string, unknown>, header = { alg: 'RS256', typ: 'JWT' }, key: KeyObject | 'none' | 'hs' = iamPrivate): string {
  const input = `${b64(JSON.stringify(header))}.${b64(JSON.stringify(payload))}`;
  if (key === 'none') return `${input}.`;
  if (key === 'hs') return `${input}.${createHmac('sha256', publicPem).update(input).digest('base64url')}`;
  return `${input}.${cryptoSign('sha256', Buffer.from(input), key).toString('base64url')}`;
}

const serviceToken = (org = ORG_A) => raw(claims({ org }));

/** In-memory persisted connectors, keyed by the organization the lookup is scoped to. */
class TableLookup implements ConnectorBindingLookup {
  readonly calls: Array<[string, string]> = [];
  failWith?: Error;
  private readonly rows = new Map<string, BoundConnectorRow>([
    // H1c-F4: every persisted row carries its current fence generation; requests below send the matching one.
    [`${ORG_A}/${CONN_A}`, { enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' }],
    [`${ORG_A}/${CONN_OFF}`, { enabled: false, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' }],
    [`${ORG_B}/${CONN_FOREIGN}`, { enabled: true, sourceSystem: 'odoo', eventTypeFenceGeneration: '7' }],
  ]);

  async findConnector(organizationId: string, connectorId: string) {
    this.calls.push([organizationId, connectorId]);
    if (this.failWith) throw this.failWith;
    return this.rows.get(`${organizationId}/${connectorId}`) ?? null;
  }
}

function eventBody(overrides: Record<string, unknown> = {}) {
  return {
    organization_id: ORG_A, connector_id: CONN_A, event_time: '2026-09-28T10:00:00.000Z',
    source_category: 'erp', source_system: 'odoo', source_raw: 'sale.order', payload: { id: 1 },
    ...overrides,
  };
}

describe('S5a — composition: authentication is route-local', () => {
  it('guards POST /v1/events with ServiceTokenGuard and nothing else', () => {
    expect(Reflect.getMetadata(GUARDS_METADATA, EventsController.prototype.ingest)).toEqual([ServiceTokenGuard]);
    expect(Reflect.getMetadata(GUARDS_METADATA, EventsController)).toBeUndefined();
    for (const name of Object.getOwnPropertyNames(HealthController.prototype)) {
      expect(Reflect.getMetadata(GUARDS_METADATA, (HealthController.prototype as never)[name])).toBeUndefined();
    }
    expect(Reflect.getMetadata(GUARDS_METADATA, HealthController)).toBeUndefined();
  });

  it('only the events controller applies the guard; the Kafka producer and service hold no auth', () => {
    const src = join(__dirname, '..');
    const files = (function walk(dir: string): string[] {
      return readdirSync(dir).flatMap((n) => {
        const p = join(dir, n);
        return statSync(p).isDirectory() ? walk(p) : n.endsWith('.ts') && !n.endsWith('.spec.ts') ? [p] : [];
      });
    })(src);
    const rel = (p: string) => relative(src, p).split(sep).join('/');
    expect(files.map(rel)).toEqual(expect.arrayContaining(['main.ts', 'events/events.controller.ts', 'health/health.controller.ts']));

    const usingGuard = files.filter((f) => /UseGuards\(\s*ServiceTokenGuard/.test(readFileSync(f, 'utf8'))).map(rel);
    expect(usingGuard).toEqual(['events/events.controller.ts']);
    for (const f of files.filter((p) => /kafka\/|events\.service\.ts$|health\//.test(rel(p)))) {
      expect(readFileSync(f, 'utf8')).not.toMatch(/service-token\.guard|ServiceTokenVerifier|authorization/i);
    }
  });

  it('the verified principal can only come from the guard — never from a request, a body or a claim', () => {
    const plain = { headers: { authorization: `Bearer ${'x'}` }, body: eventBody(), principal: { organizationId: ORG_A } };
    expect(() => verifiedPrincipalOf(plain)).toThrow();
    expect(() => verifiedPrincipalOf({ [Symbol('orqentra-ingest.verified-service-principal')]: { organizationId: ORG_A } })).toThrow();
  });
});

describe('S5a — the mounted application', () => {
  let app: INestApplication;
  let baseUrl: string;
  const publish = jest.fn<Promise<void>, [KafkaPublishOptions]>();
  const lookup = new TableLookup();
  const stdout: string[] = [];
  let restoreStdout: () => void;

  beforeAll(async () => {
    const iam = generateKeyPairSync('rsa', { modulusLength: 2048 });
    iamPrivate = iam.privateKey;
    publicPem = iam.publicKey.export({ type: 'spki', format: 'pem' }).toString();
    otherPrivate = generateKeyPairSync('rsa', { modulusLength: 2048 }).privateKey;

    process.env.LOG_LEVEL = 'silent';
    const config: IngestConfig = {
      jwtPublicKeyPem: publicPem, jwtIssuer: ISSUER,
      database: { host: '127.0.0.1', port: 1, database: 'never', user: 'orqentra_ingest', password: 'never' },
    };
    const pool = { end: async () => undefined } as unknown as Pool;

    const moduleRef = await Test.createTestingModule({ imports: [AppModule.forRoot({ config, pool })] })
      .overrideProvider(KafkaProducerService)
      .useValue({ publish, isConnected: () => true, getLastAcceptedAt: () => null, onModuleInit: async () => undefined, onModuleDestroy: async () => undefined })
      .overrideProvider(CONNECTOR_BINDER)
      .useValue(new ConnectorBinder(lookup))
      .compile();

    app = moduleRef.createNestApplication();
    configureIngestApp(app);
    await app.listen(0, '127.0.0.1');
    baseUrl = `http://127.0.0.1:${(app.getHttpServer().address() as { port: number }).port}`;

    const original = process.stdout.write.bind(process.stdout);
    process.stdout.write = ((chunk: unknown, ...rest: unknown[]) => {
      stdout.push(String(chunk));
      return original(chunk as never, ...(rest as never[]));
    }) as typeof process.stdout.write;
    restoreStdout = () => { process.stdout.write = original; };
  });

  afterAll(async () => {
    restoreStdout?.();
    await app?.close();
  });

  beforeEach(() => {
    publish.mockReset();
    publish.mockResolvedValue(undefined);
    lookup.calls.length = 0;
    lookup.failWith = undefined;
  });

  async function post(authorization: string | undefined, body: Record<string, unknown> = eventBody()) {
    const headers: Record<string, string> = { 'content-type': 'application/json', 'x-orqentra-event-type-fence': '7' };
    if (authorization !== undefined) headers.authorization = authorization;
    const res = await fetch(`${baseUrl}/v1/events`, { method: 'POST', headers, body: JSON.stringify(body) });
    return { status: res.status, text: await res.text(), wwwAuthenticate: res.headers.get('www-authenticate') };
  }

  // ── Health stays anonymous ──────────────────────────────────────────────────────────────────────

  it.each(['/health', '/health/ready'])('%s answers without any credential', async (path) => {
    const plain = await fetch(`${baseUrl}${path}`);
    const garbage = await fetch(`${baseUrl}${path}`, { headers: { authorization: 'Bearer garbage' } });
    expect(plain.status).toBe(200);
    expect(garbage.status).toBe(200);
  });

  // ── Authentication: one indistinguishable 401 ───────────────────────────────────────────────────

  const authCases: Array<[string, () => string | undefined]> = [
    ['no Authorization', () => undefined],
    ['Basic scheme', () => 'Basic dXNlcjpwYXNz'],
    ['empty Bearer', () => 'Bearer'],
    ['Bearer with an empty token', () => 'Bearer '],
    ['lower-case scheme', () => `bearer ${serviceToken()}`],
    ['two spaces', () => `Bearer  ${serviceToken()}`],
    ['trailing text', () => `Bearer ${serviceToken()} extra`],
    ['malformed token', () => 'Bearer not.a.token'],
    ['alg none', () => `Bearer ${raw(claims(), { alg: 'none', typ: 'JWT' }, 'none')}`],
    ['HS256 keyed with the public PEM', () => `Bearer ${raw(claims(), { alg: 'HS256', typ: 'JWT' }, 'hs')}`],
    ['another RSA key', () => `Bearer ${raw(claims(), undefined, otherPrivate)}`],
    ['wrong issuer', () => `Bearer ${raw(claims({ iss: 'https://evil.example' }))}`],
    ['expired', () => `Bearer ${raw(claims({ exp: Math.floor(Date.now() / 1000) - 1 }))}`],
    ['not yet valid', () => `Bearer ${raw(claims({ nbf: Math.floor(Date.now() / 1000) + 600 }))}`],
    ['wrong audience', () => `Bearer ${raw(claims({ aud: 'orqentra-api' }))}`],
    ['audience array', () => `Bearer ${raw(claims({ aud: ['orqentra-ingest'] }))}`],
    ['a human IAM token', () => `Bearer ${jwtSign(
      { sub: randomUUID(), org: ORG_A, role: 'admin', token_use: 'user', jti: randomUUID() }, iamPrivate,
      { algorithm: 'RS256', expiresIn: 900, audience: ['orqentra-api', 'orqentra-iam'], issuer: ISSUER })}`],
    ['wrong scope', () => `Bearer ${raw(claims({ scope: 'events:read' }))}`],
    ['malformed token organization', () => `Bearer ${raw(claims({ org: ORG_A.toUpperCase() }))}`],
  ];

  it.each(authCases)('%s → the one generic 401, no binding, no Kafka', async (_label, header) => {
    const res = await post(header());

    expect(res.status).toBe(401);
    expect(res.text).toBe('{"statusCode":401,"message":"Unauthorized"}');
    expect(res.wwwAuthenticate).toBe('Bearer');
    expect(lookup.calls).toEqual([]);
    expect(publish).not.toHaveBeenCalled();
  });

  it('every authentication failure is byte-identical', async () => {
    const bodies = new Set<string>();
    for (const [, header] of authCases) bodies.add((await post(header())).text);
    expect([...bodies]).toEqual(['{"statusCode":401,"message":"Unauthorized"}']);
  });

  it('authentication comes BEFORE body validation', async () => {
    const res = await post(undefined, { nonsense: true });
    expect(res.status).toBe(401);
  });

  // ── Authenticated and bound ─────────────────────────────────────────────────────────────────────

  it('a real service token + own enabled connector + exact source → 202 and ONE publish with the binding identity', async () => {
    const res = await post(`Bearer ${serviceToken()}`);

    expect(res.status).toBe(202);
    expect(lookup.calls).toEqual([[ORG_A, CONN_A]]);
    expect(publish).toHaveBeenCalledTimes(1);
    const sent = publish.mock.calls[0][0];
    expect(sent.headers.organization_id).toBe(ORG_A);
    expect(sent.key).toBe(`${ORG_A}:${CONN_A}`);
    expect((sent.value as Record<string, unknown>).source_system).toBe('odoo');
    expect((sent.value as Record<string, unknown>).payload).toEqual({ id: 1 });
  });

  // ── Binding refusals ────────────────────────────────────────────────────────────────────────────

  it('body organization ≠ token organization → 403 with ZERO lookup', async () => {
    const res = await post(`Bearer ${serviceToken(ORG_A)}`, eventBody({ organization_id: ORG_B, connector_id: CONN_FOREIGN }));
    expect(res.status).toBe(403);
    expect(res.text).toBe('{"statusCode":403,"message":"Forbidden"}');
    expect(lookup.calls).toEqual([]);
    expect(publish).not.toHaveBeenCalled();
  });

  it('a FOREIGN connector and a MISSING connector are byte-identical 403s', async () => {
    const foreign = await post(`Bearer ${serviceToken()}`, eventBody({ connector_id: CONN_FOREIGN }));
    const missing = await post(`Bearer ${serviceToken()}`, eventBody({ connector_id: CONN_MISSING }));

    expect(foreign.status).toBe(403);
    expect(missing).toEqual(foreign);
    expect(lookup.calls).toEqual([[ORG_A, CONN_FOREIGN], [ORG_A, CONN_MISSING]]);
    expect(publish).not.toHaveBeenCalled();
  });

  it.each([
    ['a disabled connector', eventBody({ connector_id: CONN_OFF })],
    ['a different persisted source_system', eventBody({ source_system: 'dynamics365_business_central' })],
    ['a case variant of the source_system', eventBody({ source_system: 'Odoo' })],
  ])('%s → 403', async (_label, body) => {
    const res = await post(`Bearer ${serviceToken()}`, body);
    expect(res.status).toBe(403);
    expect(res.text).toBe('{"statusCode":403,"message":"Forbidden"}');
    expect(publish).not.toHaveBeenCalled();
  });

  it.each([
    ['upper case', CONN_A.toUpperCase()],
    ['not a uuid', 'not-a-uuid'],
    ['braces', `{${CONN_A}}`],
  ])('a malformed connector id (%s) → generic 400 with ZERO lookup', async (_label, connectorId) => {
    const res = await post(`Bearer ${serviceToken()}`, eventBody({ connector_id: connectorId }));
    expect(res.status).toBe(400);
    expect(res.text).toBe('{"statusCode":400,"message":"Bad Request"}');
    expect(lookup.calls).toEqual([]);
    expect(publish).not.toHaveBeenCalled();
  });

  it('an invalid DTO with a valid token → the existing 400, no binding, no Kafka', async () => {
    const res = await post(`Bearer ${serviceToken()}`, eventBody({ source_category: 'not-a-category' }));
    expect(res.status).toBe(400);
    expect(lookup.calls).toEqual([]);
    expect(publish).not.toHaveBeenCalled();
  });

  it('a binding database failure → 503, never an authorization answer', async () => {
    lookup.failWith = new Error('connection refused CANARYdb72 host=10.1.2.3 password=x');
    const res = await post(`Bearer ${serviceToken()}`);
    expect(res.status).toBe(503);
    expect(res.text).toBe('{"statusCode":503,"message":"Service Unavailable"}');
    expect(publish).not.toHaveBeenCalled();
  });

  it('a Kafka failure AFTER a successful binding keeps the existing 500 — never 401/403', async () => {
    publish.mockRejectedValueOnce(new Error('broker down'));
    const res = await post(`Bearer ${serviceToken()}`);
    expect(res.status).toBe(500);
    expect(lookup.calls).toHaveLength(1);
  });

  // ── Leakage ─────────────────────────────────────────────────────────────────────────────────────

  it('no token, rejected organization, connector, source system or database text reaches a response or a log', async () => {
    stdout.length = 0;
    const captured: string[] = [];
    const capture = (...args: unknown[]) => { captured.push(args.map((a) => (typeof a === 'string' ? a : JSON.stringify(a))).join(' ')); };
    const spies = (['log', 'warn', 'error', 'debug', 'verbose'] as const)
      .map((m) => jest.spyOn(Logger.prototype, m).mockImplementation(capture));
    const token = serviceToken();
    const responses: Array<{ text: string }> = [];
    try {
      responses.push(await post(`Bearer ${token}`, eventBody({ organization_id: CANARY_ORG })));
      responses.push(await post(`Bearer ${token}`, eventBody({ connector_id: CONN_MISSING })));
      responses.push(await post(`Bearer ${token}`, eventBody({ source_system: CANARY_SOURCE })));
      responses.push(await post(`Bearer ${token}x`));
      lookup.failWith = new Error('CANARYdb72');
      responses.push(await post(`Bearer ${token}`));
    } finally {
      spies.forEach((s) => s.mockRestore());
    }

    const logs = captured.join('\n') + '\n' + stdout.join('');
    const everything = responses.map((r) => r.text).join('\n') + '\n' + logs;
    expect(logs).toContain('refused'); // anti-vacuity: the closed categories WERE logged
    for (const canary of [token, CANARY_ORG, CONN_MISSING, CANARY_SOURCE, 'CANARYdb72']) {
      expect(everything).not.toContain(canary);
    }
  });

  // ── Request id: canonicalized through REAL Node/Express header parsing ──────────────────────────
  //
  // The raw request is written byte-for-byte on a socket so that header lines reach Node's parser exactly as
  // sent — fetch() would itself join two header values before they ever left the client.

  const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

  function rawPost(requestIdLines: string[], authorization?: string, body: Record<string, unknown> = eventBody()) {
    const { port } = new URL(baseUrl);
    const json = JSON.stringify(body);
    const lines = [
      'POST /v1/events HTTP/1.1', `Host: 127.0.0.1:${port}`, 'Content-Type: application/json',
      `Content-Length: ${Buffer.byteLength(json)}`, 'Connection: close', 'X-Orqentra-Event-Type-Fence: 7',
      ...(authorization === undefined ? [] : [`Authorization: ${authorization}`]),
      ...requestIdLines,
    ];
    return new Promise<{ status: number; text: string }>((resolve, reject) => {
      const socket = connect(Number(port), '127.0.0.1', () => socket.end(`${lines.join('\r\n')}\r\n\r\n${json}`));
      const chunks: Buffer[] = [];
      socket.on('data', (c: Buffer) => chunks.push(c));
      socket.on('error', reject);
      socket.on('close', () => {
        const response = Buffer.concat(chunks).toString('utf8');
        resolve({ status: Number(response.split(' ')[1]), text: response.slice(response.indexOf('\r\n\r\n') + 4) });
      });
    });
  }

  const publishedRequestId = () => {
    expect(publish).toHaveBeenCalledTimes(1);
    return publish.mock.calls[0][0].headers.request_id;
  };

  it('no X-Request-Id → 202 and the Kafka request_id is one minted UUID', async () => {
    const res = await rawPost([], `Bearer ${serviceToken()}`);
    expect(res.status).toBe(202);
    expect(publishedRequestId()).toMatch(UUID_V4);
  });

  it.each(['req_3f1d2c4e-1111-4222-8333-944455556666', 'My-Trace.ID:42'])(
    'a canonical X-Request-Id %s reaches Kafka VERBATIM — not trimmed, not case-folded',
    async (id) => {
      const res = await rawPost([`X-Request-Id: ${id}`], `Bearer ${serviceToken()}`);
      expect(res.status).toBe(202);
      expect(publishedRequestId()).toBe(id);
    },
  );

  it.each([
    ['empty', 'X-Request-Id:'],
    ['whitespace only', 'X-Request-Id:    '],
    ['129 characters', `X-Request-Id: ${'a'.repeat(129)}`],
    ['a tab inside', 'X-Request-Id: a\tb'],
  ])('%s X-Request-Id → 202 with a minted UUID, never the raw value', async (_label, line) => {
    const res = await rawPost([line], `Bearer ${serviceToken()}`);
    expect(res.status).toBe(202);
    const sent = publishedRequestId();
    expect(sent).toMatch(UUID_V4);
    expect(sent).not.toBe('');
  });

  it('TWO X-Request-Id headers (A, then B) → a minted UUID, NEVER the comma-joined "A, B" nor either value', async () => {
    const res = await rawPost(['X-Request-Id: A', 'X-Request-Id: B'], `Bearer ${serviceToken()}`);
    expect(res.status).toBe(202);
    const sent = publishedRequestId();
    expect(sent).toMatch(UUID_V4);
    expect(['A, B', 'A,B', 'A', 'B']).not.toContain(sent);
  });

  it('one operation id on several events stays the same id while each event keeps its own identity', async () => {
    const ids: unknown[] = [];
    for (const id of [1, 2, 3]) {
      publish.mockClear();
      const res = await rawPost(['X-Request-Id: op-R'], `Bearer ${serviceToken()}`, eventBody({ payload: { id } }));
      expect(res.status).toBe(202);
      expect(publishedRequestId()).toBe('op-R');
      ids.push(publish.mock.calls[0][0].headers.event_id);
    }
    expect(new Set(ids).size).toBe(3);
  });

  // ── Request id is inert: it never changes an authentication, binding or validation outcome ─────────

  it('an invalid or valid request id with NO credential → the same byte-identical 401, no binding, no Kafka', async () => {
    for (const lines of [[], ['X-Request-Id: A', 'X-Request-Id: B'], ['X-Request-Id:'], ['X-Request-Id: req-valid-1']]) {
      const res = await rawPost(lines);
      expect(res.status).toBe(401);
      expect(res.text).toBe('{"statusCode":401,"message":"Unauthorized"}');
    }
    expect(lookup.calls).toEqual([]);
    expect(publish).not.toHaveBeenCalled();
  });

  it('a request id cannot turn a binding refusal or a validation failure into anything else', async () => {
    const token = serviceToken();
    for (const lines of [[], ['X-Request-Id: req-valid-1'], ['X-Request-Id: A', 'X-Request-Id: B']]) {
      expect((await rawPost(lines, `Bearer ${token}`, eventBody({ connector_id: CONN_FOREIGN }))).status).toBe(403);
      expect((await rawPost(lines, `Bearer ${token}`, eventBody({ organization_id: ORG_B }))).status).toBe(403);
      expect((await rawPost(lines, `Bearer ${token}`, { nonsense: true })).status).toBe(400);
    }
    expect(publish).not.toHaveBeenCalled();
  });
});
