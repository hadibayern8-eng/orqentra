import { createServer, request as httpRequest, type Server } from 'http';
import type { AddressInfo } from 'net';
import { Writable } from 'stream';
import pinoHttp from 'pino-http';
import { buildIamPinoHttpOptions } from '../src/logging/pino-http-options.js';

/**
 * HTTP-LEVEL proof that IAM's actual logging configuration never serializes authentication
 * material, not a test of a redaction helper in isolation.
 *
 * <p>
 * A live refresh token reached logs/local-dev/iam.out.log in plaintext because pino-http's
 * DEFAULT `res` serializer logs response headers verbatim, and nothing overrode it for the
 * response side - only the request side had a minimal serializer. This suite drives a REAL
 * pino-http middleware instance, built from the SAME buildIamPinoHttpOptions() the application
 * imports (not a reimplementation that could silently drift), through a REAL HTTP request/
 * response carrying synthetic Authorization/Cookie/Set-Cookie material, and inspects the actual
 * bytes pino wrote.
 * </p>
 *
 * <p>Every secret value here is an obvious synthetic sentinel. None is a real credential.</p>
 */

const AUTH_SECRET = 'synthetic-secret-6f1a9b3e';
const COOKIE_SECRET = 'synthetic-refresh-8c2d4f71';

/** Collects every chunk pino writes so the test can inspect the exact bytes produced. */
class CapturingStream extends Writable {
  chunks: Buffer[] = [];
  override _write(chunk: Buffer, _enc: string, cb: (error?: Error | null) => void): void {
    this.chunks.push(Buffer.from(chunk));
    cb();
  }
  text(): string {
    return Buffer.concat(this.chunks).toString('utf8');
  }
}

describe('IAM HTTP log redaction (real pino-http middleware)', () => {
  let capture: CapturingStream;
  let server: Server;
  let baseUrl: string;

  beforeEach(async () => {
    capture = new CapturingStream();
    // The REAL options object the app registers with nestjs-pino - not a copy.
    const logger = pinoHttp(buildIamPinoHttpOptions({ level: 'info' }), capture);

    server = createServer((req, res) => {
      logger(req, res);
      res.setHeader('Set-Cookie', `orqentra_refresh=${COOKIE_SECRET}; HttpOnly; SameSite=Strict`);
      res.statusCode = 200;
      res.end(JSON.stringify({ ok: true }));
    });

    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const { port } = server.address() as AddressInfo;
    baseUrl = `http://127.0.0.1:${port}`;
  });

  afterEach(async () => {
    await new Promise<void>((resolve) => server.close(() => resolve()));
  });

  /** Issues the real request and waits for pino-http's own 'finish' log line to be written. */
  function requestWithAuthMaterial(): Promise<void> {
    return new Promise((resolve, reject) => {
      const req = httpRequest(
        `${baseUrl}/v1/auth/login`,
        {
          method: 'GET',
          headers: {
            Authorization: `Bearer ${AUTH_SECRET}`,
            Cookie: `orqentra_refresh=${COOKIE_SECRET}`,
          },
        },
        (res) => {
          res.on('data', () => undefined);
          res.on('end', resolve);
        },
      );
      req.on('error', reject);
      req.end();
    });
  }

  /** Posts a login body, the way a real sign-in attempt arrives. */
  function postLoginBody(body: object, path = '/v1/auth/login'): Promise<void> {
    return new Promise((resolve, reject) => {
      const payload = JSON.stringify(body);
      const req = httpRequest(
        `${baseUrl}${path}`,
        {
          method: 'POST',
          headers: {
            'Content-Type': 'application/json',
            'Content-Length': Buffer.byteLength(payload),
          },
        },
        (res) => {
          res.on('data', () => undefined);
          res.on('end', resolve);
        },
      );
      req.on('error', reject);
      req.end(payload);
    });
  }

  it('never writes the submitted company name to the log', async () => {
    // Login resolves a tenant by company name, and a FAILED attempt carries a name that may not
    // belong to any customer at all. Logging it would build, in a durable file, exactly the
    // enumeration list the generic 401 exists to withhold - including names an attacker chose.
    //
    // The req serializer emits method and url only. This test pins that: the guarantee is
    // structural, not a redact path that a future field name could slip past.
    const SUBMITTED_COMPANY = 'Sentinel-Company-Name-Must-Not-Be-Logged';

    await postLoginBody({
      companyName: SUBMITTED_COMPANY,
      email: 'attacker@example.test',
      password: 'sentinel-password-value',
    });

    const text = capture.text();

    // Non-vacuity first: a capture that logged NOTHING would satisfy every assertion below while
    // proving nothing at all.
    expect(text).toContain('/v1/auth/login');
    expect(text).toContain('POST');

    expect(text).not.toContain(SUBMITTED_COMPANY);
    expect(text).not.toContain('sentinel-password-value');
    expect(text).not.toContain('attacker@example.test');
  });

  it('never writes a submitted service-principal client secret to the log', async () => {
    // The service-token body carries a MACHINE credential with platform-wide minting authority
    // behind it. It is protected by the same structural property as the password: the req
    // serializer emits method and url only, so no request body is ever serialized — the secret
    // cannot reach a log line through a field name that happens not to be in redact.paths.
    //
    // Asserted against the REAL buildIamPinoHttpOptions() object, so a future serializer change
    // that reintroduced bodies would fail here rather than in production.
    const SENTINEL_SECRET = 'Sentinel-Client-Secret-Must-Not-Be-Logged-9f2c';
    const SENTINEL_CLIENT = 'Sentinel-Client-Id-8a3b';

    await postLoginBody(
      {
        clientId: SENTINEL_CLIENT,
        clientSecret: SENTINEL_SECRET,
        organizationId: '00000000-0000-0000-0000-000000000001',
      },
      '/v1/auth/service-token',
    );

    const text = capture.text();

    // Non-vacuity: a capture that logged nothing would satisfy the negatives while proving
    // nothing at all.
    expect(text).toContain('/v1/auth/service-token');
    expect(text).toContain('POST');

    expect(text).not.toContain(SENTINEL_SECRET);
    expect(text).not.toContain(SENTINEL_CLIENT);
  });

  it('never writes a service-principal secret HASH to the log', async () => {
    // The configured verifier is not a secret in the way the plaintext is, but it is offline
    // brute-force material and must never be durable in a log file either.
    const SENTINEL_HASH = '$argon2id$v=19$m=65536,t=3,p=1$c2VudGluZWxzYWx0$c2VudGluZWxoYXNo';

    await postLoginBody(
      { clientId: 'x', clientSecret: SENTINEL_HASH, organizationId: 'y' },
      '/v1/auth/service-token',
    );

    const text = capture.text();
    expect(text).toContain('/v1/auth/service-token');
    expect(text).not.toContain(SENTINEL_HASH);
    expect(text).not.toContain('$argon2id$');
  });

  it('never writes the Authorization bearer value anywhere in the log output', async () => {
    await requestWithAuthMaterial();
    const text = capture.text();
    expect(text).not.toContain(AUTH_SECRET);
  });

  it('never writes the Cookie/Set-Cookie refresh-token value anywhere in the log output', async () => {
    await requestWithAuthMaterial();
    const text = capture.text();
    expect(text).not.toContain(COOKIE_SECRET);
  });

  it('secret-scans the full captured log text for anything credential-shaped', async () => {
    await requestWithAuthMaterial();
    const text = capture.text();
    // Mirrors the project-wide secret-scan pattern: a credential-shaped assignment surviving
    // redaction would still be a defect even if it does not literally match the two sentinels
    // above (e.g. a differently-named field carrying the same value).
    const suspicious = text.match(/"(?:authorization|cookie|set-cookie)"\s*:\s*"(?!\[REDACTED\])[^"]{4,}"/gi);
    expect(suspicious).toBeNull();
  });

  it('redacts the request Authorization and Cookie headers explicitly', async () => {
    await requestWithAuthMaterial();
    const line = capture.text().trim().split('\n').find((l) => l.includes('"req"'));
    expect(line).toBeDefined();
    const parsed = JSON.parse(line!);
    // req is serialized down to {method, url} by design - headers are not present at all, which
    // is itself part of the proof: there is no req.headers object left to leak from.
    expect(parsed.req).toEqual({ method: 'GET', url: '/v1/auth/login' });
  });

  it('drops response headers entirely rather than filtering them', async () => {
    await requestWithAuthMaterial();
    const line = capture.text().trim().split('\n').find((l) => l.includes('"res"'));
    expect(line).toBeDefined();
    const parsed = JSON.parse(line!);
    expect(parsed.res).toEqual({ statusCode: 200 });
    expect(parsed.res.headers).toBeUndefined();
  });

  it('preserves useful non-secret metadata: method, path, status, response time', async () => {
    await requestWithAuthMaterial();
    const line = capture.text().trim().split('\n').find((l) => l.includes('"responseTime"'));
    expect(line).toBeDefined();
    const parsed = JSON.parse(line!);
    expect(parsed.req.method).toBe('GET');
    expect(parsed.req.url).toBe('/v1/auth/login');
    expect(parsed.res.statusCode).toBe(200);
    expect(typeof parsed.responseTime).toBe('number');
    expect(parsed.service).toBe('orqentra-iam');
  });

  it('still redacts even when the app-level LoggingInterceptor pattern (request_id/organization_id) is layered on', async () => {
    // Proves the fix is not dependent on / duplicative of the separate, already-safe
    // LoggingInterceptor (src/common/interceptors/logging.interceptor.ts), which never touches
    // headers at all. Simulates its .assign() call landing in the same stream.
    capture = new CapturingStream();
    const logger = pinoHttp(buildIamPinoHttpOptions({ level: 'info' }), capture);
    let finished: () => void;
    const done = new Promise<void>((resolve) => { finished = resolve; });
    server.close();
    server = createServer((req, res) => {
      logger(req, res);
      // Raw pino has no .assign() - that is nestjs-pino's PinoLogger convenience wrapper around
      // reassigning a child logger (see LoggingInterceptor). .child() is the underlying primitive
      // it wraps, which is enough to prove request_id/organization_id metadata coexists with
      // redaction without needing to pull in the Nest wrapper for this HTTP-level test.
      req.log = req.log.child({ request_id: 'req-synthetic-1', organization_id: 'org-synthetic-1' });
      req.log.info('request.completed');
      res.setHeader('Set-Cookie', `orqentra_refresh=${COOKIE_SECRET}; HttpOnly`);
      res.statusCode = 200;
      res.end('{}');
      res.on('finish', () => finished());
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const { port } = server.address() as AddressInfo;
    baseUrl = `http://127.0.0.1:${port}`;

    await requestWithAuthMaterial();
    await done;
    const text = capture.text();
    expect(text).not.toContain(COOKIE_SECRET);
    expect(text).toContain('request_id');
  });
});
