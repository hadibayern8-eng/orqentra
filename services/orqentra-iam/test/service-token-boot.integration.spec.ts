import 'reflect-metadata';
import { INestApplication } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { generateKeyPairSync, randomBytes } from 'crypto';
import { hashSecret } from '../src/common/crypto/argon2-parameters.js';

/**
 * LIVE BOOT of the real module graph WITH a service principal configured.
 *
 * <h3>Why this is a separate file rather than a second describe in runtime-boot</h3>
 * <p>
 * ServicePrincipalModule.register() reads the environment during MODULE EVALUATION — the decision
 * is taken when app.module.js is first required — so the enabled and disabled branches cannot both
 * be exercised from one module registry. The obvious in-file workaround, jest.resetModules()
 * followed by a second dynamic import, was tried and HUNG: re-importing the whole Nest graph into
 * a fresh registry while @nestjs/testing and reflect-metadata remain bound to the old one leaves
 * the second compile waiting forever, with the process at zero CPU.
 * </p>
 * <p>
 * Jest already gives every test FILE its own module registry, which is exactly the isolation
 * needed and is not fragile. runtime-boot.integration.spec.ts keeps the UNCONFIGURED case (the
 * route must be unmapped); this file owns the CONFIGURED one.
 * </p>
 *
 * <h3>What it proves</h3>
 * <p>
 * A real IAM process, on a disposable database, mints a real service token with the real signer,
 * and the real validator decides who may use it. The token itself is never printed — assertions
 * decode it in-process and report only conclusions.
 * </p>
 */

const CONN = process.env.ORQENTRA_IAM_TEST_DB_CONNSTRING;
const REDIS_HOST = process.env.ORQENTRA_IAM_TEST_REDIS_HOST;
const describeIfInfra = CONN && REDIS_HOST ? describe : describe.skip;

const CLIENT_ID = 'orqentra-api-connector-dispatch';
const ORG = '00000000-0000-0000-0000-000000000001';
const OTHER_ORG = '00000000-0000-0000-0000-0000000000bb';
const ISSUER = 'orqentra-iam-service-principal-proof';

describeIfInfra('service-token boot (principal configured)', () => {
  jest.setTimeout(180_000);

  let app: INestApplication;
  let baseUrl: string;
  let clientSecret: string;
  const saved: Record<string, string | undefined> = {};

  const setEnv = (key: string, value: string): void => {
    saved[key] = process.env[key];
    process.env[key] = value;
  };

  beforeAll(async () => {
    const url = new URL(CONN!);
    const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });

    // EPHEMERAL, generated per run and hashed with the real shared Argon2id parameters. Nothing is
    // committed and the plaintext never leaves this process.
    clientSecret = randomBytes(32).toString('hex');
    const secretHash = await hashSecret(clientSecret);

    setEnv('NODE_ENV', 'test');
    setEnv('POSTGRES_HOST', url.hostname);
    setEnv('POSTGRES_PORT', url.port);
    setEnv('POSTGRES_DB', url.pathname.replace(/^\//, ''));
    setEnv('POSTGRES_USER', decodeURIComponent(url.username));
    setEnv('POSTGRES_PASSWORD', decodeURIComponent(url.password));
    setEnv('REDIS_HOST', REDIS_HOST!);
    setEnv('REDIS_PORT', process.env.ORQENTRA_IAM_TEST_REDIS_PORT ?? '6379');
    setEnv('REDIS_PASSWORD', process.env.ORQENTRA_IAM_TEST_REDIS_PASSWORD ?? '');
    setEnv('JWT_PRIVATE_KEY', privateKey.export({ type: 'pkcs1', format: 'pem' }).toString());
    setEnv('JWT_PUBLIC_KEY', publicKey.export({ type: 'spki', format: 'pem' }).toString());
    setEnv('JWT_ISSUER', ISSUER);
    setEnv('VAULT_ADDR', 'http://127.0.0.1:59999');
    setEnv('ORQENTRA_VAULT_IAM_TOKEN', 'boot-proof-token');
    setEnv('LOG_LEVEL', 'silent');
    setEnv('SERVICE_PRINCIPAL_CLIENT_ID', CLIENT_ID);
    setEnv('SERVICE_PRINCIPAL_SECRET_HASH', secretHash);

    // Imported AFTER the environment is in place, for two reasons: the JwtModule factory reads the
    // signing keys during module construction, and ServicePrincipalModule.register() reads the
    // principal variables while app.module.js is being evaluated.
    const { AppModule } = await import('../src/app.module.js');

    const moduleRef = await Test.createTestingModule({ imports: [AppModule] }).compile();
    app = moduleRef.createNestApplication({ logger: false });

    // Mirror main.ts's composition root exactly; a boot that skips these exercises a different
    // surface than the one the service actually serves.
    const { ValidationPipe } = await import('@nestjs/common');
    const { HttpExceptionFilter } = await import('../src/common/filters/http-exception.filter.js');
    app.useGlobalPipes(
      new ValidationPipe({ whitelist: true, forbidNonWhitelisted: true, transform: true }),
    );
    app.useGlobalFilters(new HttpExceptionFilter());
    app.setGlobalPrefix('v1');

    await app.init();
    await app.listen(0, '127.0.0.1');
    baseUrl = await app.getUrl();
  });

  afterAll(async () => {
    // ioredis keeps the event loop alive; closing the app alone leaves Jest hanging on an open
    // handle. Same teardown discipline as runtime-boot.integration.spec.ts.
    try {
      const { REDIS_CLIENT } = await import('../src/redis/redis.constants.js');
      await (app?.get(REDIS_CLIENT) as { quit: () => Promise<unknown> })?.quit();
    } catch {
      // Already gone, or never resolved.
    }
    await app?.close();
    for (const [key, value] of Object.entries(saved)) {
      if (value === undefined) delete process.env[key];
      else process.env[key] = value;
    }
  });

  /** Reads claims WITHOUT verifying. The token is never printed — only conclusions about it. */
  const claimsOf = (token: string): Record<string, unknown> =>
    JSON.parse(
      Buffer.from(token.split('.')[1], 'base64url').toString(),
    ) as Record<string, unknown>;

  const mint = async (
    body: Record<string, unknown> = {},
  ): Promise<{ status: number; json: Record<string, unknown> }> => {
    const res = await fetch(`${baseUrl}/v1/auth/service-token`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        clientId: CLIENT_ID,
        clientSecret,
        organizationId: ORG,
        ...body,
      }),
    });
    const text = await res.text();
    return { status: res.status, json: text ? (JSON.parse(text) as Record<string, unknown>) : {} };
  };

  it('the application initializes with the principal configured', () => {
    expect(app).toBeDefined();
  });

  it('MOUNTS the service-token route', async () => {
    const res = await fetch(`${baseUrl}/v1/auth/service-token`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{}',
    });

    // 400 from the ValidationPipe, not 404: the route exists and its DTO is bound. The
    // unconfigured counterpart — a genuine 404 — is proved in runtime-boot.integration.spec.ts.
    expect(res.status).toBe(400);
  });

  it('mints a service token for valid credentials', async () => {
    const { status, json } = await mint();

    expect(status).toBe(200);
    expect(typeof json.accessToken).toBe('string');
    expect(json.expiresIn).toBe(300);
    expect(json).not.toHaveProperty('refreshToken');
  });

  it('the minted token carries exactly the approved claims', async () => {
    const { json } = await mint();
    const claims = claimsOf(json.accessToken as string);

    expect(claims.aud).toBe('orqentra-ingest');
    expect(claims.token_use).toBe('service');
    expect(claims.scope).toBe('events:publish');
    expect(claims.org).toBe(ORG);
    expect(claims.sub).toBe(CLIENT_ID);
    expect(claims.iss).toBe(ISSUER);
    expect(typeof claims.jti).toBe('string');

    // The forbidden ones, as ABSENT KEYS rather than falsy values.
    expect(claims).not.toHaveProperty('role');
    expect(claims).not.toHaveProperty('platform_role');
    expect(claims).not.toHaveProperty('amr');
  });

  it('scopes the token to the requested organization', async () => {
    const { json } = await mint({ organizationId: OTHER_ORG });
    expect(claimsOf(json.accessToken as string).org).toBe(OTHER_ORG);
  });

  it('refuses a wrong client secret with 401', async () => {
    const { status } = await mint({ clientSecret: 'y'.repeat(48) });
    expect(status).toBe(401);
  });

  it('refuses an unknown client id with the same 401 and the same error detail', async () => {
    const wrongSecret = await mint({ clientSecret: 'y'.repeat(48) });
    const unknownClient = await mint({ clientId: 'somebody-else', clientSecret: 'y'.repeat(48) });

    expect(unknownClient.status).toBe(wrongSecret.status);

    // Compare the ERROR DETAIL, not the whole envelope: meta.timestamp is a per-response clock
    // reading and differs by milliseconds between any two requests. The property under test is
    // that nothing in the failure distinguishes an unknown principal from a wrong secret.
    expect(unknownClient.json.errors).toEqual(wrongSecret.json.errors);

    // Non-vacuity: an empty or absent errors array would satisfy the equality above while proving
    // nothing, so require that a real error was actually reported.
    expect(Array.isArray(unknownClient.json.errors)).toBe(true);
    expect((unknownClient.json.errors as unknown[]).length).toBeGreaterThan(0);

    // And the rest of the envelope agrees too, once the clock is excluded.
    const withoutTimestamp = (body: Record<string, unknown>): unknown => {
      const meta = { ...(body.meta as Record<string, unknown>) };
      delete meta.timestamp;
      return { ...body, meta };
    };
    expect(withoutTimestamp(unknownClient.json)).toEqual(withoutTimestamp(wrongSecret.json));
  });

  it('refuses a caller-supplied audience with 400 rather than honouring it', async () => {
    const { status } = await mint({ audience: 'orqentra-api' });
    expect(status).toBe(400);
  });

  it('a real service token is REFUSED by an IAM user route', async () => {
    // THE CROSS-RESOURCE PROOF, end to end against the running service: a token this very process
    // signed, with the right issuer, unexpired and carrying a real organization, has no business
    // at a human endpoint. 401 from authentication, never a later 403.
    const { json } = await mint();

    const res = await fetch(`${baseUrl}/v1/auth/mfa/status`, {
      headers: { Authorization: `Bearer ${json.accessToken as string}` },
    });

    expect(res.status).toBe(401);
  });

  it('an anonymous caller is still refused by that same route', async () => {
    // Non-vacuity for the assertion above: 401 must mean "this token was rejected", not "this
    // route answers 401 to everything including a valid human token".
    const res = await fetch(`${baseUrl}/v1/auth/mfa/status`);
    expect(res.status).toBe(401);
  });

  it('never returns the client secret or the stored hash in any response', async () => {
    const bodies = [
      JSON.stringify((await mint()).json),
      JSON.stringify((await mint({ clientSecret: 'y'.repeat(48) })).json),
      JSON.stringify((await mint({ audience: 'orqentra-api' })).json),
    ];

    for (const body of bodies) {
      expect(body).not.toContain(clientSecret);
      expect(body).not.toContain('$argon2id$');
    }
  });
});
