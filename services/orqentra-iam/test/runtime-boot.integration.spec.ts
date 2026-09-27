import 'reflect-metadata';
import { INestApplication } from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { DataSource } from 'typeorm';
import { generateKeyPairSync } from 'crypto';

/**
 * LIVE BOOT of the real module graph.
 *
 * <p>
 * The static module-metadata checks in module-graph.spec.ts prove that the decorators evaluate and
 * that the imports are acyclic. They cannot prove that Nest can actually SATISFY every
 * constructor: a provider that is declared but not exported, an injection token that resolves to
 * undefined, a missing TypeORM entity registration or a circular provider dependency all pass
 * `tsc` and pass metadata inspection, and then fail at `app.init()` in production.
 * </p>
 *
 * <p>
 * This boots AppModule for real against the disposable database and Redis, resolves every
 * security-critical provider, and shuts down. It writes nothing.
 * </p>
 */

const CONN = process.env.ORQENTRA_IAM_TEST_DB_CONNSTRING;
const REDIS_HOST = process.env.ORQENTRA_IAM_TEST_REDIS_HOST;
const describeIfInfra = CONN && REDIS_HOST ? describe : describe.skip;

describeIfInfra('runtime boot (real module graph)', () => {
  jest.setTimeout(120_000);

  let app: INestApplication;
  let baseUrl: string;
  const saved: Record<string, string | undefined> = {};

  const setEnv = (key: string, value: string): void => {
    saved[key] = process.env[key];
    process.env[key] = value;
  };

  beforeAll(async () => {
    // postgres://user:password@host:port/database
    const url = new URL(CONN!);
    const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });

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
    setEnv('JWT_ISSUER', 'orqentra-iam-boot-proof');
    setEnv('VAULT_ADDR', 'http://127.0.0.1:59999');
    setEnv('ORQENTRA_VAULT_IAM_TOKEN', 'boot-proof-token');
    setEnv('LOG_LEVEL', 'silent');

    // Imported AFTER the environment is in place: AppModule's JwtModule factory reads the signing
    // keys during module construction.
    const { AppModule } = await import('../src/app.module.js');

    const moduleRef = await Test.createTestingModule({ imports: [AppModule] }).compile();
    app = moduleRef.createNestApplication({ logger: false });

    // Mirror main.ts: prefix, validation pipe and error envelope. All three are applied at the
    // composition root rather than inside AppModule, so a boot that skips them exercises a
    // different surface than the one the service actually serves.
    const { ValidationPipe } = await import('@nestjs/common');
    const { HttpExceptionFilter } = await import('../src/common/filters/http-exception.filter.js');
    app.useGlobalPipes(
      new ValidationPipe({ whitelist: true, forbidNonWhitelisted: true, transform: true }),
    );
    app.useGlobalFilters(new HttpExceptionFilter());
    app.setGlobalPrefix('v1');

    await app.init();
    // Bind an ephemeral port: the route proofs below are real HTTP requests, which is stronger
    // evidence than reading Express's internal router table and does not depend on its shape.
    await app.listen(0, '127.0.0.1');
    baseUrl = await app.getUrl();
  });

  afterAll(async () => {
    // The Redis connection is created by a @Global provider and ioredis keeps the event loop
    // alive; closing the app alone leaves Jest hanging on an open handle.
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

  it('the application initializes', () => {
    expect(app).toBeDefined();
  });

  it('resolves the Redis client and the rate limiter', async () => {
    const { REDIS_CLIENT } = await import('../src/redis/redis.constants.js');
    const { RateLimitService } = await import('../src/redis/rate-limit.service.js');

    expect(app.get(REDIS_CLIENT)).toBeDefined();
    // The token survives module evaluation, so @Inject(REDIS_CLIENT) bound to a real provider
    // rather than to undefined — the failure the constants file exists to prevent.
    expect(app.get(RateLimitService)).toBeDefined();
  });

  it('resolves every MFA primitive', async () => {
    const { MfaService } = await import('../src/mfa/mfa.service.js');
    const { MfaSecretService } = await import('../src/mfa/mfa-secret.service.js');
    const { MfaChallengeService } = await import('../src/mfa/mfa-challenge.service.js');
    const { RecoveryCodeService } = await import('../src/mfa/recovery-code.service.js');

    expect(app.get(MfaService)).toBeDefined();
    expect(app.get(MfaSecretService)).toBeDefined();
    expect(app.get(MfaChallengeService)).toBeDefined();
    expect(app.get(RecoveryCodeService)).toBeDefined();
  });

  it('resolves the authentication and MFA orchestration services', async () => {
    const { AuthService } = await import('../src/auth/auth.service.js');
    const { MfaAuthService } = await import('../src/auth/mfa-auth.service.js');

    expect(app.get(AuthService)).toBeDefined();
    expect(app.get(MfaAuthService)).toBeDefined();
  });

  it('resolves both controllers', async () => {
    const { AuthController } = await import('../src/auth/auth.controller.js');
    const { MfaController } = await import('../src/auth/mfa.controller.js');

    expect(app.get(AuthController)).toBeDefined();
    expect(app.get(MfaController)).toBeDefined();
  });

  it('registers the MFA entities with the live DataSource', () => {
    const dataSource = app.get(DataSource);

    // A missing registration here does not fail at boot — it fails at the first query, with
    // "No metadata for UserMfaFactorEntity was found", i.e. on a user's first login.
    const names = dataSource.entityMetadatas.map((m) => m.tableName);
    expect(names).toContain('user_mfa_factors');
    expect(names).toContain('user_mfa_recovery_codes');
    expect(names).toContain('user_sessions');
  });

  it('the live connection is the restricted role, not a superuser', async () => {
    const dataSource = app.get(DataSource);
    const [row] = await dataSource.query(
      `SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user`,
    );

    // The service must not be able to see across tenants, whatever its SQL says.
    expect(row.rolsuper).toBe(false);
    expect(row.rolbypassrls).toBe(false);
  });

  it('the Vault configuration validates without a reachable Vault', async () => {
    const { MfaSecretService } = await import('../src/mfa/mfa-secret.service.js');
    const secrets = app.get(MfaSecretService);

    // Configuration is read at construction; the address deliberately points nowhere, so this
    // also confirms an unreachable Vault does NOT stop the service booting — it fails closed at
    // the point of use instead, which is what keeps a Vault outage from being a total outage for
    // password-only accounts.
    expect(secrets.keyRef).toBe('orqentra-mfa');
  });

  it('every MFA route is mounted and reachable', async () => {
    // A 404 would mean the route is not mounted. Anything else means it is — and the specific
    // status tells us which layer answered.
    for (const path of [
      '/v1/auth/login',
      '/v1/auth/mfa/verify',
      '/v1/auth/mfa/enroll',
      '/v1/auth/mfa/enroll/confirm',
      '/v1/auth/mfa/disable',
    ]) {
      const res = await fetch(`${baseUrl}${path}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: '{}',
      });
      expect(res.status).not.toBe(404);
    }

    const status = await fetch(`${baseUrl}/v1/auth/mfa/status`);
    expect(status.status).not.toBe(404);
  });

  it('the service-token route is NOT MOUNTED when no service principal is configured', async () => {
    // This boot sets no SERVICE_PRINCIPAL_* variables, so ServicePrincipalModule.register()
    // contributed no controller and Nest never mapped the path. A 404 — the same answer any
    // nonexistent path gives — is the whole point: an unconfigured deployment has no surface that
    // confirms the feature exists, which a mapped-but-disabled route returning 503 would.
    const res = await fetch(`${baseUrl}/v1/auth/service-token`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        clientId: 'anything',
        clientSecret: 'x'.repeat(48),
        organizationId: '00000000-0000-0000-0000-000000000001',
      }),
    });

    expect(res.status).toBe(404);
  });

  it('the unauthenticated MFA routes reject a malformed body with 400, not 500', async () => {
    // Proves the DTO and the global ValidationPipe are actually applied to these handlers.
    const res = await fetch(`${baseUrl}/v1/auth/mfa/verify`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ challengeToken: 'too-short', code: '1' }),
    });

    expect(res.status).toBe(400);
  });

  it('the authenticated MFA routes reject an anonymous caller with 401', async () => {
    // Proves JwtAuthGuard is bound. A 200 or 500 here would mean the guard is not applied.
    for (const path of ['/v1/auth/mfa/enroll', '/v1/auth/mfa/enroll/confirm', '/v1/auth/mfa/disable']) {
      const res = await fetch(`${baseUrl}${path}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ currentPassword: 'x', code: '123456' }),
      });
      expect(res.status).toBe(401);
    }

    const status = await fetch(`${baseUrl}/v1/auth/mfa/status`);
    expect(status.status).toBe(401);
  });

  it('/v1/auth/mfa/verify is deliberately NOT behind the JWT guard', async () => {
    // The second login leg has no access token yet and must not require one. A well-formed body
    // therefore reaches the service and fails on the credential — 401 from the handler, not from
    // the guard — while a malformed one is rejected by validation at 400. Either way it is never
    // refused for missing authentication before the body is even looked at.
    const res = await fetch(`${baseUrl}/v1/auth/mfa/verify`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ challengeToken: 'a'.repeat(43), code: '123456' }),
    });

    expect(res.status).toBe(401);
    const body = (await res.json()) as { errors?: Array<{ code?: string }> };
    // The generic credential failure, not an authentication-required error.
    expect(body.errors?.[0]?.code).toBe('AUTH_TOKEN_INVALID');
  });
});
