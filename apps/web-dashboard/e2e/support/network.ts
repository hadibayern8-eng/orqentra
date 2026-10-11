import { test as base, expect, type Page, type Route } from '@playwright/test';
import { s138 } from './env';
import { mintToken, type Principal } from './backend';

/**
 * S13-8 — THE REAL-BACKEND NETWORK GATE (fail closed).
 *
 * One catch-all route sees every browser request:
 *   frontend origin (the isolated Vite server)            -> continued (modules, assets, HMR)
 *   the REAL disposable API origin, allowed paths only     -> FORWARDED unchanged to the real API (method, path, query,
 *                                                             headers incl. Authorization, body); the real status and
 *                                                             body are returned. Only CORS headers are added.
 *   the API origin, CORS preflight (OPTIONS)                -> answered here (the API has no CORS outside Development)
 *   IAM origin, POST /v1/auth/refresh                       -> a REAL RS256 token for the current principal, signed with
 *                                                             the per-run key whose PUBLIC half the API validates
 *   anything else (another path, host, scheme)              -> aborted, recorded, and the test fails in teardown
 *
 * The five entity routes are NEVER mocked: every entity request is answered by the real orqentra-api, through its real
 * JWT validation, EntityRead / EntityManage policies, controller and PostgreSQL repository as orqentra_api.
 */

const ALLOWED_API_PATHS = [/^\/v1\/organizations\/me$/, /^\/v1\/entities$/, /^\/v1\/entities\/[^/]+$/, /^\/v1\/entities\/proposals\/[^/]+\/(approve|reject)$/];

export interface ForwardedCall {
  method: string;
  path: string;
  search: string;
  status: number;
  requestBody: string | null;
  responseText: string;
}

export class RealBackendGate {
  readonly forwarded: ForwardedCall[] = [];
  /** Forwarded requests the browser superseded before their response could be delivered. */
  readonly cancelled: string[] = [];
  readonly unexpected: string[] = [];
  readonly console: string[] = [];
  readonly pageErrors: string[] = [];
  principal: Principal | null = null;
  /** Calls to hold before forwarding (method + path regex); released by the test. */
  holds: Array<{ method: string; path: RegExp; until: Promise<void> }> = [];

  async install(page: Page) {
    page.on('console', m => this.console.push(m.text()));
    page.on('pageerror', e => this.pageErrors.push(e.message));
    page.on('websocket', ws => {
      const u = new URL(ws.url());
      if (`http://${u.host}` !== s138().frontendOrigin) this.unexpected.push(`WEBSOCKET ${ws.url()}`);
    });
    await page.route('**/*', route => this.handle(route));
  }

  callsTo(method: string, path: RegExp | string) {
    return this.forwarded.filter(c => c.method === method && (typeof path === 'string' ? c.path === path : path.test(c.path)));
  }

  private cors(origin: string | undefined): Record<string, string> {
    return {
      'access-control-allow-origin': origin ?? s138().frontendOrigin,
      'access-control-allow-credentials': 'true',
      'access-control-allow-headers': 'authorization, content-type',
      'access-control-allow-methods': 'GET, POST, OPTIONS',
    };
  }

  private async handle(route: Route) {
    const env = s138();
    const request = route.request();
    const url = new URL(request.url());
    const method = request.method();

    if (url.origin === env.frontendOrigin) {
      await route.continue();
      return;
    }

    if (url.origin === env.apiOrigin && ALLOWED_API_PATHS.some(p => p.test(url.pathname))) {
      if (method === 'OPTIONS') {
        await route.fulfill({ status: 204, headers: this.cors(request.headers().origin) });
        return;
      }
      if (method === 'GET' || method === 'POST') {
        for (const h of this.holds) if (h.method === method && h.path.test(url.pathname)) await h.until;
        try {
          const response = await route.fetch({ maxRedirects: 0 });
          const body = await response.body();
          this.forwarded.push({
            method, path: url.pathname, search: url.search, status: response.status(), requestBody: request.postData(),
            responseText: body.toString('utf8'),
          });
          await route.fulfill({ status: response.status(), headers: { ...response.headers(), ...this.cors(request.headers().origin) }, body });
        } catch (err) {
          // The browser superseded this request (a newer query, a navigation, page close) while it was being forwarded:
          // Playwright disposes the response. Recorded, never treated as an answer; any real failure still surfaces
          // through the assertions on what the page shows and on `forwarded`.
          const message = err instanceof Error ? err.message : String(err);
          if (!/disposed|closed|already handled|Test ended|Target page, context or browser has been closed/i.test(message)) throw err;
          this.cancelled.push(`${method} ${url.pathname}${url.search}`);
        }
        return;
      }
    }

    if (url.origin === env.iamOrigin && method === 'POST' && url.pathname === '/v1/auth/refresh' && this.principal) {
      await route.fulfill({
        status: 200,
        headers: { 'content-type': 'application/json', ...this.cors(request.headers().origin) },
        body: JSON.stringify({ accessToken: mintToken(this.principal), expiresIn: 900 }),
      });
      return;
    }
    if (url.origin === env.iamOrigin && method === 'OPTIONS') {
      await route.fulfill({ status: 204, headers: this.cors(request.headers().origin) });
      return;
    }

    this.unexpected.push(`${method} ${url.origin}${url.pathname}`);
    await route.abort('blockedbyclient');
  }
}

/** `gate` is installed before every test and checked after it: zero unexpected requests, ever. */
export const test = base.extend<{ gate: RealBackendGate }>({
  gate: async ({ page }, use) => {
    const gate = new RealBackendGate();
    await gate.install(page);
    await use(gate);
    // The app's own boot requests (e.g. /v1/organizations/me) can still be in flight when a short test ends; stop
    // routing first so an abandoned forward is dropped rather than reported against the NEXT test.
    await page.unrouteAll({ behavior: 'ignoreErrors' });
    expect(gate.unexpected, 'requests that escaped or were not expected by the S13-8 gate').toEqual([]);
    expect(gate.pageErrors, 'uncaught page errors').toEqual([]);
  },
});

export { expect };
