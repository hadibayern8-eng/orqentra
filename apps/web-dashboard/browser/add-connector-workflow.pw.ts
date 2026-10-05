import { randomUUID } from 'node:crypto';
import { test, expect, type MockApi } from './harness';
import { ConnectorWorld, gate, northwindType, multiChoiceType } from './connectorWorld';
import {
  installModalProbe, expectCleanModalHistory, focusInfo, expectSettledFocus, tabTo, expectTabCycleInsideDialog,
  expectNoHorizontalOverflow, type FocusInfo,
} from './modalProbe';
import type { Locator, Page } from '@playwright/test';

/**
 * AF-5 — THE ADD CONNECTOR WORKFLOW IN REAL CHROMIUM, against the synthetic ConnectorWorld only.
 *
 * Runs in both projects (desktop 1440x900, tablet 1024x768). Every request is answered by the H1 harness's mocks; any
 * other request fails the test in fixture teardown. The secret is a per-test synthetic sentinel.
 */

const CREATED = 'c0ffee00-0000-4000-8000-0000000000a5';
const inDialog = (title: string) => (f: FocusInfo) => f.dialog === title && f.tag !== 'BODY';

let world: ConnectorWorld;

test.beforeEach(async ({ page, api }) => {
  world = new ConnectorWorld(api);
  world.install();
  await installModalProbe(page);
});

test.afterEach(async ({ page }) => {
  await expectCleanModalHistory(page);
});

async function expectInViewport(page: Page, locator: Locator, label: string) {
  const box = await locator.boundingBox();
  const vp = page.viewportSize()!;
  expect(box, `${label} has a box`).not.toBeNull();
  expect(box!.x, `${label} left edge`).toBeGreaterThanOrEqual(0);
  expect(box!.y, `${label} top edge`).toBeGreaterThanOrEqual(0);
  expect(box!.x + box!.width, `${label} right edge`).toBeLessThanOrEqual(vp.width + 0.5);
  expect(box!.y + box!.height, `${label} bottom edge`).toBeLessThanOrEqual(vp.height + 0.5);
}

/** Dialog surface inside the viewport, its actions reachable, nothing overflowing sideways. */
async function expectDialogFits(page: Page, dialog: Locator, primary: Locator) {
  await expectInViewport(page, dialog, 'dialog surface');
  await primary.scrollIntoViewIfNeeded();
  await expect(primary).toBeInViewport();
  await expectNoHorizontalOverflow(page);
  const overflowX = await dialog.evaluate(el => el.scrollWidth - el.clientWidth);
  expect(overflowX, 'dialog has no horizontal overflow').toBeLessThanOrEqual(1);
}

async function storageAndLocation(page: Page) {
  return page.evaluate(() => JSON.stringify({
    href: location.href, historyLength: history.length,
    local: Object.entries(localStorage), session: Object.entries(sessionStorage),
  }));
}

/** Every input's live value plus the serialized DOM: what a page could still disclose. */
async function domDisclosure(page: Page) {
  return page.evaluate(() => document.documentElement.outerHTML
    + Array.from(document.querySelectorAll('input, textarea')).map(i => (i as HTMLInputElement).value).join('|'));
}

function bodiesExcept(api: MockApi, keep: (path: string, method: string) => boolean) {
  return api.calls.filter(c => !keep(c.path, c.method)).map(c => `${c.method} ${c.path}${c.search} ${c.body ?? ''} ${JSON.stringify(c.headers)}`).join('\n');
}

test('AF-1 entry: keyboard opens one accessible dialog, loading is announced, server order is kept, Esc and Close return focus', async ({ page, api }) => {
  const catalogHold = gate();
  world.holds.catalog = catalogHold.promise;
  await page.goto('/connectors');

  const add = page.getByRole('button', { name: 'Add Connector' });
  await expect(add).toBeEnabled();
  await tabTo(page, f => f.testId === 'add-connector', 'Add Connector');
  await page.keyboard.press('Enter');

  const dialog = page.getByRole('dialog', { name: 'Add Connector' });
  await expect(dialog).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(1);
  await expect(dialog).toHaveAccessibleDescription('Choose the system you want to connect.');
  await expectSettledFocus(page, inDialog('Add Connector'), 'page → Add dialog');

  // Loading is a status, announced while the catalog is held open.
  await expect(dialog.getByRole('status')).toContainText('Loading connector types');
  catalogHold.release();

  const radios = dialog.getByRole('radio');
  await expect(radios).toHaveCount(2);
  await expect(radios.nth(0)).toHaveAccessibleName(new RegExp(northwindType().display_name.slice(0, 20)));
  await expect(radios.nth(1)).toHaveAccessibleName(new RegExp(multiChoiceType().display_name));

  const next = dialog.getByRole('button', { name: 'Next' });
  await expect(next).toBeDisabled();
  await tabTo(page, f => f.tag === 'INPUT' && f.dialog === 'Add Connector', 'first connector type radio');
  await page.keyboard.press('ArrowDown');
  await expect(radios.nth(1)).toBeChecked();
  await page.keyboard.press('ArrowUp');
  await expect(radios.nth(0)).toBeChecked();
  await expect(next).toBeEnabled();
  await expectDialogFits(page, dialog, next);

  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expectSettledFocus(page, f => f.testId === 'add-connector', 'Esc → Add Connector');

  // Close button path, by keyboard.
  await page.keyboard.press('Enter');
  await expect(dialog).toBeVisible();
  await tabTo(page, f => f.testId === 'add-connector-close', 'Close');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expectSettledFocus(page, f => f.testId === 'add-connector', 'Close → Add Connector');

  expect(api.calls.filter(c => c.method !== 'GET' && c.path !== '/v1/auth/refresh'), 'type choice mutates nothing').toEqual([]);
});

test('representative keyboard-only workflow: type → review → Create → configure → Verify → Discovery → declare → Finish', async ({ page, api }) => {
  const SECRET = `af5-synthetic-sentinel-${randomUUID()}`;
  const ledger: Record<string, FocusInfo> = {};
  const note = async (step: string) => { ledger[step] = await focusInfo(page); };

  await page.goto('/connectors');
  await expect(page.getByText(/coming soon/i)).toHaveCount(0);
  await tabTo(page, f => f.testId === 'add-connector', 'Add Connector');
  await page.keyboard.press('Space');
  const add = page.getByRole('dialog', { name: 'Add Connector' });
  await expect(add.getByRole('radio')).toHaveCount(2);
  await note('page → Add dialog');

  // TYPE
  await tabTo(page, f => f.tag === 'INPUT' && f.dialog === 'Add Connector', 'connector type radio');
  await page.keyboard.press('Space');
  await expect(add.getByRole('radio').nth(0)).toBeChecked();
  await tabTo(page, f => f.testId === 'add-connector-next', 'Next');
  await page.keyboard.press('Enter');

  // REVIEW
  const review = add.getByTestId('registration-review');
  await expect(review.getByRole('heading', { name: 'Registration review' })).toBeVisible();
  await expect(add).toHaveAccessibleDescription(/Nothing is created until you select Create\./);
  await expectSettledFocus(page, inDialog('Add Connector'), 'type → review');
  await note('type → review');
  await expect(review.getByTestId('registration-auth-fixed')).toHaveText('oauth2 (set by the platform)');
  await expect(review.getByTestId('registration-transport-fixed')).toHaveText('polling (set by the platform)');
  await expect(review.getByTestId('registration-polling-interval')).toHaveText('300 seconds (platform default)');
  const required = review.getByRole('checkbox', { name: 'nw_order_upserted (required)' });
  const initial = review.getByRole('checkbox', { name: 'nw_invoice_posted (included by default)' });
  const optCustomer = review.getByRole('checkbox', { name: 'nw_customer_snapshot' });
  const optVendor = review.getByRole('checkbox', { name: 'nw_vendor_snapshot' });
  for (const locked of [required, initial]) {
    await expect(locked).toBeChecked();
    await expect(locked).toBeDisabled();
    await expect(locked).toHaveAccessibleDescription(/Required and default event types are always included/);
  }
  await expect(optCustomer).not.toBeChecked();
  await expect(optVendor).not.toBeChecked();
  // Optional types are keyboard-operable: on, then off again (the main flow keeps the customer type undeclared).
  await tabTo(page, f => f.name === 'nw_vendor_snapshot', 'optional event type');
  await page.keyboard.press('Space');
  await expect(optVendor).toBeChecked();
  await page.keyboard.press('Space');
  await expect(optVendor).not.toBeChecked();
  // No free text, no JSON editor, no organization or credential field anywhere in the review.
  await expect(add.locator('input[type="text"], input:not([type]), textarea, [contenteditable="true"]')).toHaveCount(0);
  await expect(add.getByText(/organization|credential_ref/i)).toHaveCount(0);
  expect(api.callsTo('POST', '/v1/connectors'), 'nothing persists before Create').toHaveLength(0);
  const createBtn = add.getByRole('button', { name: 'Create' });
  await expectDialogFits(page, add, createBtn);

  // CREATE — held open so the pending state and the double-activation fence can be observed.
  const createHold = gate();
  world.holds.create = createHold.promise;
  await tabTo(page, f => f.testId === 'registration-create', 'Create');
  await page.keyboard.press('Enter');
  await expect(add.getByRole('status')).toContainText('Creating connector');
  await page.keyboard.press('Enter');
  await page.keyboard.press('Space');
  createHold.release();

  const posts = api.callsTo('POST', '/v1/connectors');
  await expect.poll(() => posts.length).toBe(1);
  const body = JSON.parse(posts[0].body!) as Record<string, unknown>;
  expect(Object.keys(body).sort()).toEqual([
    'auth_method', 'backfill_supported', 'connector_type', 'event_type_definitions', 'incremental_sync_supported',
    'polling_interval_sec', 'rate_limit_policy', 'retry_policy', 'source_system', 'transport_mode', 'ues_mapping', 'version',
  ]);
  const type = northwindType();
  expect(body.source_system).toBe(type.source_system);
  expect(body.version).toBe(type.registration_defaults.version);
  expect(body.retry_policy).toEqual(type.registration_defaults.retry_policy);
  expect((body.event_type_definitions as { event_type: string }[]).map(d => d.event_type)).toEqual(['nw_order_upserted', 'nw_invoice_posted']);
  expect(posts[0].body).not.toContain(SECRET);

  // CREATE → CONFIGURE: Add unmounts, configuration opens as a separate single dialog for the RETURNED id.
  const config = page.getByRole('dialog', { name: 'Connector configuration' });
  await expect(config).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(1);
  await expect(config.getByTestId('config-intro')).toBeVisible();
  await expectSettledFocus(page, inDialog('Connector configuration'), 'Create → configuration');
  await note('Create → configuration');
  expect(api.callsTo('GET', `/v1/connectors/${CREATED}/configuration`)).toHaveLength(1);
  await expect.poll(() => api.callsTo('GET', '/v1/connectors').length, 'Create refreshed the list').toBeGreaterThanOrEqual(2);
  await expectTabCycleInsideDialog(page);

  // Labels are associated; required fields say so.
  await expect(config.getByRole('textbox', { name: /Service URL/ })).toBeVisible();
  await expect(config.getByRole('textbox', { name: /Company/ })).toHaveAttribute('required', '');

  // A first Save with nothing entered, held open past the probe's grace period: the pending Save keeps focus inside the
  // dialog, then the server's field errors are associated with their fields.
  const invalidSaveHold = gate();
  world.holds.save = invalidSaveHold.promise;
  await tabTo(page, f => f.testId === 'config-save', 'Save');
  await page.keyboard.press('Enter');
  await page.waitForTimeout(400);
  invalidSaveHold.release();
  const urlInput = config.getByRole('textbox', { name: /Service URL/ });
  await expect(urlInput).toHaveAttribute('aria-invalid', 'true');
  await expect(urlInput).toHaveAccessibleDescription(/Service URL is required\./);
  await expect(config.getByRole('alert').filter({ hasText: 'Service URL is required.' })).toBeVisible();

  // Fill by keyboard.
  await tabTo(page, f => f.testId === 'config-input-base_url', 'Service URL', { shift: true });
  await page.keyboard.type('https://northwind.harness.test/api');
  await tabTo(page, f => f.testId === 'config-input-company', 'Company');
  await page.keyboard.type('Harness Co');
  await tabTo(page, f => f.testId === 'secret-set-client_secret', 'Set secret');
  await page.keyboard.press('Enter');
  const secretInput = config.getByTestId('secret-input-client_secret');
  await expect(secretInput).toHaveAttribute('type', 'password');
  await tabTo(page, f => f.testId === 'secret-input-client_secret', 'secret input', { shift: true });
  await page.keyboard.type(SECRET);

  // SAVE — pending announced, then CONFIGURE → VERIFY.
  const saveHold = gate();
  world.holds.save = saveHold.promise;
  await tabTo(page, f => f.testId === 'config-save', 'Save');
  await page.keyboard.press('Enter');
  await expect(config.getByTestId('config-save')).toBeDisabled();
  saveHold.release();

  const verify = page.getByRole('dialog', { name: 'Verify connector' });
  await expect(verify).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(1);
  await expectSettledFocus(page, inDialog('Verify connector'), 'configuration → Verify');
  await note('configuration → Verify');
  await expect(verify).toHaveAccessibleDescription(/Nothing here syncs data\./);
  await expect(verify.getByTestId('verify-status')).toHaveText('Configured, not yet tested.');
  expect(api.callsTo('POST', `/v1/connectors/${CREATED}/test-connection`), 'no automatic Test').toHaveLength(0);
  expect(await domDisclosure(page), 'secret gone from the DOM after save').not.toContain(SECRET);

  // TEST CONNECTION — explicit, single, pending announced.
  const testHold = gate();
  world.holds.test = testHold.promise;
  await tabTo(page, f => f.testId === 'verify-test-connection', 'Test Connection');
  await page.keyboard.press('Enter');
  await expect(verify.getByTestId('verify-testing')).toHaveAttribute('role', 'status');
  await page.keyboard.press('Enter');
  testHold.release();
  await expect(verify.getByTestId('verify-status')).toHaveText('Connection verified.');
  await expect(verify.getByTestId('verify-test-result')).toHaveText(/Connection verified\./);
  expect(api.callsTo('POST', `/v1/connectors/${CREATED}/test-connection`)).toHaveLength(1);
  await expectSettledFocus(page, inDialog('Verify connector'), 'Test completion');
  await note('Test completion');

  // DISCOVERY — offered now, not run on its own.
  expect(api.callsTo('POST', `/v1/connectors/${CREATED}/discovery`)).toHaveLength(0);
  const discoveryHold = gate();
  world.holds.discovery = discoveryHold.promise;
  await tabTo(page, f => f.testId === 'discovery-run', 'Run Discovery');
  await page.keyboard.press('Enter');
  await expect(verify.getByTestId('discovery-running')).toHaveAttribute('role', 'status');
  await page.keyboard.press('Enter');
  discoveryHold.release();
  await expect(verify.getByTestId('discovery-result')).toContainText('Discovery completed: 5 discovered, 3 recommended for sync.');
  const missing = verify.getByRole('list', { name: 'Event types not yet declared' });
  await expect(missing.getByRole('listitem')).toHaveText(['nw_customer_snapshot']);
  expect(api.callsTo('POST', `/v1/connectors/${CREATED}/discovery`)).toHaveLength(1);
  expect(api.callsTo('PUT', `/v1/connectors/${CREATED}`), 'nothing declared yet').toHaveLength(0);
  await expectSettledFocus(page, inDialog('Verify connector'), 'Discovery state');
  await note('Discovery state');
  const declare = verify.getByRole('button', { name: 'Declare missing event types' });
  await expectDialogFits(page, verify, declare);

  // DECLARE — re-read, additive merge, exactly one PUT, no fence field.
  const declareHold = gate();
  world.holds.declare = declareHold.promise;
  const readsBefore = api.callsTo('GET', `/v1/connectors/${CREATED}`).length;
  await tabTo(page, f => f.testId === 'declare-missing', 'Declare');
  await page.keyboard.press('Enter');
  await expect(verify.getByTestId('declaration-pending')).toHaveAttribute('role', 'status');
  declareHold.release();
  await expect(verify.getByTestId('declaration-result')).toContainText('Declarations updated. Added:');
  await expect(verify.getByTestId('declaration-result')).toHaveAttribute('role', 'status');
  expect(api.callsTo('GET', `/v1/connectors/${CREATED}`).length, 'declaration re-read').toBe(readsBefore + 1);
  const puts = api.callsTo('PUT', `/v1/connectors/${CREATED}`);
  expect(puts).toHaveLength(1);
  const declared = JSON.parse(puts[0].body!) as { event_type_definitions: { event_type: string }[] };
  expect(Object.keys(declared)).toEqual(['event_type_definitions']);
  expect(declared.event_type_definitions.map(d => d.event_type)).toEqual(['nw_order_upserted', 'nw_invoice_posted', 'nw_customer_snapshot']);
  expect(declared.event_type_definitions[2]).toEqual(northwindType().declarable_event_types[2]);
  expect(puts[0].body).not.toMatch(/fence|generation/i);
  expect(api.callsTo('POST', `/v1/connectors/${CREATED}/discovery`), 'Discovery not re-run').toHaveLength(1);
  await expect(verify.getByRole('button', { name: 'Run Discovery again' })).toBeVisible();
  await expectSettledFocus(page, inDialog('Verify connector'), 'declaration completion');
  await note('declaration completion');

  // FINISH — truthful completion, the connector stays, focus lands on a logical page target.
  await tabTo(page, f => f.testId === 'verify-finish', 'Finish');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  const notice = page.getByTestId('add-connector-notice');
  await expect(notice).toHaveText('Connection verified. Discovery completed. Declarations updated.');
  await expect(notice).toHaveAttribute('role', 'status');
  await expect(page.getByText(/sync completed|backfill completed|polling scheduled|fully operational/i)).toHaveCount(0);
  await expect(page.getByTestId(`connector-row-${CREATED}`)).toBeVisible();
  await expectSettledFocus(page, f => f.tag !== 'BODY' && f.dialog === null, 'final Close → page');
  await note('final Close → page');

  // No operation beyond what the user asked for.
  expect(api.calls.filter(c => /\/(sync|backfill)$/.test(c.path))).toEqual([]);
  expect(api.calls.filter(c => c.method === 'DELETE')).toEqual([]);

  // SECRET: only in the one configuration PUT that set it.
  const configPuts = api.callsTo('PUT', `/v1/connectors/${CREATED}/configuration`).filter(c => c.body?.includes(SECRET));
  expect(configPuts).toHaveLength(1);
  expect(JSON.parse(configPuts[0].body!).secrets).toEqual([{ key: 'client_secret', action: 'set', value: SECRET }]);
  expect(bodiesExcept(api, (p, m) => m === 'PUT' && p.endsWith('/configuration'))).not.toContain(SECRET);
  expect(await storageAndLocation(page)).not.toContain(SECRET);
  expect(page.url()).not.toContain(SECRET);
  expect(api.console.join('\n')).not.toContain(SECRET);
  expect(api.pageErrors).toEqual([]);
  expect(await domDisclosure(page)).not.toContain(SECRET);

  // NETWORK: only the isolated frontend (HTTP + Vite HMR socket) and the two mock origins were ever contacted.
  const allowed = ['http://127.0.0.1:5199', 'ws://127.0.0.1:5199', 'http://api.orqentra.test', 'http://iam.orqentra.test'];
  for (const origin of api.origins) expect(allowed, `observed origin ${origin}`).toContain(origin);
  expect(api.unexpected).toEqual([]);

  console.log(`[AF-5 focus ledger ${test.info().project.name}] ${JSON.stringify(ledger)}`);
  console.log(`[AF-5 observed origins ${test.info().project.name}] ${JSON.stringify([...api.origins].sort())}`);
});

test('failed Test Connection keeps the connector, offers explicit Retry and Edit, and never retries', async ({ page, api }) => {
  world.testOutcome = 'failed';
  world.seed({
    connector_id: CREATED, source_system: 'northwind_erp', capabilities: northwindType().capabilities,
    config: { revision: 0, verifiedRevision: null, adoption: 'unconfigured', values: {}, secretConfigured: false },
  });
  world.nextId = 'c0ffee00-0000-4000-8000-0000000000b6';
  const id = world.nextId;
  await page.goto('/connectors');
  await page.getByRole('button', { name: 'Add Connector' }).click();
  const add = page.getByRole('dialog', { name: 'Add Connector' });
  await add.getByRole('radio').nth(0).check();
  await add.getByRole('button', { name: 'Next' }).click();
  await add.getByRole('button', { name: 'Create' }).click();
  const config = page.getByRole('dialog', { name: 'Connector configuration' });
  await config.getByRole('textbox', { name: /Service URL/ }).fill('https://northwind.harness.test/api');
  await config.getByRole('textbox', { name: /Company/ }).fill('Harness Co');
  await config.getByTestId('secret-set-client_secret').click();
  await config.getByTestId('secret-input-client_secret').fill(`af5-synthetic-${randomUUID()}`);
  await config.getByTestId('config-save').click();

  const verify = page.getByRole('dialog', { name: 'Verify connector' });
  await verify.getByRole('button', { name: 'Test Connection' }).click();
  const result = verify.getByTestId('verify-test-result');
  await expect(result).toContainText('Connection test failed.');
  await expect(result).toHaveAttribute('role', 'alert');
  await expect(result).not.toContainText(/stack|exception|at \w+\.|vault|credential_ref/i);
  await expect(verify.getByTestId('verify-status')).toHaveText('Connection not verified.');
  await expect(verify.getByRole('button', { name: 'Retry Test Connection' })).toBeEnabled();
  await expect(verify.getByRole('button', { name: 'Edit configuration' })).toBeEnabled();
  await expect(verify.getByRole('button', { name: /Run Discovery/ })).toHaveCount(0);
  await page.waitForTimeout(500);
  expect(api.callsTo('POST', `/v1/connectors/${id}/test-connection`), 'no automatic retry').toHaveLength(1);

  await verify.getByRole('button', { name: 'Finish' }).click();
  await expect(page.getByTestId('add-connector-notice')).toHaveText('The connector was created and configured. Its connection is not verified yet.');
  await expect(page.getByTestId(`connector-row-${id}`)).toBeVisible();
  expect(world.byId(id)?.config.revision, 'configuration persisted').toBe(1);
  expect(api.calls.filter(c => c.method === 'DELETE')).toEqual([]);
});

test('partial recovery: Create succeeds, configuration is closed — the connector stays and its row Configure is the recovery path', async ({ page, api }) => {
  await page.goto('/connectors');
  await page.getByRole('button', { name: 'Add Connector' }).click();
  const add = page.getByRole('dialog', { name: 'Add Connector' });
  await add.getByRole('radio').nth(0).check();
  await add.getByRole('button', { name: 'Next' }).click();
  await add.getByRole('button', { name: 'Create' }).click();
  const config = page.getByRole('dialog', { name: 'Connector configuration' });
  await expect(config).toBeVisible();
  await expectSettledFocus(page, inDialog('Connector configuration'), 'Create → configuration');

  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.getByTestId('add-connector-notice')).toHaveText('The connector was created. You can finish configuration from its connector row.');
  const row = page.getByTestId(`connector-row-${CREATED}`);
  await expect(row).toBeVisible();
  expect(api.callsTo('POST', '/v1/connectors')).toHaveLength(1);
  expect(api.calls.filter(c => c.method === 'DELETE')).toEqual([]);
  expect(api.callsTo('PUT', `/v1/connectors/${CREATED}/configuration`)).toHaveLength(0);

  // Recovery: the row's own Configure, addressed by the same connector_id.
  const before = api.callsTo('GET', `/v1/connectors/${CREATED}/configuration`).length;
  await row.getByRole('button', { name: 'Configure' }).click();
  await expect(page.getByRole('dialog', { name: 'Connector configuration' })).toBeVisible();
  await expect.poll(() => api.callsTo('GET', `/v1/connectors/${CREATED}/configuration`).length).toBe(before + 1);
  await expectSettledFocus(page, inDialog('Connector configuration'), 'row Configure → configuration');
  await page.keyboard.press('Escape');
  await expectSettledFocus(page, f => f.testId === 'configure-connector', 'row Configure close → trigger');
  expect(api.callsTo('POST', '/v1/connectors'), 'no second registration').toHaveLength(1);
});

test('catalog failure: a safe, announced error with explicit Retry — nothing raw, nothing retried on its own', async ({ page, api }) => {
  api.api('GET', '/v1/connector-types', { status: 500, json: { errors: [{ code: 'INTERNAL', message: 'System.NullReferenceException at Orqentra.Internal' }] } });
  await page.goto('/connectors');
  await page.getByRole('button', { name: 'Add Connector' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add Connector' });
  const alert = dialog.getByRole('alert');
  await expect(alert).toHaveText('Connector types could not be loaded. Try again.');
  await expect(dialog).not.toContainText(/NullReference|Orqentra\.Internal|500/);
  await page.waitForTimeout(400);
  expect(api.callsTo('GET', '/v1/connector-types')).toHaveLength(1);
  await expect(dialog.getByRole('button', { name: 'Next' })).toBeDisabled();

  world.install(); // restore the healthy catalog mock (later registrations win)
  await dialog.getByRole('button', { name: 'Retry' }).click();
  await expect(dialog.getByRole('radio')).toHaveCount(2);
  expect(api.callsTo('GET', '/v1/connector-types')).toHaveLength(2);
});
