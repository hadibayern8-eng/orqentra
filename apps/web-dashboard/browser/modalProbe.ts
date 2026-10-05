import { expect, type Page } from '@playwright/test';

/**
 * CONTINUOUS MODAL / FOCUS EVIDENCE, injected by the TEST into the page (never part of the product bundle).
 *
 * A requestAnimationFrame sampler records, for the whole test:
 *   maxDialogs       the most `[role="dialog"]` elements ever present at once, closing ones included (two would mean
 *                    overlapping modals);
 *   outsideModal     any period > GRACE_MS during which a dialog was open but focus was outside it (BODY included);
 *   bodyWhileOpen    the BODY subset of the above.
 *
 * The grace period absorbs the frames between a dialog mounting and Fluent moving focus into it; anything longer is a
 * real defect a keyboard or screen-reader user would experience. A single-frame assertion cannot see a focus that is
 * correct now and lost 100 ms later; this can.
 */

const GRACE_MS = 250;

export async function installModalProbe(page: Page) {
  await page.addInitScript(grace => {
    interface Violation { ms: number; tag: string; testId: string | null; dialog: string | null }
    const probe = { maxDialogs: 0, outsideModal: [] as Violation[], bodyWhileOpen: [] as Violation[] };
    (window as unknown as { __af5Probe: typeof probe }).__af5Probe = probe;
    let since: number | null = null;
    let recorded = false;
    const tick = (now: number) => {
      const all = Array.from(document.querySelectorAll('[role="dialog"], [role="alertdialog"]'));
      // Overlap is judged on EVERY dialog in the DOM, exiting ones included.
      probe.maxDialogs = Math.max(probe.maxDialogs, all.length);
      // A dialog playing Fluent's exit motion (its own animation fading opacity to 0) is closing: focus has already been
      // handed back, so it is not the active modal and focus outside it is correct.
      const exiting = (d: Element) => d.getAnimations().some(a => {
        const frames = (a.effect as KeyframeEffect | null)?.getKeyframes() ?? [];
        return a.playState === 'running' && frames.length > 0 && Number(frames[frames.length - 1].opacity) === 0;
      });
      const dialogs = all.filter(d => !exiting(d));
      const active = document.activeElement as HTMLElement | null;
      const outside = dialogs.length > 0 && !dialogs.some(d => d.contains(active));
      if (outside) {
        if (since === null) { since = now; recorded = false; }
        if (!recorded && now - since > grace) {
          recorded = true;
          const v = {
            ms: Math.round(now - since), tag: active?.tagName ?? 'null', testId: active?.getAttribute('data-testid') ?? null,
            dialog: dialogs[0]?.getAttribute('aria-labelledby') ? document.getElementById(dialogs[0].getAttribute('aria-labelledby')!)?.textContent ?? null : null,
          };
          probe.outsideModal.push(v);
          if (active === document.body || active === null) probe.bodyWhileOpen.push(v);
        }
      } else {
        since = null;
      }
      requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  }, GRACE_MS);
}

export async function probe(page: Page) {
  return page.evaluate(() => (window as unknown as { __af5Probe: { maxDialogs: number; outsideModal: unknown[]; bodyWhileOpen: unknown[] } }).__af5Probe);
}

export async function expectCleanModalHistory(page: Page) {
  const p = await probe(page);
  expect(p.maxDialogs, 'never more than one dialog at a time').toBeLessThanOrEqual(1);
  expect(p.outsideModal, 'focus never outside the open modal for longer than the grace period').toEqual([]);
  expect(p.bodyWhileOpen, 'focus never on BODY while a modal is open').toEqual([]);
}

export interface FocusInfo {
  tag: string | null;
  testId: string | null;
  name: string | null;
  dialog: string | null;
}

export async function focusInfo(page: Page): Promise<FocusInfo> {
  return page.evaluate(() => {
    const el = document.activeElement as HTMLElement | null;
    const dialog = el?.closest('[role="dialog"]');
    const titleId = dialog?.getAttribute('aria-labelledby');
    return {
      tag: el?.tagName ?? null,
      testId: el?.getAttribute('data-testid') ?? null,
      name: (el?.getAttribute('aria-label') ?? (el as HTMLInputElement | null)?.labels?.[0]?.textContent ?? el?.textContent ?? '')
        .trim().slice(0, 60) || null,
      dialog: titleId ? document.getElementById(titleId)?.textContent ?? null : null,
    };
  });
}

/**
 * SETTLED focus: the condition must hold, and keep holding for `stableMs` across repeated samples. Defeats a focus that
 * is correct for one frame and then drifts (the H1 delayed-blur mutation).
 */
export async function expectSettledFocus(page: Page, predicate: (f: FocusInfo) => boolean, label: string, stableMs = 600) {
  await expect.poll(async () => predicate(await focusInfo(page)), { message: `${label}: focus reaches target` }).toBe(true);
  const deadline = Date.now() + stableMs;
  while (Date.now() < deadline) {
    await page.waitForTimeout(50);
    const f = await focusInfo(page);
    expect(predicate(f), `${label}: focus stays settled (now ${JSON.stringify(f)})`).toBe(true);
  }
}

/** Presses Tab (or Shift+Tab) until the predicate holds, failing after `max` presses. Keyboard only. */
export async function tabTo(page: Page, predicate: (f: FocusInfo) => boolean, label: string, opts: { shift?: boolean; max?: number } = {}) {
  for (let i = 0; i < (opts.max ?? 40); i++) {
    if (predicate(await focusInfo(page))) return;
    await page.keyboard.press(opts.shift ? 'Shift+Tab' : 'Tab');
  }
  expect(predicate(await focusInfo(page)), `keyboard reaches ${label}`).toBe(true);
}

/** Every Tab / Shift+Tab stop stays inside the one open dialog. */
export async function expectTabCycleInsideDialog(page: Page, presses = 25) {
  for (const key of ['Tab', 'Shift+Tab']) {
    for (let i = 0; i < presses; i++) {
      await page.keyboard.press(key);
      const inside = await page.evaluate(() => !!document.activeElement?.closest('[role="dialog"]'));
      expect(inside, `${key} #${i + 1} stays inside the active dialog`).toBe(true);
    }
  }
}

/** No element in the page scrolls the document sideways, and the given box sits inside the viewport. */
export async function expectNoHorizontalOverflow(page: Page) {
  const { scrollWidth, clientWidth } = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth, clientWidth: document.documentElement.clientWidth,
  }));
  expect(scrollWidth, 'no horizontal page overflow').toBeLessThanOrEqual(clientWidth);
}
