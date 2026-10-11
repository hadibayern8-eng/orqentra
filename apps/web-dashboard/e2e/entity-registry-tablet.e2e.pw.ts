import { test, expect } from './support/network';
import { adminA, ORG_A, Backend } from './support/backend';

/**
 * S13-8 — TABLET (1024x768), read-only, against the state the desktop project left on the REAL stack: a real pending
 * proposal from the real resolver, served by the real API, stacks source above target with explicit direction, and its
 * actions stay reachable. Nothing is decided here.
 */

test('tablet: a real pending proposal stacks SOURCE above TARGET, keeps "target survives", and its actions are reachable', async ({ page, gate }) => {
  const backend = new Backend();
  await backend.connect();
  let pending: Array<{ id: string }> = [];
  try {
    pending = await backend.proposals(ORG_A, `status = 'pending'`);
  } finally {
    await backend.close();
  }
  test.skip(pending.length === 0, 'no pending proposal on the stack (a filtered run)');

  gate.principal = adminA;
  await page.goto('/entities');
  await page.getByRole('tab', { name: 'Merge review' }).click();
  const card = page.locator(`[data-testid="proposal-card"][data-proposal-id="${pending[0].id}"]`);
  await expect(card).toBeVisible();
  const s = (await card.getByTestId('proposal-source').boundingBox())!;
  const t = (await card.getByTestId('proposal-target').boundingBox())!;
  expect(t.y, 'target below source').toBeGreaterThanOrEqual(s.y + s.height - 1);
  expect(Math.abs(t.x - s.x), 'one column').toBeLessThan(2);
  await expect(card.getByTestId('proposal-target')).toContainText('Target · survives');
  await expect(card.getByTestId('proposal-direction')).toContainText('will be merged into');
  for (const id of ['proposal-approve', 'proposal-reject']) {
    const b = card.getByTestId(id);
    await b.scrollIntoViewIfNeeded();
    const hit = await b.evaluate(el => {
      const r = el.getBoundingClientRect();
      const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
      return r.width > 0 && !!top && (top === el || el.contains(top));
    });
    expect(hit, `${id} reachable on tablet`).toBe(true);
  }
  const { scrollWidth, clientWidth } = await page.evaluate(() => ({ scrollWidth: document.documentElement.scrollWidth, clientWidth: document.documentElement.clientWidth }));
  expect(scrollWidth).toBeLessThanOrEqual(clientWidth);
  expect(gate.forwarded.some(c => c.path === '/v1/entities/proposals' && c.status === 200)).toBe(true);
});
