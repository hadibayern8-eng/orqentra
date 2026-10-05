import { test, expect } from './harness';
import type { Page } from '@playwright/test';

/**
 * AF-5-H1 — HARNESS SMOKE. Proves the real-browser harness works: isolated Vite, real Chromium, mocked session and
 * API, fail-closed network, keyboard and focus observation, request-body inspection.
 *
 * It is NOT the AF-5 closeout. It deliberately stops after the type choice and proves nothing about review, create,
 * configuration, verification or connector rows; AF-5 owns those proofs and must run them itself.
 *
 * All data is synthetic: the connector type below is a made-up harness entry, not a production catalog row.
 */

const HARNESS_TYPE = {
  source_system: 'harness_source',
  display_name: 'Harness Source',
  connector_type: 'erp',
  capabilities: ['test_connection'],
  auth_methods: ['api_key'],
  transport_modes: ['polling'],
  default_polling_interval_sec: 300,
  declarable_event_types: [],
  required_event_types: [],
  initial_event_type_definitions: [],
  registration_defaults: {
    retry_policy: { max_retries: 1, backoff_strategy: 'linear', dlq_topic: 'harness.dlq' },
    rate_limit_policy: { max_requests_per_minute: 1, burst_ceiling: 1 },
    ues_mapping: {},
    version: '0.0-harness',
    backfill_supported: false,
    incremental_sync_supported: false,
  },
};

/** The element that currently has focus, described well enough to assert on. */
async function activeElement(page: Page) {
  return page.evaluate(() => {
    const el = document.activeElement as HTMLElement | null;
    return {
      tag: el?.tagName ?? null,
      testId: el?.getAttribute('data-testid') ?? null,
      insideDialog: !!el?.closest('[role="dialog"]'),
    };
  });
}

test.beforeEach(async ({ api }) => {
  api.signInAs('admin');
  api.api('GET', '/v1/connectors', { json: { data: [] } });
  api.api('GET', '/v1/connector-types', { json: { data: [HARNESS_TYPE] } });
});

test('harness: Add Connector dialog opens in real Chromium with a mocked catalog, traps and returns focus', async ({ page, api, browserName }) => {
  expect(browserName).toBe('chromium');
  await page.goto('/connectors');

  const add = page.getByRole('button', { name: 'Add Connector' });
  await expect(add).toBeVisible();
  await expect(add).toBeEnabled();

  await add.click();
  const dialog = page.getByRole('dialog', { name: 'Add Connector' });
  await expect(dialog).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(1);

  await expect(dialog.getByRole('radio', { name: /Harness Source/ })).toBeVisible();
  expect(api.callsTo('GET', '/v1/connector-types')).toHaveLength(1);

  // Fluent/Tabster focus entry — the thing jsdom could not show.
  await expect.poll(async () => (await activeElement(page)).insideDialog).toBe(true);

  await dialog.getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect.poll(async () => (await activeElement(page)).testId).toBe('add-connector');
});

test('harness: keyboard reaches Add Connector, selects a type, and Esc closes', async ({ page, api }) => {
  await page.goto('/connectors');
  const add = page.getByRole('button', { name: 'Add Connector' });
  await expect(add).toBeVisible();

  // Keyboard-only from the top of the document to the Add Connector button.
  let reached = false;
  for (let i = 0; i < 60 && !reached; i++) {
    await page.keyboard.press('Tab');
    reached = (await activeElement(page)).testId === 'add-connector';
  }
  expect(reached, 'Tab reaches Add Connector').toBe(true);

  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', { name: 'Add Connector' });
  await expect(dialog).toBeVisible();
  const radio = dialog.getByRole('radio', { name: /Harness Source/ });
  await expect(radio).toBeVisible();

  const next = dialog.getByRole('button', { name: 'Next' });
  await expect(next).toBeDisabled();

  // Move into the radio group by keyboard and select with Space.
  let onRadio = false;
  for (let i = 0; i < 10 && !onRadio; i++) {
    onRadio = await radio.evaluate(el => el === document.activeElement);
    if (!onRadio) await page.keyboard.press('Tab');
  }
  expect(onRadio, 'Tab reaches the connector type radio').toBe(true);
  await page.keyboard.press('Space');
  await expect(radio).toBeChecked();
  await expect(next).toBeEnabled();

  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect.poll(async () => (await activeElement(page)).testId).toBe('add-connector');

  // The type choice creates nothing.
  expect(api.calls.filter(c => c.method !== 'GET' && c.path !== '/v1/auth/refresh')).toEqual([]);
});

test('harness: request bodies, storage and console are inspectable in memory', async ({ page, api }) => {
  const SENTINEL = 'harness-sentinel-not-a-secret';
  api.api('POST', '/v1/harness-echo', call => ({ json: { data: { received: call.body?.length ?? 0 } } }));
  await page.goto('/connectors');
  await expect(page.getByRole('button', { name: 'Add Connector' })).toBeVisible();

  // A request issued from the page, through the same routing every app request uses.
  await page.evaluate(async ([origin, sentinel]) => {
    await fetch(`${origin}/v1/harness-echo`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ sentinel }) });
  }, ['http://api.orqentra.test', SENTINEL] as const);

  const echo = api.callsTo('POST', '/v1/harness-echo');
  expect(echo).toHaveLength(1);
  expect(echo[0].body).toContain(SENTINEL);

  const storage = await page.evaluate(() => ({
    local: Object.entries(localStorage), session: Object.entries(sessionStorage), url: location.href,
  }));
  expect(JSON.stringify(storage)).not.toContain(SENTINEL);
  expect(api.console.join('\n')).not.toContain(SENTINEL);
  expect(api.pageErrors).toEqual([]);
});

test('harness: an unexpected request is aborted and recorded, never continued', async ({ page, api }) => {
  await page.goto('/connectors');
  await expect(page.getByRole('button', { name: 'Add Connector' })).toBeVisible();

  const outcome = await page.evaluate(async () => {
    try { await fetch('https://vendor.example.com/v1/anything'); return 'reached'; } catch { return 'blocked'; }
  });
  expect(outcome).toBe('blocked');
  expect(api.unexpected).toEqual(['GET https://vendor.example.com/v1/anything']);

  // This test intentionally caused the escape attempt; clear it so teardown checks only what the APP did.
  api.unexpected.length = 0;
});

test('harness: the observed origins are only the isolated frontend and the mock origins', async ({ page, api }) => {
  await page.goto('/connectors');
  await page.getByRole('button', { name: 'Add Connector' }).click();
  await expect(page.getByRole('dialog', { name: 'Add Connector' })).toBeVisible();
  const allowed = new Set(['http://127.0.0.1:5199', 'ws://127.0.0.1:5199', 'http://api.orqentra.test', 'http://iam.orqentra.test']);
  for (const origin of api.origins) expect(allowed.has(origin), origin).toBe(true);
  expect(api.origins.has('http://127.0.0.1:5199')).toBe(true);
  expect(api.origins.has('http://api.orqentra.test')).toBe(true);
});
