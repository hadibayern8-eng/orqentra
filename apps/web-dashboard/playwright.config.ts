import { defineConfig, devices } from '@playwright/test';

/**
 * REAL-BROWSER HARNESS (AF-5-H1). Supplements Vitest/jsdom; never replaces it.
 *
 * ISOLATION
 *   - The dashboard is served by its own Vite instance on 127.0.0.1:5199. Never 5174: that is the operator's
 *     development frontend port (see vite.config.ts), and this harness must not collide with or reuse it.
 *   - The API and IAM base URLs are pointed at the reserved `.test` TLD, which does not resolve. Every request to
 *     them is answered by the harness's route mocks (browser/harness.ts); a request the mocks do not expect is
 *     aborted and fails the test. Even a routing defect therefore cannot reach real development.
 *
 * ARTIFACTS
 *   - Traces are OFF: a trace records request bodies, and browser tests post synthetic secrets.
 *   - Screenshots only on failure, into browser/.artifacts (git-ignored). No video.
 *
 * FILES
 *   - Only `*.pw.ts` under browser/ are Playwright tests. The suffix keeps them out of Vitest's default
 *     `*.test.*` / `*.spec.*` collection.
 */

export const FRONTEND_PORT = 5199;
export const FRONTEND_ORIGIN = `http://127.0.0.1:${FRONTEND_PORT}`;
export const MOCK_API_ORIGIN = 'http://api.orqentra.test';
export const MOCK_IAM_ORIGIN = 'http://iam.orqentra.test';

export default defineConfig({
  testDir: './browser',
  testMatch: '**/*.pw.ts',
  outputDir: './browser/.artifacts/test-results',
  // The first navigation of a run pays Vite's on-demand dependency optimisation (~30 s cold on this machine).
  timeout: 60_000,
  expect: { timeout: 5_000 },
  forbidOnly: true,
  retries: 0,
  reporter: [['list']],
  use: {
    baseURL: FRONTEND_ORIGIN,
    trace: 'off',
    screenshot: 'only-on-failure',
    video: 'off',
    serviceWorkers: 'block',
  },
  projects: [
    { name: 'chromium-desktop', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } },
    { name: 'chromium-tablet', use: { ...devices['Desktop Chrome'], viewport: { width: 1024, height: 768 } } },
  ],
  webServer: {
    command: `pnpm exec vite --host 127.0.0.1 --port ${FRONTEND_PORT} --strictPort`,
    url: FRONTEND_ORIGIN,
    reuseExistingServer: false,
    timeout: 120_000,
    env: {
      VITE_ORQENTRA_API_URL: MOCK_API_ORIGIN,
      VITE_ORQENTRA_IAM_URL: MOCK_IAM_ORIGIN,
    },
  },
});
