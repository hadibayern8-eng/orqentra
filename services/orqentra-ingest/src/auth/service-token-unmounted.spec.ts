import 'reflect-metadata';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative, sep } from 'node:path';
import { generateKeyPairSync } from 'node:crypto';
import { INestApplication, ValidationPipe } from '@nestjs/common';
import { GUARDS_METADATA, INTERCEPTORS_METADATA } from '@nestjs/common/constants';
import { ModulesContainer } from '@nestjs/core';
import { Test } from '@nestjs/testing';
import { sign as jwtSign } from 'jsonwebtoken';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { EventsController } from '../events/events.controller';
import { ServiceTokenVerifier } from './service-token-verifier';
import { ConnectorBinder } from './connector-binding';
import { PgConnectorBindingLookup } from './pg-connector-binding-lookup';

/**
 * Item 12, S3a and S3b are FOUNDATIONS: the verifier and the connector binder exist, and NOTHING on
 * the live request path uses either. S5 mounts them fail-closed. Until then these tests pin three
 * separate facts, because each can become false on its own:
 *
 *   1. no production file outside src/auth reaches the verifier, the binder, the JWT library or
 *      the PostgreSQL driver;
 *   2. the composed application registers no guard, interceptor, verifier, binder or lookup, and
 *      starts with NO JWT and NO PostgreSQL configuration at all;
 *   3. POST /v1/events behaves exactly as before — no token, a garbage token and a VALID service
 *      token for another organization are all accepted, because nothing reads the header.
 *
 * Fact 3 is written to be INVERTED by S5, not deleted: the day authentication is mounted, the
 * unauthenticated request must stop returning 202 and this test must change with it.
 */

const SRC_ROOT = join(__dirname, '..');

function productionSources(dir: string): string[] {
  const files: string[] = [];
  for (const name of readdirSync(dir)) {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) {
      files.push(...productionSources(path));
    } else if (name.endsWith('.ts') && !name.endsWith('.spec.ts')) {
      files.push(path);
    }
  }
  return files;
}

describe('S3a verifier is UNMOUNTED — source fence', () => {
  it('no production file outside src/auth imports the auth folder or jsonwebtoken', () => {
    const outside = productionSources(SRC_ROOT).filter(
      (file) => !relative(SRC_ROOT, file).startsWith(`auth${sep}`),
    );
    // Non-vacuity: the fence is actually looking at the live request path.
    const names = outside.map((f) => relative(SRC_ROOT, f).split(sep).join('/'));
    expect(names).toEqual(expect.arrayContaining([
      'main.ts',
      'app.module.ts',
      'events/events.controller.ts',
      'events/events.module.ts',
      'events/events.service.ts',
    ]));

    const offenders = outside.filter((file) => {
      const text = readFileSync(file, 'utf8');
      return /from\s+['"][^'"]*\/auth(\/|['"])/.test(text)
        || /require\(\s*['"][^'"]*\/auth(\/|['"])/.test(text)
        || /['"]jsonwebtoken['"]/.test(text)
        || /['"]pg['"]/.test(text)
        || /ServiceTokenVerifier|ConnectorBinder|PgConnectorBindingLookup/.test(text);
    });
    expect(offenders.map((f) => relative(SRC_ROOT, f))).toEqual([]);
  });
});

describe('S3a verifier is UNMOUNTED — composed application and request path', () => {
  const ORG = '00000000-0000-0000-0000-000000000001';
  let app: INestApplication;
  let baseUrl: string;
  const publish = jest.fn<Promise<void>, [KafkaPublishOptions]>();
  const savedEnv = { ...process.env };

  beforeAll(async () => {
    // Prove the service starts with NO verification material and NO database configuration:
    // nothing may require either before S5.
    for (const key of Object.keys(process.env)) {
      if (/JWT|ISSUER|PUBLIC_KEY|SERVICE_TOKEN|^PG|DATABASE|POSTGRES|INGEST_BINDING/i.test(key)) {
        delete process.env[key];
      }
    }
    process.env.LOG_LEVEL = 'silent';
    // Imported after the environment is set: LoggerModule.forRoot reads LOG_LEVEL at decoration.
    const { AppModule } = await import('../app.module');

    const moduleRef = await Test.createTestingModule({ imports: [AppModule] })
      .overrideProvider(KafkaProducerService)
      .useValue({
        publish,
        isConnected: () => true,
        getLastAcceptedAt: () => null,
        onModuleInit: async () => undefined,
        onModuleDestroy: async () => undefined,
      })
      .compile();

    app = moduleRef.createNestApplication({ logger: false });
    // The same global pipe main.ts installs, so the request path under test is the real one.
    app.useGlobalPipes(
      new ValidationPipe({ whitelist: true, forbidNonWhitelisted: false, transform: true, stopAtFirstError: false }),
    );
    await app.listen(0, '127.0.0.1');
    const address = app.getHttpServer().address() as { port: number };
    baseUrl = `http://127.0.0.1:${address.port}`;
  });

  afterAll(async () => {
    await app?.close();
    process.env = savedEnv;
  });

  beforeEach(() => {
    publish.mockReset();
    publish.mockResolvedValue(undefined);
  });

  it('registers no global guard or interceptor and no verifier instance', () => {
    const container = app.get(ModulesContainer);
    const tokens: string[] = [];
    let verifierInstances = 0;
    const s3Classes = [ServiceTokenVerifier, ConnectorBinder, PgConnectorBindingLookup];
    for (const moduleRef of container.values()) {
      for (const [token, wrapper] of moduleRef.providers) {
        tokens.push(typeof token === 'function' ? token.name : String(token));
        if (s3Classes.some((cls) => wrapper.metatype === cls || wrapper.instance instanceof cls)) {
          verifierInstances += 1;
        }
      }
    }
    expect(tokens.length).toBeGreaterThan(0);
    expect(tokens).toContain('EventsService');
    expect(tokens.filter((t) => /^APP_(GUARD|INTERCEPTOR)/.test(t))).toEqual([]);
    expect(verifierInstances).toBe(0);
  });

  it('puts no guard or interceptor on the ingest controller or its handler', () => {
    const handler = EventsController.prototype.ingest;
    expect(Reflect.getMetadata(GUARDS_METADATA, EventsController)).toBeUndefined();
    expect(Reflect.getMetadata(GUARDS_METADATA, handler)).toBeUndefined();
    expect(Reflect.getMetadata(INTERCEPTORS_METADATA, EventsController)).toBeUndefined();
    expect(Reflect.getMetadata(INTERCEPTORS_METADATA, handler)).toBeUndefined();
  });

  function body() {
    return {
      organization_id: ORG,
      connector_id: '9f0c2b1e-7a4d-4e8b-a1c3-5d6e7f8a9b0c',
      event_time: '2026-09-28T10:00:00.000Z',
      source_category: 'erp',
      source_system: 'odoo',
      source_raw: 'sale.order',
      payload: { id: 1 },
    };
  }

  async function post(headers: Record<string, string> = {}) {
    return fetch(`${baseUrl}/v1/events`, {
      method: 'POST',
      headers: { 'content-type': 'application/json', ...headers },
      body: JSON.stringify(body()),
    });
  }

  it.each([
    ['no Authorization header', {}],
    ['a garbage bearer token', { authorization: 'Bearer not-a-token' }],
    ['a non-bearer scheme', { authorization: 'Basic dXNlcjpwYXNz' }],
  ])('POST /v1/events with %s is still accepted and published (S5 inverts this)', async (_label, headers) => {
    const response = await post(headers);
    expect(response.status).toBe(202);
    const json = (await response.json()) as Record<string, unknown>;
    expect(Object.keys(json).sort()).toEqual(['event_id', 'source_idempotency_key']);
    expect(publish).toHaveBeenCalledTimes(1);
    expect(publish.mock.calls[0][0].headers.organization_id).toBe(ORG);
  });

  it('a validly signed service token for ANOTHER organization changes nothing — the header is unread', async () => {
    const { privateKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
    const token = jwtSign(
      { sub: 'svc', org: '5b1d4a8e-2f6c-4d3a-9e7b-1c2d3e4f5a6b', token_use: 'service', scope: 'events:publish', jti: 'j' },
      privateKey,
      { algorithm: 'RS256', expiresIn: 300, audience: 'orqentra-ingest', issuer: 'iam' },
    );
    const response = await post({ authorization: `Bearer ${token}` });
    expect(response.status).toBe(202);
    expect(publish).toHaveBeenCalledTimes(1);
    expect(publish.mock.calls[0][0].headers.organization_id).toBe(ORG);
  });

  it('validation behaviour is unchanged: an invalid body is still a 400 and publishes nothing', async () => {
    const response = await fetch(`${baseUrl}/v1/events`, {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ ...body(), source_category: 'not-a-category' }),
    });
    expect(response.status).toBe(400);
    expect(publish).not.toHaveBeenCalled();
  });
});
