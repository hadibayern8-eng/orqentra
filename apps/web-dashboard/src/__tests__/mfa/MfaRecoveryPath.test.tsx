import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { LoginPage } from '@/pages/LoginPage';
import { AuthProvider, useAuth } from '@/context/AuthContext';
import { getAccessToken, clearAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';
import { jsonResponse, makeToken, renderWithProviders } from './testUtils';

/**
 * The recovery-code login path, end to end through the REAL mode switch.
 *
 * <p>
 * The disposable smoke test reported a successful recovery login, but the database showed no
 * session with `mfa_method='recovery_code'` and no consumed code. The backend path is proven
 * against real PostgreSQL by the Stage B suite, so this exercises the half that was not covered:
 * what the browser actually sends after the user clicks "Use a recovery code".
 * </p>
 */

const ORG = '00000000-0000-0000-0000-000000000001';
const ORG_COMPANY_NAME = 'Acme Corp';
/* ORG stays the JWT 'org' claim: the tenant UUID is still what the token carries.
   Only the LOGIN FORM stopped asking a human to type it. */

const CHALLENGE = 'a'.repeat(43);
const RECOVERY_TOKEN = makeToken({ sub: 'u1', org: ORG, role: 'admin', amr: ['pwd', 'mfa'] });
const RECOVERY_CODE = 'A1B2-C3D4-E5F6-G7H8';

function Harness() {
  const { status } = useAuth();
  return (
    <>
      <span data-testid="auth-status">{status}</span>
      <LoginPage />
    </>
  );
}

describe('recovery-code login path', () => {
  let fetchMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    resetRefreshCoordinatorForTests();
    clearAccessToken();
    fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    clearAccessToken();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  /** Password leg -> MFA challenge screen. */
  async function reachChallenge(): Promise<void> {
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 401)); // bootstrap: no session
    renderWithProviders(
      <AuthProvider>
        <Harness />
      </AuthProvider>,
    );
    await screen.findByLabelText(/company name/i);

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ mfaRequired: true, challengeToken: CHALLENGE, expiresIn: 300 }),
    );
    await userEvent.type(screen.getByLabelText(/company name/i), ORG_COMPANY_NAME);
    await userEvent.type(screen.getByLabelText(/email/i), 'admin@acme.test');
    await userEvent.type(screen.getByLabelText(/password/i), 'correct-password');
    await userEvent.click(screen.getByRole('button', { name: /sign in/i }));
    await screen.findByTestId('second-factor-code');
  }

  // ── the control itself ────────────────────────────────────────────────────────────────────

  it('the mode switch does NOT submit the enclosing form', async () => {
    await reachChallenge();
    const callsBefore = fetchMock.mock.calls.length;

    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));

    // The switch lives INSIDE the <form>. A button without an explicit type defaults to
    // type="submit", so if the type were not forwarded to the underlying element, clicking
    // "Use a recovery code" would fire a verification attempt with an empty field — spending a
    // challenge attempt and showing a rejection before the user had typed anything.
    expect(fetchMock.mock.calls.length).toBe(callsBefore);
    expect(await screen.findByLabelText(/recovery code/i)).toBeInTheDocument();
  });

  it('the switch renders a real button carrying type="button"', async () => {
    await reachChallenge();
    const toggle = screen.getByTestId('toggle-second-factor-mode');

    expect(toggle.tagName.toLowerCase()).toBe('button');
    expect(toggle).toHaveAttribute('type', 'button');
  });

  // ── input handling across the switch ──────────────────────────────────────────────────────

  it('accepts a grouped recovery code verbatim after switching', async () => {
    await reachChallenge();
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), RECOVERY_CODE);

    // The digits-only mask belongs to authenticator mode. If it survived the switch, the dashes
    // and letters would be stripped and the backend would receive an unusable value.
    expect((screen.getByTestId('second-factor-code') as HTMLInputElement).value).toBe(RECOVERY_CODE);
  });

  it('clears a half-typed TOTP when switching, so no stale digits are submitted', async () => {
    await reachChallenge();
    await userEvent.type(screen.getByTestId('second-factor-code'), '1234');
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));

    expect((screen.getByTestId('second-factor-code') as HTMLInputElement).value).toBe('');
  });

  it('the maxLength allows a full grouped recovery code', async () => {
    await reachChallenge();
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));

    const input = screen.getByTestId('second-factor-code') as HTMLInputElement;
    // 19 characters for XXXX-XXXX-XXXX-XXXX; a 6-character cap would silently truncate it.
    expect(Number(input.getAttribute('maxlength'))).toBeGreaterThanOrEqual(RECOVERY_CODE.length);
  });

  // ── what actually goes on the wire ────────────────────────────────────────────────────────

  it('submits the recovery VALUE, and only the challenge and the code', async () => {
    await reachChallenge();
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), RECOVERY_CODE);

    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: RECOVERY_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    await waitFor(() => expect(screen.getByTestId('auth-status')).toHaveTextContent('authenticated'));

    const verify = fetchMock.mock.calls.find(([u]) => String(u).includes('/mfa/verify'));
    expect(verify).toBeDefined();
    const raw = (verify![1] as RequestInit).body as string;
    const body = JSON.parse(raw) as Record<string, unknown>;

    expect(body.code).toBe(RECOVERY_CODE);
    expect(body.challengeToken).toBe(CHALLENGE);
    // Which factor verified is the server's determination; the UI's mode is presentation only.
    expect(Object.keys(body).sort()).toEqual(['challengeToken', 'code']);
    expect(raw).not.toContain('mfaMethod');
    expect(raw).not.toContain('amr');
    expect(raw).not.toContain('recovery');
  });

  it('no six-digit TOTP value is ever sent on the recovery path', async () => {
    await reachChallenge();
    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), RECOVERY_CODE);

    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: RECOVERY_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    await waitFor(() => expect(screen.getByTestId('auth-status')).toHaveTextContent('authenticated'));

    const verify = fetchMock.mock.calls.find(([u]) => String(u).includes('/mfa/verify'));
    const body = JSON.parse((verify![1] as RequestInit).body as string) as { code: string };
    // The abandoned TOTP must not leak through as stale submit state.
    expect(body.code).toBe(RECOVERY_CODE);
    expect(body.code).not.toBe('123456');
  });

  it('completes authentication and stores the recovery-assurance token', async () => {
    await reachChallenge();
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), RECOVERY_CODE);

    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: RECOVERY_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    await waitFor(() => expect(screen.getByTestId('auth-status')).toHaveTextContent('authenticated'));
    expect(getAccessToken()).toBe(RECOVERY_TOKEN);
  });

  it('a spent recovery code is refused and does not authenticate', async () => {
    await reachChallenge();
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), RECOVERY_CODE);

    fetchMock.mockResolvedValueOnce(jsonResponse({}, 401));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    expect(await screen.findByText(/not accepted/i)).toBeInTheDocument();
    expect(screen.getByTestId('auth-status')).toHaveTextContent('unauthenticated');
    expect(getAccessToken()).toBeNull();
  });

  it('stays in recovery mode after a rejection, so the next attempt is not masked as TOTP', async () => {
    await reachChallenge();
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), RECOVERY_CODE);

    fetchMock.mockResolvedValueOnce(jsonResponse({}, 401));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));
    await screen.findByText(/not accepted/i);

    // Reverting to the digits-only mask here would make a second recovery attempt impossible.
    expect(screen.getByLabelText(/recovery code/i)).toBeInTheDocument();
  });
});
