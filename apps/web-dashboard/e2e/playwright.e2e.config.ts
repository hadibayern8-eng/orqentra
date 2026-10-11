import { defineConfig, devices } from '@playwright/test';

/**
 * S13-8 — DISPOSABLE CROSS-SERVICE E2E (real browser → real disposable orqentra-api → real PostgreSQL V044 ← real
 * persistent orqentra-resolve ← real Kafka). Run ONLY by scripts/test-entity-registry-e2e-harness.ps1, which builds the
 * disposable stack and passes its coordinates through S138_* environment variables; without them every test refuses.
 *
 * Kept OUT of the default browser suite (browser/, playwright.config.ts): this config has its own testDir, its own
 * isolated Vite port (5197 — never 5174, never 5199) and one worker, because the scenarios share one stateful stack.
 *
 * The dashboard's API base URL is the REAL disposable API origin. The fail-closed gate in e2e/support/network.ts
 * forwards every allowed request there unchanged and adds only the CORS headers the browser needs (the API's own CORS
 * policy is Development-only and names the operator's 5174 port; S13-8 changes no production configuration).
 */

const FRONTEND_PORT = Number(process.env.S138_FRONTEND_PORT ?? '5197');
export const FRONTEND_ORIGIN = `http://127.0.0.1:${FRONTEND_PORT}`;

export default defineConfig({
  testDir: '.',
  testMatch: '**/*.e2e.pw.ts',
  outputDir: './.artifacts/test-results',
  timeout: 600_000,
  expect: { timeout: 20_000 },
  forbidOnly: true,
  retries: 0,
  workers: 1,
  fullyParallel: false,
  reporter: [['list']],
  use: {
    baseURL: FRONTEND_ORIGIN,
    trace: 'off',
    screenshot: 'only-on-failure',
    video: 'off',
    serviceWorkers: 'block',
  },
  projects: [
    { name: 's138-desktop', testMatch: '**/entity-registry.e2e.pw.ts', use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } },
    {
      name: 's138-tablet',
      testMatch: '**/entity-registry-tablet.e2e.pw.ts',
      dependencies: ['s138-desktop'],
      use: { ...devices['Desktop Chrome'], viewport: { width: 1024, height: 768 } },
    },
  ],
  webServer: {
    command: `pnpm exec vite --host 127.0.0.1 --port ${FRONTEND_PORT} --strictPort`,
    cwd: '..',
    url: FRONTEND_ORIGIN,
    reuseExistingServer: false,
    timeout: 180_000,
    env: {
      VITE_ORQENTRA_API_URL: process.env.S138_API_ORIGIN ?? 'http://api.s138-unconfigured.test',
      VITE_ORQENTRA_IAM_URL: process.env.S138_IAM_ORIGIN ?? 'http://iam.s138-unconfigured.test',
    },
  },
});
