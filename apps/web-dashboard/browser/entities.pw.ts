import { test, expect, type MockApi } from './harness';
import { EntityWorld, SENTINEL, entId, gate, propId } from './entityWorld';
import { installModalProbe, expectCleanModalHistory, expectSettledFocus, expectTabCycleInsideDialog, expectNoHorizontalOverflow, tabTo } from './modalProbe';
import type { Locator, Page } from '@playwright/test';

/**
 * S13-7 — ENTITIES + MERGE REVIEW IN REAL CHROMIUM (desktop 1440x900 and tablet 1024x768 projects).
 *
 * Mocked, fail-closed network only (browser/harness.ts): every API / IAM call is answered by the synthetic EntityWorld,
 * and any other request fails the test. No real API, IAM, PostgreSQL or resolver is contacted. S13-8 owns the real
 * cross-service end-to-end proof; this suite proves the browser behaviour against the frozen S13-6 contract.
 */

let world: EntityWorld;

test.beforeEach(async ({ page, api }) => {
  world = new EntityWorld(api);
  world.seedStandard();
  await installModalProbe(page);
});

test.afterEach(async ({ page }) => {
  await expectCleanModalHistory(page);
});

const isTablet = () => test.info().project.name === 'chromium-tablet';

async function active(page: Page) {
  return page.evaluate(() => {
    const el = document.activeElement as HTMLElement | null;
    return {
      tag: el?.tagName ?? null,
      testId: el?.getAttribute('data-testid') ?? null,
      text: (el?.textContent ?? '').trim().slice(0, 120),
      proposalHeading: el?.hasAttribute('data-proposal-heading') ?? false,
      inDialog: !!el?.closest('[role="dialog"]'),
    };
  });
}

async function expectFocus(page: Page, predicate: (a: Awaited<ReturnType<typeof active>>) => boolean, label: string) {
  await expect.poll(async () => predicate(await active(page)), { message: label }).toBe(true);
  // Settled, not a one-frame accident.
  for (let i = 0; i < 8; i++) {
    await page.waitForTimeout(60);
    expect(predicate(await active(page)), `${label} (stays) now ${JSON.stringify(await active(page))}`).toBe(true);
  }
}

async function openEntities(page: Page, api: MockApi, role: string) {
  world.install(role);
  await page.goto('/entities');
  await expect(page.getByRole('heading', { name: 'Entities', level: 1 })).toBeVisible();
  void api;
}

async function openReview(page: Page) {
  await page.getByRole('tab', { name: 'Merge review' }).click();
  await expect(page.getByTestId('proposal-list')).toBeVisible();
}

const card = (page: Page, id: string) => page.locator(`[data-testid="proposal-card"][data-proposal-id="${id}"]`);

async function expectHittable(locator: Locator, label: string) {
  await locator.scrollIntoViewIfNeeded();
  const hit = await locator.evaluate(el => {
    const r = el.getBoundingClientRect();
    const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return r.width > 0 && r.height > 0 && !!top && (top === el || el.contains(top));
  });
  expect(hit, `${label} is visible and not covered`).toBe(true);
}

async function expectNoSentinels(page: Page, api: MockApi) {
  const html = await page.content();
  const storage = await page.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }));
  for (const value of Object.values(SENTINEL)) {
    expect(html.includes(value), `DOM never contains ${value}`).toBe(false);
    expect(storage.includes(value), `storage never contains ${value}`).toBe(false);
    expect(api.console.some(line => line.includes(value)), `console never contains ${value}`).toBe(false);
  }
  for (const field of ['evidence_fingerprint', 'subject_evidence_digest', 'subject_alias_id']) {
    expect(html.includes(field), `DOM never names ${field}`).toBe(false);
  }
  expect(html.includes('raw postgres'), 'no raw server error text').toBe(false);
}

// ── navigation / roles ─────────────────────────────────────────────────────────────────────────────────────────

for (const role of ['admin', 'analyst']) {
  test(`${role}: Entities is in the navigation and the page is functional`, async ({ page, api }) => {
    await openEntities(page, api, role);
    await expect(page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Entities' })).toBeVisible();
    await expect(page.getByTestId('entity-row')).toHaveCount(6);
    expect(api.callsTo('GET', '/v1/entities')[0].search).toContain('status=active');
  });
}

for (const role of ['manager', 'executive', 'employee']) {
  test(`${role}: no Entities navigation, no functional page, no entity request`, async ({ page, api }) => {
    await openEntities(page, api, role);
    await expect(page.getByTestId('entities-no-access')).toBeVisible();
    await expect(page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Entities' })).toHaveCount(0);
    await page.waitForTimeout(300);
    expect(api.calls.filter(c => c.path.startsWith('/v1/entities'))).toEqual([]);
  });
}

// ── list / detail / focus ──────────────────────────────────────────────────────────────────────────────────────

test('entity list → detail (mouse) → aliases → close returns focus to the row', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  const opener = page.getByTestId('entity-open').filter({ hasText: 'Litware Pump' });
  await expectHittable(opener, 'row open control');
  await opener.click();
  const drawer = page.getByRole('dialog');
  await expect(drawer.getByTestId('entity-detail-name')).toHaveText('Litware Pump');
  await expect(drawer.getByTestId('entity-alias-row')).toHaveCount(3);
  await expect(drawer.getByTestId('entity-aliases-truncated')).toContainText('Showing the first 3 of 7 aliases');
  await expect(drawer.getByTestId('entity-detail-id')).toHaveText(entId(5));
  await drawer.getByRole('button', { name: 'Close panel' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expectFocus(page, a => a.testId === 'entity-open' && a.text === 'Litware Pump', 'focus back on the invoking row control');
  await expectNoSentinels(page, api);
});

test('keyboard only: Tab to a row, Enter opens detail, Escape closes, focus returns', async ({ page, api }) => {
  await openEntities(page, api, 'analyst');
  await expect(page.getByTestId('entity-row').first()).toBeVisible();
  await page.getByTestId('entity-search').focus();
  await tabTo(page, f => f.testId === 'entity-open' && f.name === 'Contoso Supplies', 'Contoso Supplies row');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog').getByTestId('entity-detail-name')).toHaveText('Contoso Supplies');
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expectFocus(page, a => a.testId === 'entity-open' && a.text === 'Contoso Supplies', 'focus back after Escape');
  // Space activates as well.
  await page.keyboard.press('Space');
  await expect(page.getByRole('dialog').getByTestId('entity-detail-name')).toHaveText('Contoso Supplies');
  await page.keyboard.press('Escape');
});

test('merged filter: merged history shown as itself, survivor opened explicitly, Back returns', async ({ page, api }) => {
  await openEntities(page, api, 'analyst');
  await page.getByTestId('entity-status-filter').selectOption('merged');
  await expect(page.getByTestId('entity-row')).toHaveCount(1);
  expect(api.callsTo('GET', '/v1/entities').at(-1)!.search).toContain('status=merged');
  await page.getByTestId('entity-open').filter({ hasText: 'Fabrikam Old' }).click();
  const drawer = page.getByRole('dialog');
  await expect(drawer.getByTestId('entity-detail-name')).toHaveText('Fabrikam Old');
  await expect(drawer.getByTestId('entity-merged-notice')).toContainText('Merged');
  await expect(drawer.getByTestId('entity-merged-into')).toHaveText(entId(3));
  await drawer.getByTestId('entity-open-survivor').click();
  await expect(drawer.getByTestId('entity-detail-name')).toHaveText('Contoso Supplies');
  await expectFocus(page, a => a.text === 'Contoso Supplies' && a.inDialog, 'focus on the survivor heading');
  await drawer.getByTestId('entity-detail-back').click();
  await expect(drawer.getByTestId('entity-detail-name')).toHaveText('Fabrikam Old');
  await page.keyboard.press('Escape');
});

test('cursor Load more appends without duplicates, says more are available, and a filter change resets it', async ({ page, api }) => {
  world.pageSize = 2;
  await openEntities(page, api, 'admin');
  await expect(page.getByTestId('entity-row')).toHaveCount(2);
  await expect(page.getByTestId('entity-count')).toHaveText('2 loaded · more entities are available');
  await page.getByTestId('entity-load-more').click();
  await expect(page.getByTestId('entity-row')).toHaveCount(4);
  await page.getByTestId('entity-load-more').click();
  await expect(page.getByTestId('entity-row')).toHaveCount(6);
  await expect(page.getByTestId('entity-load-more')).toHaveCount(0);
  await expect(page.getByTestId('entity-count')).toHaveText('6 entities');
  const ids = await page.getByTestId('entity-row').evaluateAll(rows => rows.map(r => r.getAttribute('data-entity-id')));
  expect(new Set(ids).size).toBe(ids.length);
  await page.getByTestId('entity-type-filter').selectOption('equipment');
  await expect(page.getByTestId('entity-row')).toHaveCount(1);
  const last = api.callsTo('GET', '/v1/entities').at(-1)!;
  expect(last.search).toContain('type=equipment');
  expect(last.search).not.toContain('cursor=');
});

test('search sends q to the server; Clear filters resets', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  await page.getByTestId('entity-search').fill('north');
  await expect(page.getByTestId('entity-row')).toHaveCount(2);
  expect(api.callsTo('GET', '/v1/entities').at(-1)!.search).toContain('q=north');
  await page.getByTestId('entity-clear-filters').click();
  await expect(page.getByTestId('entity-row')).toHaveCount(6);
});

// ── proposals: roles ───────────────────────────────────────────────────────────────────────────────────────────

test('analyst: proposal queue and history are readable, with no action controls anywhere', async ({ page, api }) => {
  await openEntities(page, api, 'analyst');
  await openReview(page);
  await expect(page.getByTestId('proposal-card')).toHaveCount(2);
  await expect(page.getByRole('button', { name: /Approve|Reject/ })).toHaveCount(0);
  await expect(page.getByTestId('proposal-actions')).toHaveCount(0);
  for (const s of ['approved', 'rejected', 'superseded']) {
    await page.getByTestId(`proposal-tab-${s}`).click();
    await expect(page.getByTestId('proposal-card').first()).toBeVisible();
    await expect(page.getByTestId('proposal-actions')).toHaveCount(0);
  }
  await expectNoSentinels(page, api);
});

test('admin: pending proposals have direction-safe actions; terminal history has none', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  await openReview(page);
  const c = card(page, propId(1));
  await expect(c.getByTestId('proposal-source')).toContainText('Northwind Trading');
  await expect(c.getByTestId('proposal-source')).toContainText('Source · will be merged');
  await expect(c.getByTestId('proposal-target')).toContainText('Northwind Traders');
  await expect(c.getByTestId('proposal-target')).toContainText('Target · survives');
  await expect(c.getByTestId('proposal-confidence')).toHaveText('Name similarity 0.87 (review band 0.75–0.92)');
  await expect(c.getByRole('button', { name: 'Approve merge of “Northwind Trading” into “Northwind Traders”' })).toBeVisible();
  await expect(card(page, propId(2)).getByTestId('proposal-origin')).toHaveText('Re-proposed after a source-name change');
  for (const s of ['approved', 'rejected', 'superseded']) {
    await page.getByTestId(`proposal-tab-${s}`).click();
    await expect(page.getByTestId('proposal-card').first()).toBeVisible();
    await expect(page.getByTestId('proposal-approve')).toHaveCount(0);
    await expect(page.getByTestId('proposal-reject')).toHaveCount(0);
  }
  await expect(card(page, propId(5)).getByTestId('proposal-history')).toContainText('Replaced — source details changed');
  await expect(card(page, propId(6)).getByTestId('proposal-history')).toContainText('Closed — one entity was merged elsewhere');
});

// ── approve ────────────────────────────────────────────────────────────────────────────────────────────────────

test('approve dialog: explicit direction, safe initial focus, focus trap, Escape and Cancel return focus, no request', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  await openReview(page);
  const approve = card(page, propId(1)).getByTestId('proposal-approve');
  await approve.click();
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('heading')).toHaveText('Merge “Northwind Trading” into “Northwind Traders”?');
  await expect(dialog.getByTestId('entity-decision-copy')).toContainText('“Northwind Traders” will remain the canonical entity');
  await expectSettledFocus(page, f => f.testId === 'entity-decision-cancel', 'initial focus on Cancel');
  await expectTabCycleInsideDialog(page, 6);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expectFocus(page, a => a.testId === 'proposal-approve', 'focus back on Approve after Escape');
  await approve.click();
  await page.getByTestId('entity-decision-cancel').click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expectFocus(page, a => a.testId === 'proposal-approve', 'focus back on Approve after Cancel');
  expect(api.calls.filter(c => c.method === 'POST' && c.path.startsWith('/v1/entities'))).toEqual([]);
});

test('approve success: one bodiless POST, no optimistic change, re-read removes the action, focus is useful', async ({ page, api }) => {
  const hold = gate();
  world.approveHold = hold.promise;
  await openEntities(page, api, 'admin');
  await openReview(page);
  await card(page, propId(1)).getByTestId('proposal-approve').click();
  const confirm = page.getByTestId('entity-decision-confirm');
  await confirm.click();
  await confirm.click({ force: true });
  await page.keyboard.press('Enter');
  await expect(confirm).toHaveAttribute('aria-disabled', 'true');
  // In flight: the proposal is still pending on screen.
  await expect(card(page, propId(1))).toHaveAttribute('data-status', 'pending');
  const posts = api.callsTo('POST', `/v1/entities/proposals/${propId(1)}/approve`);
  expect(posts).toHaveLength(1);
  expect(posts[0].body ?? '').toBe('');
  hold.release();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.getByTestId('proposal-notice')).toContainText('“Northwind Trading” was merged into “Northwind Traders”');
  await expect(card(page, propId(1))).toHaveCount(0);
  await expect(page.getByTestId('proposal-approve')).toHaveCount(1);
  await expectFocus(page, a => a.proposalHeading && a.text.includes('Adatum Eastern'), 'focus on the next proposal');
  expect(api.callsTo('POST', /approve$/)).toHaveLength(1);
  // The entity list re-read: the source is now merged history; the target is still active.
  await page.getByRole('tab', { name: 'Entities' }).click();
  await expect(page.getByTestId('entity-open').filter({ hasText: 'Northwind Trading' })).toHaveCount(0);
  await expect(page.getByTestId('entity-open').filter({ hasText: 'Northwind Traders' })).toHaveCount(1);
  await page.getByTestId('entity-status-filter').selectOption('merged');
  await expect(page.getByTestId('entity-open').filter({ hasText: 'Northwind Trading' })).toHaveCount(1);
  await page.getByRole('tab', { name: 'Merge review' }).click();
  await page.getByTestId('proposal-tab-approved').click();
  await expect(card(page, propId(1))).toBeVisible();
  await expect(card(page, propId(1)).getByTestId('proposal-approve')).toHaveCount(0);
});

test('approve 409: refresh, conflict message, stale actions gone, never treated as success', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  await openReview(page);
  await card(page, propId(1)).getByTestId('proposal-approve').click();
  // Another reviewer's action superseded it meanwhile.
  world.approveMode = 'conflict';
  world.proposals.find(p => p.id === propId(1))!.status = 'superseded';
  const reads = api.callsTo('GET', '/v1/entities/proposals').length;
  await page.getByTestId('entity-decision-confirm').click();
  await expect(page.getByTestId('proposal-notice')).toHaveText('This proposal is no longer pending. The list has been refreshed.');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(card(page, propId(1))).toHaveCount(0);
  expect(api.callsTo('GET', '/v1/entities/proposals').length).toBeGreaterThan(reads);
  expect(api.callsTo('POST', /approve$/)).toHaveLength(1);
  await expect(page.getByTestId('proposal-notice')).not.toContainText('merged into');
  await expectFocus(page, a => a.proposalHeading || a.text === 'Merge proposals', 'focus on a proposal or the section');
});

for (const mode of ['server_error', 'network'] as const) {
  test(`approve ${mode}: dialog stays with a safe error, proposal stays pending, no automatic retry`, async ({ page, api }) => {
    world.approveMode = mode;
    await openEntities(page, api, 'admin');
    await openReview(page);
    await card(page, propId(1)).getByTestId('proposal-approve').click();
    await page.getByTestId('entity-decision-confirm').click();
    await expect(page.getByTestId('entity-decision-error')).toContainText('could not be confirmed');
    await page.waitForTimeout(400);
    expect(api.callsTo('POST', /approve$/)).toHaveLength(1);
    await page.getByTestId('entity-decision-cancel').click();
    await expect(card(page, propId(1))).toHaveAttribute('data-status', 'pending');
    await expect(card(page, propId(1)).getByTestId('proposal-approve')).toBeVisible();
    await expectNoSentinels(page, api);
  });
}

test('approve 404: safe not-found message and refresh', async ({ page, api }) => {
  world.approveMode = 'not_found';
  await openEntities(page, api, 'admin');
  await openReview(page);
  await card(page, propId(1)).getByTestId('proposal-approve').click();
  await page.getByTestId('entity-decision-confirm').click();
  await expect(page.getByTestId('proposal-notice')).toHaveText('This proposal is no longer available. The list has been refreshed.');
});

// ── reject ─────────────────────────────────────────────────────────────────────────────────────────────────────

test('reject: cancel returns focus; confirm sends one bodiless POST; row moves to rejected history', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  await openReview(page);
  const reject = card(page, propId(2)).getByTestId('proposal-reject');
  await reject.click();
  await expect(page.getByRole('dialog').getByRole('heading')).toHaveText('Reject this merge proposal?');
  await expect(page.getByTestId('entity-decision-copy')).toContainText('Neither entity, and none of their aliases, is changed or deleted');
  await expectSettledFocus(page, f => f.testId === 'entity-decision-cancel', 'initial focus on Cancel');
  await page.getByTestId('entity-decision-cancel').click();
  await expectFocus(page, a => a.testId === 'proposal-reject', 'focus back on Reject');
  await reject.click();
  await page.getByTestId('entity-decision-confirm').dblclick();
  await expect(page.getByTestId('proposal-notice')).toContainText('was rejected. Both entities are unchanged.');
  const posts = api.callsTo('POST', `/v1/entities/proposals/${propId(2)}/reject`);
  expect(posts).toHaveLength(1);
  expect(posts[0].body ?? '').toBe('');
  await expect(card(page, propId(2))).toHaveCount(0);
  await expectFocus(page, a => a.proposalHeading && a.text.includes('Northwind'), 'focus on the previous remaining proposal');
  await page.getByTestId('proposal-tab-rejected').click();
  await expect(card(page, propId(2))).toBeVisible();
  await expect(card(page, propId(2)).getByTestId('proposal-reject')).toHaveCount(0);
  // No entity changed.
  expect(world.entities.find(e => e.id === entId(7))!.status).toBe('active');
});

test('reject 409 refreshes and removes the stale action', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  await openReview(page);
  await card(page, propId(2)).getByTestId('proposal-reject').click();
  world.rejectMode = 'conflict';
  world.proposals.find(p => p.id === propId(2))!.status = 'approved';
  await page.getByTestId('entity-decision-confirm').click();
  await expect(page.getByTestId('proposal-notice')).toHaveText('This proposal is no longer pending. The list has been refreshed.');
  await expect(card(page, propId(2))).toHaveCount(0);
});

test('stale pending proposal offers Reject only', async ({ page, api }) => {
  world.proposals.find(p => p.id === propId(2))!.stale = true;
  await openEntities(page, api, 'admin');
  await openReview(page);
  const c = card(page, propId(2));
  await expect(c.getByTestId('proposal-stale')).toHaveText('Merged since proposed');
  await expect(c.getByTestId('proposal-approve')).toHaveCount(0);
  await expect(c.getByTestId('proposal-reject')).toBeVisible();
});

// ── responsive ─────────────────────────────────────────────────────────────────────────────────────────────────

test('layout: comparison is side-by-side on desktop and stacked on tablet; actions and rows stay reachable', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  await expectHittable(page.getByTestId('entity-open').first(), 'first entity row control');
  await expectNoHorizontalOverflow(page);
  await openReview(page);
  const c = card(page, propId(1));
  const s = (await c.getByTestId('proposal-source').boundingBox())!;
  const t = (await c.getByTestId('proposal-target').boundingBox())!;
  if (isTablet()) {
    expect(t.y, 'target below source').toBeGreaterThanOrEqual(s.y + s.height - 1);
    expect(Math.abs(t.x - s.x), 'stacked in one column').toBeLessThan(2);
  } else {
    expect(t.x, 'target right of source').toBeGreaterThan(s.x + s.width);
    expect(Math.abs(t.y - s.y), 'same row').toBeLessThan(2);
  }
  await expect(c.getByTestId('proposal-direction')).toContainText('will be merged into');
  await expectHittable(c.getByTestId('proposal-approve'), 'Approve');
  await expectHittable(c.getByTestId('proposal-reject'), 'Reject');
  await expectNoHorizontalOverflow(page);
});

// ── harness non-vacuity ────────────────────────────────────────────────────────────────────────────────────────

test('harness: an unregistered request (an invented graph route, an outside host) is refused and recorded', async ({ page, api }) => {
  await openEntities(page, api, 'admin');
  const outcomes = await page.evaluate(async () => {
    const attempt = async (url: string) => {
      try { await fetch(url); return 'answered'; } catch { return 'refused'; }
    };
    return [await attempt('http://api.orqentra.test/v1/entities/graph/edges'), await attempt('https://example.com/')];
  });
  expect(outcomes).toEqual(['refused', 'refused']);
  expect(api.unexpected).toEqual(['GET http://api.orqentra.test/v1/entities/graph/edges', 'GET https://example.com/']);
  // Proven; cleared so the fixture's own zero-unexpected teardown check covers the rest of the run.
  api.unexpected.length = 0;
});
