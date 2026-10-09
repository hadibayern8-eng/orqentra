import { test as base, expect, type Page, type Request, type Route } from '@playwright/test';
import { FRONTEND_ORIGIN, MOCK_API_ORIGIN, MOCK_IAM_ORIGIN } from '../playwright.config';

/**
 * THE BROWSER HARNESS: mocked Orqentra APIs, fail-closed network, synthetic session.
 *
 * NETWORK RULE (fail closed)
 *   One catch-all route sees every browser request:
 *     frontend origin (the isolated Vite server)  -> continued: static modules, assets, HMR client
 *     mock API / mock IAM origin                  -> fulfilled ONLY by a registered mock; otherwise aborted
 *     anything else                               -> aborted
 *   Every aborted request and every WebSocket other than Vite's own HMR socket is recorded as UNEXPECTED, and the
 *   fixture fails the test in teardown if the list is not empty. Nothing is silently continued to the network.
 *
 * INSPECTION
 *   Every mocked call is recorded in memory (method, path, query, body text) so a test can count calls and assert
 *   what a request did or did not carry. Nothing here writes a request body to disk; traces are off in the config.
 *
 * SESSION
 *   signInAs() answers IAM's POST /v1/auth/refresh with an UNSIGNED synthetic JWT. The dashboard only decodes claims
 *   for display and permission UX; the real API would reject this token, which is fine because no request ever
 *   reaches one. Production authentication code is untouched.
 */

export interface RecordedCall {
  method: string;
  origin: string;
  path: string;
  search: string;
  body: string | null;
  headers: Record<string, string>;
}

export interface MockReply {
  status?: number;
  json?: unknown;
  body?: string;
  headers?: Record<string, string>;
  /**
   * Simulates a NETWORK failure for a request the test registered and expects (the browser sees no response at all).
   * It is a deliberate answer, so it is recorded as a call and never as an unexpected escape.
   */
  abort?: boolean;
}

type Handler = (call: RecordedCall, request: Request) => MockReply | Promise<MockReply>;

interface Registration {
  method: string;
  origin: string;
  path: string | RegExp;
  handler: Handler;
}

export const SYNTHETIC_ORG_ID = '0a0a0a0a-0000-4000-8000-0000000000a5';
export const SYNTHETIC_USER_ID = '0b0b0b0b-0000-4000-8000-0000000000a5';

function base64Url(value: unknown): string {
  return Buffer.from(JSON.stringify(value)).toString('base64').replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');
}

/** An unsigned token carrying only the claims the dashboard decodes. Never valid against a real server. */
export function syntheticAccessToken(role: string): string {
  const now = Math.floor(Date.now() / 1000);
  return [
    base64Url({ alg: 'none', typ: 'JWT' }),
    base64Url({ sub: SYNTHETIC_USER_ID, org: SYNTHETIC_ORG_ID, role, iat: now, exp: now + 3600 }),
    'synthetic-unsigned',
  ].join('.');
}

export class MockApi {
  readonly calls: RecordedCall[] = [];
  readonly unexpected: string[] = [];
  readonly origins = new Set<string>();
  readonly console: string[] = [];
  readonly pageErrors: string[] = [];
  private readonly registrations: Registration[] = [];

  /** Registers a mock on the Orqentra API origin. Later registrations win, so a test can override a default. */
  api(method: string, path: string | RegExp, handler: Handler | MockReply) {
    this.register(MOCK_API_ORIGIN, method, path, handler);
  }

  /** Registers a mock on the IAM origin. */
  iam(method: string, path: string | RegExp, handler: Handler | MockReply) {
    this.register(MOCK_IAM_ORIGIN, method, path, handler);
  }

  /** A signed-in organization member with this role, plus the organization the shell loads at boot. */
  signInAs(role: string) {
    this.iam('POST', '/v1/auth/refresh', { json: { accessToken: syntheticAccessToken(role), expiresIn: 3600 } });
    this.api('GET', '/v1/organizations/me', {
      json: { data: { id: SYNTHETIC_ORG_ID, name: 'Harness Test Org', slug: 'harness-test-org', timezone: 'UTC', region: 'test' } },
    });
  }

  /** Calls recorded against a mock, filtered by method and exact path or pattern. */
  callsTo(method: string, path: string | RegExp): RecordedCall[] {
    return this.calls.filter(c => c.method === method && matches(path, c.path));
  }

  async install(page: Page) {
    page.on('console', m => this.console.push(m.text()));
    page.on('pageerror', e => this.pageErrors.push(e.message));
    page.on('websocket', ws => {
      const url = new URL(ws.url());
      this.origins.add(`${url.protocol}//${url.host}`);
      // Vite's HMR client is the only socket the isolated frontend may open, and only to its own host.
      if (`http://${url.host}` !== FRONTEND_ORIGIN) this.unexpected.push(`WEBSOCKET ${ws.url()}`);
    });
    await page.route('**/*', route => this.handle(route));
  }

  private register(origin: string, method: string, path: string | RegExp, handler: Handler | MockReply) {
    const fn: Handler = typeof handler === 'function' ? handler : () => handler;
    this.registrations.unshift({ method: method.toUpperCase(), origin, path, handler: fn });
  }

  private async handle(route: Route) {
    const request = route.request();
    const url = new URL(request.url());
    const origin = url.origin;
    this.origins.add(origin);

    if (origin === FRONTEND_ORIGIN) {
      await route.continue();
      return;
    }

    if (origin === MOCK_API_ORIGIN || origin === MOCK_IAM_ORIGIN) {
      const method = request.method();
      // CORS preflight for the mocked cross-origin calls; answering it sends nothing anywhere.
      if (method === 'OPTIONS') {
        await route.fulfill({ status: 204, headers: corsHeaders(request) });
        return;
      }
      const registration = this.registrations.find(
        r => r.origin === origin && r.method === method && matches(r.path, url.pathname),
      );
      if (registration) {
        const call: RecordedCall = {
          method, origin, path: url.pathname, search: url.search, body: request.postData(), headers: request.headers(),
        };
        this.calls.push(call);
        const reply = await registration.handler(call, request);
        if (reply.abort) {
          await route.abort('connectionreset');
          return;
        }
        await route.fulfill({
          status: reply.status ?? 200,
          headers: { ...corsHeaders(request), ...(reply.json !== undefined ? { 'content-type': 'application/json' } : {}), ...reply.headers },
          body: reply.json !== undefined ? JSON.stringify(reply.json) : reply.body ?? '',
        });
        return;
      }
    }

    this.unexpected.push(`${request.method()} ${origin}${url.pathname}`);
    await route.abort('blockedbyclient');
  }
}

function matches(pattern: string | RegExp, path: string): boolean {
  return typeof pattern === 'string' ? pattern === path : pattern.test(path);
}

function corsHeaders(request: Request): Record<string, string> {
  return {
    'access-control-allow-origin': FRONTEND_ORIGIN,
    'access-control-allow-credentials': 'true',
    'access-control-allow-headers': request.headers()['access-control-request-headers'] ?? 'authorization, content-type, if-match',
    'access-control-allow-methods': 'GET, POST, PUT, PATCH, DELETE, OPTIONS',
    'access-control-expose-headers': 'etag',
  };
}

/**
 * `api` is installed before the test body runs and checked after it: any request the mocks did not expect fails the
 * test, even if every assertion in the body passed.
 */
export const test = base.extend<{ api: MockApi }>({
  api: async ({ page }, use) => {
    const api = new MockApi();
    await api.install(page);
    await use(api);
    expect(api.unexpected, 'requests that escaped or were not expected by the harness').toEqual([]);
  },
});

export { expect };
