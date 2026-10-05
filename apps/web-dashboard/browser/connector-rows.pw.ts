import { test, expect } from './harness';
import { ConnectorWorld, gate } from './connectorWorld';
import { installModalProbe, expectCleanModalHistory, expectSettledFocus, expectNoHorizontalOverflow } from './modalProbe';
import type { Locator, Page } from '@playwright/test';

/**
 * AF-5 — CONNECTOR ROWS IN REAL CHROMIUM: AF-4's capability-driven generic row (Business Central), Odoo's specialised
 * row, same-source instance isolation and capability failure. Synthetic connectors only; every capability set comes
 * from the per-connector capabilities mock, never from source_system.
 */

const BC_SOURCE = 'dynamics365_business_central';
const BC_A = 'bcbcbcbc-0000-4000-8000-0000000000a5';
const BC_B = 'bcbcbcbc-0000-4000-8000-0000000000b5';
const ODOO = '0d000d00-0000-4000-8000-0000000000a5';
const BC_CAPABILITIES = ['discovery', 'incremental_sync', 'sync', 'test_connection'];

let world: ConnectorWorld;

test.beforeEach(async ({ page, api }) => {
  world = new ConnectorWorld(api);
  world.install();
  await installModalProbe(page);
});

test.afterEach(async ({ page }) => {
  await expectCleanModalHistory(page);
});

const row = (page: Page, id: string) => page.getByTestId(`connector-row-${id}`);

/**
 * Capability reads for one connector after its row loaded. The isolated server is Vite DEV, where React StrictMode mounts
 * effects twice, so a load is one or two requests (the first answer is discarded by AF-4's stale-response guard); a
 * production build sends one, which the Vitest suites pin. What matters here: every read targets this id, and the
 * count stays put afterwards — no polling, no automatic retry.
 */
async function expectCapabilityReadsSettled(page: Page, api: import('./harness').MockApi, id: string) {
  const reads = () => api.callsTo('GET', `/v1/connectors/${id}/capabilities`).length;
  const n = reads();
  expect(n, 'capability reads after load').toBeGreaterThanOrEqual(1);
  expect(n, 'capability reads after load (StrictMode dev double-mount at most)').toBeLessThanOrEqual(2);
  await page.waitForTimeout(400);
  expect(reads(), 'no further capability reads').toBe(n);
  return n;
}

/** The control is the topmost element at its own centre — nothing covers it (the 1024px collapsed-column defect). */
async function expectHittable(locator: Locator, label: string) {
  await locator.scrollIntoViewIfNeeded();
  const hit = await locator.evaluate(el => {
    const r = el.getBoundingClientRect();
    const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return !!top && (top === el || el.contains(top));
  });
  expect(hit, `${label} is not covered by another element`).toBe(true);
}

/** The element does not spill out of the table cell that contains it. */
async function expectInsideCell(locator: Locator) {
  const spill = await locator.evaluate(el => {
    const cell = el.closest('td')!.getBoundingClientRect();
    const r = el.getBoundingClientRect();
    return Math.max(0, r.right - cell.right);
  });
  expect(spill, 'message stays inside its cell').toBeLessThanOrEqual(1);
}

/** No two visible buttons in the region overlap, every one is hittable, and each sits inside the viewport. */
async function expectButtonsLaidOut(page: Page, region: Locator) {
  await region.scrollIntoViewIfNeeded();
  const boxes = (await Promise.all((await region.getByRole('button').all()).map(b => b.boundingBox()))).filter(Boolean) as
    { x: number; y: number; width: number; height: number }[];
  const vw = page.viewportSize()!.width;
  for (const b of boxes) expect(b.x + b.width, 'button inside the viewport').toBeLessThanOrEqual(vw + 0.5);
  for (const [i, button] of (await region.getByRole('button').all()).entries()) await expectHittable(button, `button ${i}`);
  for (let i = 0; i < boxes.length; i++) {
    for (let j = i + 1; j < boxes.length; j++) {
      const a = boxes[i], c = boxes[j];
      const overlap = a.x < c.x + c.width - 0.5 && c.x < a.x + a.width - 0.5 && a.y < c.y + c.height - 0.5 && c.y < a.y + a.height - 0.5;
      expect(overlap, `buttons ${i} and ${j} do not overlap`).toBe(false);
    }
  }
}

test('Business Central: the generic row offers exactly Test / Discovery / Sync from its capabilities — no Backfill, no Polling', async ({ page, api }) => {
  world.seed({ connector_id: BC_A, source_system: BC_SOURCE, capabilities: BC_CAPABILITIES });
  await page.goto('/connectors');
  const bc = row(page, BC_A);
  const actions = bc.getByTestId(`generic-actions-${BC_A}`);
  await expect(actions.getByRole('button', { name: 'Test Connection' })).toBeVisible();
  await expect(actions.getByRole('button', { name: 'Run Discovery' })).toBeVisible();
  await expect(actions.getByRole('button', { name: 'Sync Now' })).toBeVisible();
  await expect(actions.getByRole('button')).toHaveCount(3);
  await expect(bc.getByRole('button', { name: 'Configure' })).toBeVisible();
  await expect(bc.getByRole('button', { name: /incremental/i })).toHaveCount(0);
  await expect(bc).not.toContainText(/backfill|rebuild events|polling|schedul/i);
  await expect(bc.getByTestId('generic-action-hint')).toHaveText('Sync Now fetches recent changes.');
  await expectCapabilityReadsSettled(page, api, BC_A);
  await expectButtonsLaidOut(page, bc);
  const column = await bc.locator('td').first().evaluate(td => (td as HTMLElement).clientWidth);
  expect(column, 'the Connector column keeps a usable width').toBeGreaterThanOrEqual(200);
  await expectNoHorizontalOverflow(page);
});

test('Business Central operations: one fenced, announced, body-less request per activation; focus stays; no retry', async ({ page, api }) => {
  world.seed({ connector_id: BC_A, source_system: BC_SOURCE, capabilities: BC_CAPABILITIES });
  await page.goto('/connectors');
  const actions = page.getByTestId(`generic-actions-${BC_A}`);
  const testBtn = actions.getByRole('button', { name: 'Test Connection' });
  await expect(testBtn).toBeVisible();

  const hold = gate();
  world.holds.test = hold.promise;
  await testBtn.focus();
  await page.keyboard.press('Enter');
  const pendingBtn = actions.getByRole('button', { name: 'Testing…' });
  await expect(pendingBtn).toHaveAttribute('aria-busy', 'true');
  await expect(pendingBtn).toHaveAttribute('aria-disabled', 'true');
  await expect(actions.getByTestId('generic-operation-status')).toHaveText('Testing connection…');
  await expect(actions.getByRole('button', { name: 'Sync Now' })).toHaveAttribute('aria-disabled', 'true');
  await page.keyboard.press('Enter');
  await pendingBtn.click({ force: true });
  hold.release();
  await expect(actions.getByTestId('generic-feedback')).toHaveText('Connection test succeeded.');
  await expectSettledFocus(page, f => f.testId === 'generic-test-btn', 'row operation start → completion');

  const tests = api.callsTo('POST', `/v1/connectors/${BC_A}/test-connection`);
  expect(tests).toHaveLength(1);
  expect(tests[0].body).toBeNull();

  const syncHold = gate();
  world.holds.sync = syncHold.promise;
  await actions.getByRole('button', { name: 'Sync Now' }).dblclick();
  await expect(actions.getByTestId('generic-operation-status')).toHaveText('Sync in progress…');
  syncHold.release();
  await expect(actions.getByTestId('generic-feedback')).toHaveText('Sync complete: 4 record(s) fetched, 3 published, 1 skipped.');
  await expectInsideCell(actions.getByTestId('generic-feedback'));
  await page.waitForTimeout(400);
  const syncs = api.callsTo('POST', `/v1/connectors/${BC_A}/sync`);
  expect(syncs).toHaveLength(1);
  expect(syncs[0].body).toBeNull();
  expect(api.calls.filter(c => c.path.endsWith('/backfill'))).toEqual([]);
});

test('an operation refused with 403 is reported safely and never retried', async ({ page, api }) => {
  world.seed({ connector_id: BC_A, source_system: BC_SOURCE, capabilities: BC_CAPABILITIES });
  api.api('POST', `/v1/connectors/${BC_A}/sync`, { status: 403, json: { errors: [{ code: 'FORBIDDEN', message: 'Policy ConnectorOperate failed for role analyst at Orqentra.Auth' }] } });
  await page.goto('/connectors');
  const actions = page.getByTestId(`generic-actions-${BC_A}`);
  await actions.getByRole('button', { name: 'Sync Now' }).click();
  const feedback = actions.getByTestId('generic-feedback');
  await expect(feedback).toHaveText("You don't have permission to perform this action.");
  await expect(feedback).toHaveAttribute('role', 'alert');
  await expect(page.locator('body')).not.toContainText(/Policy ConnectorOperate|Orqentra\.Auth/);
  await page.waitForTimeout(400);
  expect(api.callsTo('POST', `/v1/connectors/${BC_A}/sync`)).toHaveLength(1);
});

test('Odoo keeps its specialised row; the generic row and capability route are not used for it', async ({ page, api }) => {
  world.seed({ connector_id: ODOO, source_system: 'odoo', capabilities: ['backfill', 'discovery', 'incremental_sync', 'polling', 'sync', 'test_connection'] });
  world.seed({ connector_id: BC_A, source_system: BC_SOURCE, capabilities: BC_CAPABILITIES });
  await page.goto('/connectors');
  const odoo = row(page, ODOO);
  await expect(odoo.getByTestId('odoo-actions')).toBeVisible();
  await expect(odoo.getByTestId(`generic-actions-${ODOO}`)).toHaveCount(0);
  // Odoo's buttons are named by their tooltips (relationship="label"), an existing property of that row; by test id.
  for (const id of ['configure-connector', 'odoo-test-btn', 'odoo-sync-btn', 'odoo-run-discovery-btn', 'odoo-backfill-btn']) {
    await expect(odoo.getByTestId(id)).toBeVisible();
  }
  await expect(odoo.getByTestId('odoo-test-btn')).toHaveText('Test Connection');
  await expect(odoo.getByTestId('odoo-backfill-btn')).toHaveText('Rebuild Events');
  // The two rows are separate instances with their own kinds of actions.
  await expect(row(page, BC_A).getByTestId(`generic-actions-${BC_A}`)).toBeVisible();
  await expect(row(page, BC_A).getByTestId('odoo-actions')).toHaveCount(0);
  expect(api.callsTo('GET', `/v1/connectors/${ODOO}/capabilities`)).toHaveLength(0);
  await expectButtonsLaidOut(page, odoo);
});

test('two same-source connectors: separate capability answers, busy and result state; an operation on B targets B only', async ({ page, api }) => {
  world.seed({ connector_id: BC_A, source_system: BC_SOURCE, capabilities: ['test_connection'] });
  world.seed({ connector_id: BC_B, source_system: BC_SOURCE, capabilities: BC_CAPABILITIES });
  await page.goto('/connectors');
  const a = page.getByTestId(`generic-actions-${BC_A}`);
  const b = page.getByTestId(`generic-actions-${BC_B}`);
  await expect(a.getByRole('button')).toHaveCount(1);
  await expect(b.getByRole('button')).toHaveCount(3);
  await expectCapabilityReadsSettled(page, api, BC_A);
  await expectCapabilityReadsSettled(page, api, BC_B);

  const hold = gate();
  world.holds.test = hold.promise;
  await b.getByRole('button', { name: 'Test Connection' }).click();
  await expect(b.getByTestId('generic-operation-status')).toHaveText('Testing connection…');
  await expect(a.getByTestId('generic-operation-status')).toHaveText('');
  await expect(a.getByRole('button', { name: 'Test Connection' })).not.toHaveAttribute('aria-disabled', 'true');
  hold.release();
  await expect(b.getByTestId('generic-feedback')).toHaveText('Connection test succeeded.');
  await expect(a.getByTestId('generic-feedback')).toHaveCount(0);
  expect(api.callsTo('POST', /\/test-connection$/).map(c => c.path)).toEqual([`/v1/connectors/${BC_B}/test-connection`]);
});

test('capability failure fails closed: no guessed actions, Configure kept, explicit Retry', async ({ page, api }) => {
  world.seed({ connector_id: BC_A, source_system: BC_SOURCE, capabilities: BC_CAPABILITIES });
  world.capabilityFailure.add(BC_A);
  await page.goto('/connectors');
  const bc = row(page, BC_A);
  const alert = bc.getByTestId('generic-capabilities-error');
  await expect(alert).toHaveAttribute('role', 'alert');
  await expect(alert).toContainText('Connector actions are unavailable');
  await expect(alert).not.toContainText(/synthetic failure|INTERNAL|500/);
  await expectHittable(bc.getByRole('button', { name: 'Retry' }), 'capability Retry');
  await expectInsideCell(alert);
  for (const name of ['Test Connection', 'Run Discovery', 'Sync Now']) await expect(bc.getByRole('button', { name })).toHaveCount(0);
  await expect(bc.getByRole('button', { name: 'Configure' })).toBeVisible();
  const before = await expectCapabilityReadsSettled(page, api, BC_A);

  world.capabilityFailure.delete(BC_A);
  await bc.getByRole('button', { name: 'Retry' }).click();
  await expect(bc.getByRole('button', { name: 'Sync Now' })).toBeVisible();
  expect(api.callsTo('GET', `/v1/connectors/${BC_A}/capabilities`), 'one explicit Retry = one read').toHaveLength(before + 1);
});
