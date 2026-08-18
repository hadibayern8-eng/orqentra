import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SecurityPage } from '@/pages/SecurityPage';
import { setAccessToken, clearAccessToken } from '@/auth/accessTokenStore';
import {
  captureBrowserStorage,
  expectNoSecretsPersisted,
  jsonResponse,
  makeToken,
  renderWithProviders,
} from './testUtils';

const endSessionAfterSecurityChange = vi.fn();

vi.mock('@/context/AuthContext', async () => {
  const actual = await vi.importActual<typeof import('@/context/AuthContext')>('@/context/AuthContext');
  return { ...actual, useAuth: () => ({ endSessionAfterSecurityChange }) };
});

const TOKEN = makeToken({ sub: 'u1', org: 'o1', role: 'admin' });

/**
 * Synthetic provisioning material.
 *
 * The seed here is the published Key Uri Format example, not a captured one — it appears in
 * Google's own documentation and has never been a real factor for any account.
 */
const ENROLLMENT = {
  enrollmentId: 'ffffffff-0000-0000-0000-000000000001',
  otpauthUri:
    'otpauth://totp/Acme%20Corp:admin@acme.test?secret=JBSWY3DPEHPK3PXP&issuer=Orqentra&algorithm=SHA1&digits=6&period=30',
  manualKey: 'JBSWY3DPEHPK3PXP',
  expiresAt: '2026-08-18T12:15:00.000Z',
};

const RECOVERY_CODES = [
  'A1B2-C3D4-E5F6-G7H8',
  'J9K0-L1M2-N3P4-Q5R6',
  'S7T8-V9W0-X1Y2-Z3A4',
];

describe('MFA enrollment', () => {
  let fetchMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    setAccessToken(TOKEN);
    endSessionAfterSecurityChange.mockReset();
    // Clipboard is unavailable in jsdom by default; the copy paths need it to exist.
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

  /** Walks from the Security page to the QR step. */
  async function reachSetupStep(): Promise<void> {
    fetchMock.mockResolvedValueOnce(jsonResponse({ enabled: false }));
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-enable-button'));
    await userEvent.type(await screen.findByTestId('mfa-enroll-password'), 'correct-password');

    fetchMock.mockResolvedValueOnce(jsonResponse(ENROLLMENT));
    await userEvent.click(screen.getByTestId('mfa-enroll-submit'));
    await screen.findByTestId('mfa-qr');
  }

  /** Walks all the way to the recovery-code step. */
  async function reachCodesStep(): Promise<void> {
    await reachSetupStep();
    await userEvent.type(screen.getByTestId('mfa-confirm-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse({ recoveryCodes: RECOVERY_CODES }));
    await userEvent.click(screen.getByTestId('mfa-enroll-submit'));
    await screen.findByTestId('recovery-codes');
  }

  // ── D. password gate ───────────────────────────────────────────────────────────────────────

  it('D. sends the password to /mfa/enroll and nothing else', async () => {
    await reachSetupStep();

    const [url, init] = fetchMock.mock.calls[1];
    expect(String(url)).toContain('/v1/auth/mfa/enroll');
    const body = JSON.parse((init as RequestInit).body as string);
    expect(body).toEqual({ currentPassword: 'correct-password' });
    // The subject is the token's `sub`; the client never names whose factor it is enrolling.
    expect(body).not.toHaveProperty('userId');
    expect(body).not.toHaveProperty('organizationId');
  });

  // ── F. the QR is generated locally ─────────────────────────────────────────────────────────

  it('F. renders the QR as inline SVG with no network request', async () => {
    await reachSetupStep();

    const qr = screen.getByTestId('mfa-qr');
    expect(qr.tagName.toLowerCase()).toBe('svg');
    // Two requests so far — status and enroll. Rendering the code added none.
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('F2. never sends the otpauth URI or the seed to any external service', async () => {
    await reachSetupStep();

    // Every request this flow made, in full.
    const traffic = fetchMock.mock.calls
      .map(([url, init]) => `${String(url)} ${(init as RequestInit | undefined)?.body ?? ''}`)
      .join('\n');

    expect(traffic).not.toContain('JBSWY3DPEHPK3PXP');
    expect(traffic).not.toContain('otpauth://');
    // The classic leak: handing the provisioning URI to a remote chart service.
    expect(traffic).not.toMatch(/chart\.googleapis|api\.qrserver|quickchart/i);

    // And no <img> pointing anywhere — the code is inline SVG, not a fetched raster.
    for (const img of Array.from(document.querySelectorAll('img'))) {
      expect(img.getAttribute('src') ?? '').not.toContain('JBSWY3DPEHPK3PXP');
    }
  });

  it('F3. the QR carries a textual alternative, since the image says nothing to a screen reader', async () => {
    await reachSetupStep();

    const qr = screen.getByTestId('mfa-qr');
    expect(qr).toHaveAttribute('role', 'img');
    expect(qr.getAttribute('aria-label') ?? '').toMatch(/setup key/i);
  });

  // ── G. manual key ──────────────────────────────────────────────────────────────────────────

  it('G. shows the manual setup key and copies it only on an explicit action', async () => {
    await reachSetupStep();

    const key = screen.getByTestId('mfa-manual-key') as HTMLInputElement;
    expect(key.value).toBe('JBSWY3DPEHPK3PXP');
    // readOnly, NOT disabled — a disabled input is unreachable by keyboard and its text cannot be
    // selected, which would leave keyboard users with no way to transcribe the key.
    expect(key).toHaveAttribute('readonly');
    expect(key).not.toBeDisabled();

    // Nothing has touched the clipboard yet.
    expect(navigator.clipboard.writeText).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole('button', { name: /copy/i }));
    expect(navigator.clipboard.writeText).toHaveBeenCalledWith('JBSWY3DPEHPK3PXP');
    // The confirmation is announced, not colour-only.
    await waitFor(() =>
      expect(screen.getByTestId('mfa-key-copy-status')).toHaveTextContent(/copied/i),
    );
  });

  // ── H. confirmation ────────────────────────────────────────────────────────────────────────

  it('H. confirms with the enrollment reference and the 6-digit code', async () => {
    await reachCodesStep();

    const [url, init] = fetchMock.mock.calls[2];
    expect(String(url)).toContain('/v1/auth/mfa/enroll/confirm');
    expect(JSON.parse((init as RequestInit).body as string)).toEqual({
      enrollmentId: ENROLLMENT.enrollmentId,
      code: '123456',
    });
  });

  it('H2. a rejected code keeps the user on the setup step with a generic message', async () => {
    await reachSetupStep();
    await userEvent.type(screen.getByTestId('mfa-confirm-code'), '000000');
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 401));
    await userEvent.click(screen.getByTestId('mfa-enroll-submit'));

    expect(await screen.findByText(/code wasn.t accepted/i)).toBeInTheDocument();
    // Still on the setup step; no codes were issued.
    expect(screen.getByTestId('mfa-qr')).toBeInTheDocument();
    expect(screen.queryByTestId('recovery-codes')).not.toBeInTheDocument();
  });

  it('H3. a 503 during confirmation is not reported as a wrong code', async () => {
    await reachSetupStep();
    await userEvent.type(screen.getByTestId('mfa-confirm-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 503));
    await userEvent.click(screen.getByTestId('mfa-enroll-submit'));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/temporarily unavailable/i);
    expect(screen.queryByText(/code wasn.t accepted/i)).not.toBeInTheDocument();
  });

  // ── I / J. recovery codes ──────────────────────────────────────────────────────────────────

  it('I. shows the recovery codes exactly after a successful confirmation', async () => {
    await reachSetupStep();
    // Not before.
    expect(screen.queryByTestId('recovery-codes')).not.toBeInTheDocument();

    await userEvent.type(screen.getByTestId('mfa-confirm-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse({ recoveryCodes: RECOVERY_CODES }));
    await userEvent.click(screen.getByTestId('mfa-enroll-submit'));

    const list = await screen.findByTestId('recovery-codes');
    for (const code of RECOVERY_CODES) {
      expect(list).toHaveTextContent(code);
    }
    // The seed is gone from the screen once it has served its purpose.
    expect(screen.queryByTestId('mfa-qr')).not.toBeInTheDocument();
    expect(screen.queryByTestId('mfa-manual-key')).not.toBeInTheDocument();
  });

  it('J. requires an explicit acknowledgement before the flow can complete', async () => {
    await reachCodesStep();

    const done = screen.getByTestId('confirm-recovery-codes');
    expect(done).toBeDisabled();
    expect(endSessionAfterSecurityChange).not.toHaveBeenCalled();

    await userEvent.click(screen.getByTestId('acknowledge-recovery-codes'));
    expect(done).toBeEnabled();
  });

  it('J2. copies all codes only on an explicit action', async () => {
    await reachCodesStep();

    expect(navigator.clipboard.writeText).not.toHaveBeenCalled();
    await userEvent.click(screen.getByTestId('copy-recovery-codes'));
    expect(navigator.clipboard.writeText).toHaveBeenCalledWith(RECOVERY_CODES.join('\n'));
  });

  it('J3. warns that this is the only time the codes are shown', async () => {
    await reachCodesStep();
    expect(screen.getByText(/only time these codes will be shown/i)).toBeInTheDocument();
  });

  // ── K. forced sign-out ─────────────────────────────────────────────────────────────────────

  it('K. ends the local session once the codes are acknowledged', async () => {
    await reachCodesStep();
    await userEvent.click(screen.getByTestId('acknowledge-recovery-codes'));
    await userEvent.click(screen.getByTestId('confirm-recovery-codes'));

    await waitFor(() => expect(endSessionAfterSecurityChange).toHaveBeenCalledTimes(1));
    // The message says what happens next rather than implying the server killed the token.
    expect(endSessionAfterSecurityChange.mock.calls[0][0]).toMatch(/sign in again/i);
  });

  it('K2. issues no replacement token and makes no further authenticated call', async () => {
    await reachCodesStep();
    const callsBefore = fetchMock.mock.calls.length;

    await userEvent.click(screen.getByTestId('acknowledge-recovery-codes'));
    await userEvent.click(screen.getByTestId('confirm-recovery-codes'));

    await waitFor(() => expect(endSessionAfterSecurityChange).toHaveBeenCalled());
    // Confirming already revoked every refresh family; there is nothing to refresh and asking
    // would just 401.
    expect(fetchMock.mock.calls.length).toBe(callsBefore);
  });

  // ── E / W. nothing sensitive is persisted ──────────────────────────────────────────────────

  it('E. never persists the provisioning material', async () => {
    const captured = captureBrowserStorage();
    await reachSetupStep();

    expectNoSecretsPersisted(captured, [
      ENROLLMENT.manualKey,
      ENROLLMENT.otpauthUri,
      'otpauth://',
      'correct-password',
    ]);
  });

  it('E2. drops the provisioning material from the DOM when the dialog is cancelled', async () => {
    await reachSetupStep();
    await userEvent.click(screen.getByRole('button', { name: /cancel/i }));

    await waitFor(() => expect(screen.queryByTestId('mfa-qr')).not.toBeInTheDocument());
    expect(screen.queryByTestId('mfa-manual-key')).not.toBeInTheDocument();
    expect(document.body.textContent ?? '').not.toContain('JBSWY3DPEHPK3PXP');
  });

  it('W. never persists the recovery codes', async () => {
    const captured = captureBrowserStorage();
    await reachCodesStep();
    await userEvent.click(screen.getByTestId('acknowledge-recovery-codes'));
    await userEvent.click(screen.getByTestId('confirm-recovery-codes'));

    await waitFor(() => expect(endSessionAfterSecurityChange).toHaveBeenCalled());
    expectNoSecretsPersisted(captured, [...RECOVERY_CODES, ENROLLMENT.manualKey, TOKEN]);
  });
});
