import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { readFileSync, readdirSync, statSync } from 'fs';
import { join, resolve } from 'path';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SecurityPage } from '@/pages/SecurityPage';
import { RecoveryCodesPanel } from '@/components/mfa/RecoveryCodesPanel';
import { setAccessToken, clearAccessToken } from '@/auth/accessTokenStore';
import { jsonResponse, makeToken, renderWithProviders } from './testUtils';

vi.mock('@/context/AuthContext', async () => {
  const actual = await vi.importActual<typeof import('@/context/AuthContext')>('@/context/AuthContext');
  return { ...actual, useAuth: () => ({ endSessionAfterSecurityChange: vi.fn() }) };
});

const APP_ROOT = resolve(__dirname, '..', '..', '..');

function sourceFiles(dir: string, acc: string[] = []): string[] {
  for (const entry of readdirSync(dir)) {
    if (entry === 'node_modules' || entry === 'dist') continue;
    const full = join(dir, entry);
    if (statSync(full).isDirectory()) sourceFiles(full, acc);
    else if (/\.(ts|tsx)$/.test(entry)) acc.push(full);
  }
  return acc;
}

/**
 * Removes comments so the audit sees CODE rather than prose.
 *
 * Without this the check fails on its own documentation: AuthenticatorSetup's comment names
 * `chart.googleapis.com` precisely to explain why that pattern is forbidden, and this file
 * contains the pattern literal itself. Both are the opposite of a violation, and a scanner that
 * cannot tell them apart would either be permanently red or have to drop the explanation — which
 * is exactly the knowledge worth keeping next to the code.
 *
 * Block comments go first so JSDoc is handled; the line-comment rule then skips `//` preceded by
 * a colon so it never eats the scheme separator inside a real URL string.
 */
function stripComments(source: string): string {
  return source.replace(/\/\*[\s\S]*?\*\//g, '').replace(/(^|[^:])\/\/.*$/gm, '$1');
}

// ── §17. no external QR service ──────────────────────────────────────────────────────────────

describe('QR generation stays local', () => {
  const files = sourceFiles(join(APP_ROOT, 'src'));

  it('no source file CALLS a remote QR or chart service', () => {
    // The classic leak is handing the otpauth URI — which CONTAINS THE SEED — to a remote image
    // service. That publishes the user's second factor to a third party and writes it into that
    // party's request logs permanently.
    const forbidden =
      /chart\.googleapis\.com|chart\.apis\.google|api\.qrserver\.com|quickchart\.io|qrickit|goqr\.me|qr-server/i;

    const offenders = files
      // This file necessarily contains the pattern it is searching for.
      .filter((f) => f !== resolve(__filename))
      .filter((f) => forbidden.test(stripComments(readFileSync(f, 'utf8'))));

    expect(offenders).toEqual([]);
  });

  it('the MFA components make no network call of their own', () => {
    // Everything that talks to IAM goes through auth/mfaApi.ts. A stray fetch inside a component
    // is how a "just render the QR remotely" shortcut would arrive.
    const mfaComponents = files.filter((f) => f.includes(join('components', 'mfa')));
    expect(mfaComponents.length).toBeGreaterThan(0);

    for (const file of mfaComponents) {
      const code = stripComments(readFileSync(file, 'utf8'));
      expect(code).not.toMatch(/\bfetch\s*\(/);
      expect(code).not.toMatch(/XMLHttpRequest|new Image\s*\(/);
    }
  });

  it('the QR component is a local package, declared as a dependency', () => {
    const pkg = JSON.parse(readFileSync(join(APP_ROOT, 'package.json'), 'utf8')) as {
      dependencies: Record<string, string>;
    };

    // qrcode.react 4.2.0 — ISC licence, zero runtime dependencies (React peer only). It renders
    // to inline SVG in the browser; it makes no network request of any kind.
    expect(pkg.dependencies['qrcode.react']).toBe('4.2.0');
  });

  it('the QR package pulls in no transitive runtime dependencies', () => {
    const pkg = JSON.parse(
      readFileSync(join(APP_ROOT, 'node_modules', 'qrcode.react', 'package.json'), 'utf8'),
    ) as { dependencies?: Record<string, string>; license?: string };

    // A dependency that will handle a TOTP seed should have the smallest possible supply chain.
    expect(pkg.dependencies ?? {}).toEqual({});
    expect(pkg.license).toBe('ISC');
  });
});

// ── §19. accessibility ───────────────────────────────────────────────────────────────────────

describe('MFA accessibility', () => {
  let fetchMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    setAccessToken(makeToken({ sub: 'u1', org: 'o1', role: 'admin' }));
    vi.stubGlobal('navigator', {
      ...navigator,
      clipboard: { writeText: vi.fn().mockResolvedValue(undefined) },
    });
  });

  afterEach(() => {
    clearAccessToken();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it('the status is conveyed by text, not by colour alone', async () => {
    fetchMock.mockResolvedValueOnce(jsonResponse({ enabled: true, factorType: 'totp' }));
    renderWithProviders(<SecurityPage />);

    // Someone who cannot distinguish the badge colour still reads "On".
    expect(await screen.findByTestId('mfa-status-badge')).toHaveTextContent(/^On$/);
  });

  it('every MFA input has an associated label', async () => {
    fetchMock.mockResolvedValueOnce(jsonResponse({ enabled: true, factorType: 'totp' }));
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));

    // getByLabelText throws unless the label is genuinely associated with the control.
    expect(await screen.findByLabelText(/current password/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/authenticator code/i)).toBeInTheDocument();
  });

  it('the mode switch is a real button, reachable by keyboard', async () => {
    fetchMock.mockResolvedValueOnce(jsonResponse({ enabled: true, factorType: 'totp' }));
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    const toggle = await screen.findByTestId('toggle-second-factor-mode');

    // Rendered as <button>, so Enter/Space work and focus is visible — a styled <a href="#">
    // or a click-handled <span> would not be operable this way.
    expect(toggle.tagName.toLowerCase()).toBe('button');
    toggle.focus();
    expect(toggle).toHaveFocus();

    await userEvent.keyboard('{Enter}');
    expect(await screen.findByLabelText(/recovery code/i)).toBeInTheDocument();
  });

  it('errors are announced, not only shown', async () => {
    fetchMock.mockResolvedValueOnce(jsonResponse({ enabled: true, factorType: 'totp' }));
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    await userEvent.type(await screen.findByTestId('mfa-disable-password'), 'pw');
    await userEvent.type(screen.getByTestId('second-factor-code'), '000000');
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 401));
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));

    // role="alert" is an assertive live region, so a screen reader announces the failure without
    // the user having to go looking for it.
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });

  it('recovery codes are a list, and remain selectable', () => {
    renderWithProviders(
      <RecoveryCodesPanel codes={['A1B2-C3D4-E5F6-G7H8', 'J9K0-L1M2-N3P4-Q5R6']} onAcknowledge={vi.fn()} />,
    );

    const list = screen.getByRole('list', { name: /recovery codes/i });
    expect(list).toBeInTheDocument();
    // A list lets a screen reader announce the count and step through the items, which a bare
    // <div> of text does not.
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
  });

  it('copy actions confirm through a live region', async () => {
    renderWithProviders(
      <RecoveryCodesPanel codes={['A1B2-C3D4-E5F6-G7H8']} onAcknowledge={vi.fn()} />,
    );

    const status = screen.getByTestId('recovery-copy-status');
    expect(status).toHaveAttribute('aria-live', 'polite');
    expect(status).toBeEmptyDOMElement();

    await userEvent.click(screen.getByTestId('copy-recovery-codes'));
    await waitFor(() => expect(status).toHaveTextContent(/copied/i));
  });

  it('the acknowledgement gate is keyboard-operable', async () => {
    const onAcknowledge = vi.fn();
    renderWithProviders(
      <RecoveryCodesPanel codes={['A1B2-C3D4-E5F6-G7H8']} onAcknowledge={onAcknowledge} />,
    );

    const done = screen.getByTestId('confirm-recovery-codes');
    expect(done).toBeDisabled();

    // Space toggles a checkbox; this must not require a pointer.
    screen.getByTestId('acknowledge-recovery-codes').focus();
    await userEvent.keyboard(' ');

    await waitFor(() => expect(done).toBeEnabled());
    await userEvent.click(done);
    expect(onAcknowledge).toHaveBeenCalled();
  });
});
