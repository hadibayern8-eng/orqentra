import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync } from 'fs';
import { join, resolve } from 'path';
import { screen } from '@testing-library/react';
import { LoginPage } from '@/pages/LoginPage';
import { renderWithProviders } from './testUtils';

/**
 * Regression cover for the MessageBar overflow seen during the disposable smoke test.
 *
 * <p>
 * After enabling MFA the sign-in page shows "Two-factor authentication is on. Sign in again with
 * your authenticator app." The green bar rendered on a single line and the tail of the sentence
 * spilled outside the 400px card.
 * </p>
 *
 * <p>
 * Cause: Fluent's MessageBar defaults to {@code layout="auto"}, which starts single-line and
 * relies on a ResizeObserver to notice reflow and switch. That detection did not fire for this
 * card, so the text simply overflowed. Every message on this page is a full sentence, so
 * {@code layout="multiline"} is stated explicitly rather than left to be inferred.
 * </p>
 *
 * <h3>What this file can and cannot prove</h3>
 * <p>
 * jsdom performs no layout and vitest runs with CSS disabled, so no test here can measure that
 * text visually fits inside the card — only a browser can. What IS pinned: the full message
 * reaches the DOM untruncated, and the layout prop that fixes it is present on every MessageBar
 * on the sign-in surface. The source assertion is deliberate; without it the prop could be
 * dropped in a refactor and nothing would fail.
 * </p>
 */

const APP_SRC = resolve(__dirname, '..', '..');

const LONG_NOTICE =
  'Two-factor authentication is on. Sign in again with your authenticator app.';

const authState = {
  status: 'unauthenticated' as const,
  user: null,
  signIn: vi.fn(),
  completeMfaChallenge: vi.fn(),
  signOut: vi.fn(),
  endSessionAfterSecurityChange: vi.fn(),
  signOutWarning: null as string | null,
  sessionNotice: null as string | null,
};

vi.mock('@/context/AuthContext', async () => {
  const actual = await vi.importActual<typeof import('@/context/AuthContext')>('@/context/AuthContext');
  return { ...actual, useAuth: () => authState };
});

describe('sign-in page messages wrap instead of overflowing', () => {
  beforeEach(() => {
    authState.signOutWarning = null;
    authState.sessionNotice = null;
  });

  afterEach(() => vi.restoreAllMocks());

  it('renders the full post-enrollment notice without truncating it', () => {
    authState.sessionNotice = LONG_NOTICE;
    renderWithProviders(<LoginPage />);

    const bar = screen.getByTestId('session-notice');
    // The exact sentence from the smoke screenshot, complete. A truncating implementation would
    // drop the tail — which is precisely the half that told the user what to do next.
    expect(bar).toHaveTextContent(LONG_NOTICE);
    expect(bar.textContent).toContain('your authenticator app.');
  });

  it('renders an even longer message in full', () => {
    const longer =
      'Two-factor authentication is on. Sign in again with your authenticator app, ' +
      'or use one of the recovery codes you saved during setup if your device is unavailable.';
    authState.sessionNotice = longer;
    renderWithProviders(<LoginPage />);

    expect(screen.getByTestId('session-notice')).toHaveTextContent(longer);
  });

  it('the sign-out warning renders in full too', () => {
    const warning =
      'Signed out locally, but the server could not confirm session revocation.';
    authState.signOutWarning = warning;
    renderWithProviders(<LoginPage />);

    expect(screen.getByTestId('signout-warning')).toHaveTextContent(warning);
  });

  it('every MessageBar on the sign-in surface declares layout="multiline"', () => {
    // A source-level assertion, because jsdom cannot measure overflow and vitest runs with CSS
    // off. Fluent's default is layout="auto"; that default is what produced the overflow, so the
    // explicit value is the fix and needs pinning.
    for (const file of ['pages/LoginPage.tsx', 'components/mfa/MfaChallengeCard.tsx']) {
      const source = readFileSync(join(APP_SRC, file), 'utf8');
      // The negative lookahead matters: without it this also matches <MessageBarBody>, which
      // takes no layout prop and would fail for the wrong reason.
      const bars = source.match(/<MessageBar(?![A-Za-z])[^>]*>/g) ?? [];
      expect(bars.length).toBeGreaterThan(0);

      for (const bar of bars) {
        expect(bar).toContain('layout="multiline"');
      }
    }
  });
});
