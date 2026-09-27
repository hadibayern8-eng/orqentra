import 'reflect-metadata';
import {
  HttpException,
  HttpStatus,
  INestApplication,
  ServiceUnavailableException,
  UnauthorizedException,
  ValidationPipe,
} from '@nestjs/common';
import { Test } from '@nestjs/testing';
import { readFileSync } from 'fs';
import { join } from 'path';
import { ErrorCode } from '@orqentra/shared-types';
import { isPostgresUuid } from '../src/common/validators/is-postgres-uuid.validator.js';
import { ServiceTokenController } from '../src/auth/service-principal/service-token.controller.js';
import { ServicePrincipalService } from '../src/auth/service-principal/service-principal.service.js';
import { HttpExceptionFilter } from '../src/common/filters/http-exception.filter.js';

/**
 * POST /v1/auth/service-token — the HTTP surface, through the REAL global ValidationPipe.
 *
 * <p>
 * THE WHITELIST IS THE ENFORCEMENT. IAM runs with `whitelist: true, forbidNonWhitelisted: true`,
 * so a body carrying `audience` or `scope` is REJECTED rather than silently stripped. That is what
 * makes "the caller cannot choose what the token is for" a property of the wire contract and not
 * merely of the service that reads it — and it only holds if the pipe under test is the real one,
 * configured exactly as main.ts configures it.
 * </p>
 */

const CLIENT_ID = 'orqentra-api-connector-dispatch';
const SECRET = 'x'.repeat(48);

/** Orqentra's seeded development organization id. Version nibble 0 — @IsUUID() would reject it. */
const SEEDED_DEV_ORG = '00000000-0000-0000-0000-000000000001';

describe('POST /v1/auth/service-token', () => {
  jest.setTimeout(60_000);

  let app: INestApplication;
  let baseUrl: string;
  let issueToken: jest.Mock;

  beforeAll(async () => {
    issueToken = jest.fn().mockResolvedValue({ accessToken: 'a.b.c', expiresIn: 300 });

    const moduleRef = await Test.createTestingModule({
      controllers: [ServiceTokenController],
      providers: [{ provide: ServicePrincipalService, useValue: { issueToken } }],
    }).compile();

    app = moduleRef.createNestApplication({ logger: false });
    // Exactly main.ts's composition root: same pipe options, same filter, same prefix. A weaker
    // pipe here would prove nothing about the deployed surface.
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
    await app?.close();
  });

  beforeEach(() => {
    issueToken.mockReset();
    issueToken.mockResolvedValue({ accessToken: 'a.b.c', expiresIn: 300 });
  });

  const post = async (
    body: unknown,
  ): Promise<{ status: number; text: string }> => {
    const res = await fetch(`${baseUrl}/v1/auth/service-token`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
    });
    return { status: res.status, text: await res.text() };
  };

  const valid = (overrides: Record<string, unknown> = {}): Record<string, unknown> => ({
    clientId: CLIENT_ID,
    clientSecret: SECRET,
    organizationId: SEEDED_DEV_ORG,
    ...overrides,
  });

  // ── The accepted request ──────────────────────────────────────────────────

  it('accepts exactly the three approved fields', async () => {
    const res = await post(valid());

    expect(res.status).toBe(200);
    expect(JSON.parse(res.text)).toEqual({ accessToken: 'a.b.c', expiresIn: 300 });
  });

  it('accepts the seeded development organization id', async () => {
    // THE VALIDATOR CONTRACT. @IsUUID() enforces an RFC 4122 version nibble and would reject this
    // real, stored, PostgreSQL-valid identifier. IsPostgresUuid deliberately does not.
    const res = await post(valid({ organizationId: SEEDED_DEV_ORG }));
    expect(res.status).toBe(200);
  });

  it.each([
    ['a v4 identifier', '3f2504e0-4f89-41d3-9a0c-0305e82c3301'],
    ['an uppercase spelling', '00000000-0000-0000-0000-00000000000A'],
    ['a version-7 identifier', '018f3e5a-7c21-7000-8000-abcdefabcdef'],
  ])('accepts %s', async (_label, organizationId) => {
    const res = await post(valid({ organizationId }));
    expect(res.status).toBe(200);
  });

  it('passes the socket address to the service as the rate-limit identity', async () => {
    await post(valid());

    const meta = issueToken.mock.calls[0][1] as { clientIp: string };
    expect(meta.clientIp).toBe('127.0.0.1');
  });

  // ── Fields the caller must not be able to supply ──────────────────────────

  it.each([
    ['audience', 'orqentra-api'],
    ['scope', 'events:publish admin'],
    ['role', 'admin'],
    ['connectorId', '00000000-0000-0000-0000-0000000000cc'],
    ['platform_role', 'super_admin'],
    ['token_use', 'user'],
    ['expiresIn', 86400],
  ])('rejects a body carrying %s', async (field, value) => {
    const res = await post(valid({ [field]: value }));

    expect(res.status).toBe(400);
    // Rejected, never silently stripped: a stripped field would make the request succeed and
    // hide the caller's attempt to choose the token's target from every log and every reviewer.
    expect(issueToken).not.toHaveBeenCalled();
  });

  it.each([['client_id'], ['client_secret'], ['organization_id']])(
    'rejects the snake_case spelling %s',
    async (field) => {
      const body = valid();
      const canonical = field.replace(/_(.)/g, (_m, c: string) => c.toUpperCase());
      delete body[canonical];
      body[field] = 'value-that-should-not-be-accepted';

      const res = await post(body);
      expect(res.status).toBe(400);
      expect(issueToken).not.toHaveBeenCalled();
    },
  );

  // ── Field validation ──────────────────────────────────────────────────────

  it.each([['clientId'], ['clientSecret'], ['organizationId']])(
    'rejects a request missing %s',
    async (field) => {
      const body = valid();
      delete body[field];

      const res = await post(body);
      expect(res.status).toBe(400);
      expect(issueToken).not.toHaveBeenCalled();
    },
  );

  it.each([
    ['not a uuid at all', 'acme-corp'],
    ['too few groups', '00000000-0000-0000-000000000001'],
    ['non-hex characters', '0000000g-0000-0000-0000-000000000001'],
    ['a braced spelling', '{00000000-0000-0000-0000-000000000001}'],
    ['surrounding whitespace', ' 00000000-0000-0000-0000-000000000001 '],
  ])('rejects a malformed organization id — %s', async (_label, organizationId) => {
    const res = await post(valid({ organizationId }));

    // 400 BEFORE any credential work: format is checked for every caller identically, so it
    // cannot distinguish a known client id from an unknown one.
    expect(res.status).toBe(400);
    expect(issueToken).not.toHaveBeenCalled();
  });

  it('rejects a client secret below the minimum length before any credential work', async () => {
    const res = await post(valid({ clientSecret: 'short' }));

    expect(res.status).toBe(400);
    expect(issueToken).not.toHaveBeenCalled();
  });

  it('rejects an oversized client secret rather than hashing it', async () => {
    // Bounds the input to an intentionally expensive hash function.
    const res = await post(valid({ clientSecret: 'x'.repeat(513) }));

    expect(res.status).toBe(400);
    expect(issueToken).not.toHaveBeenCalled();
  });

  // ── Failures surfaced from the service ────────────────────────────────────

  it('surfaces an authentication failure as 401 with no detail', async () => {
    issueToken.mockRejectedValue(
      new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid client credentials',
      }),
    );

    const res = await post(valid());
    expect(res.status).toBe(401);
    expect(res.text).not.toContain(SECRET);
    expect(res.text).not.toContain(CLIENT_ID);
  });

  it('surfaces an exhausted budget as 429', async () => {
    issueToken.mockRejectedValue(
      new HttpException(
        { code: ErrorCode.QUOTA_API_RATE_LIMIT, message: 'Too many attempts. Try again later.' },
        HttpStatus.TOO_MANY_REQUESTS,
      ),
    );

    const res = await post(valid());
    expect(res.status).toBe(429);
    // The response names no bucket: which limit tripped would tell an attacker whether the
    // principal exists and how close they are.
    expect(res.text).not.toContain('svc:token');
  });

  it('fails closed with 503 when Redis is unavailable', async () => {
    issueToken.mockRejectedValue(
      new ServiceUnavailableException({
        code: ErrorCode.INTERNAL_ERROR,
        message: 'Authentication is temporarily unavailable',
      }),
    );

    const res = await post(valid());
    expect(res.status).toBe(503);
  });

  // ── Secret safety at the boundary ─────────────────────────────────────────

  // ── The published contract must not be stricter than the runtime ──────────

  it('the OpenAPI organizationId pattern agrees exactly with the runtime validator', () => {
    // §4C. The hazard: `format: uuid` refers to RFC 4122, whose version and variant bits a strict
    // validator may enforce — which would reject the seeded development organization ids the
    // service genuinely accepts. A contract stricter than the runtime is a contract that lies, and
    // the lie only surfaces when somebody generates a client from it.
    const spec = readFileSync(
      join(__dirname, '..', '..', '..', 'contracts', 'openapi.yaml'),
      'utf8',
    );

    const section = spec.slice(spec.indexOf('/auth/service-token:'));
    const match = /organizationId:\s*\n\s*type: string\s*\n\s*pattern: "([^"]+)"/.exec(section);
    expect(match).not.toBeNull();

    // Non-vacuity: the route section must really be the one that was found.
    expect(section).toContain('Mint an internal service access token');

    const contractPattern = new RegExp(match![1]);

    for (const value of [
      SEEDED_DEV_ORG,
      '00000000-0000-0000-0000-0000000000bb',
      '3f2504e0-4f89-41d3-9a0c-0305e82c3301',
      '018f3e5a-7c21-7000-8000-abcdefabcdef',
      '00000000-0000-0000-0000-00000000000A',
      'FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF',
      'acme-corp',
      '',
      '0000000g-0000-0000-0000-000000000001',
      '00000000-0000-0000-000000000001',
      '{00000000-0000-0000-0000-000000000001}',
      ' 00000000-0000-0000-0000-000000000001 ',
      '00000000-0000-0000-0000-000000000001-extra',
    ]) {
      expect([value, contractPattern.test(value)]).toEqual([value, isPostgresUuid(value)]);
    }
  });

  it('the service-token operation is not published under the human bearer scheme', () => {
    // It authenticates with client credentials in the body. Marking it BearerAuth would tell a
    // client generator to attach an access token, which is exactly the confusion between the two
    // credential kinds this endpoint exists to keep apart.
    const spec = readFileSync(
      join(__dirname, '..', '..', '..', 'contracts', 'openapi.yaml'),
      'utf8',
    );
    const section = spec.slice(
      spec.indexOf('/auth/service-token:'),
      spec.indexOf('/auth/service-token:') + 4000,
    );

    expect(section).toContain('security: []');
  });

  it('never echoes the submitted secret in any response, on any path', async () => {
    const bodies: string[] = [];
    bodies.push((await post(valid())).text);
    bodies.push((await post(valid({ audience: 'orqentra-api' }))).text);
    bodies.push((await post(valid({ organizationId: 'nope' }))).text);
    bodies.push((await post(valid({ clientSecret: 'short' }))).text);

    for (const body of bodies) {
      expect(body).not.toContain(SECRET);
      expect(body).not.toContain('short');
    }
  });
});
