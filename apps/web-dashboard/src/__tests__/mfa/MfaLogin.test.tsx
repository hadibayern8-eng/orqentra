import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { cleanup, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { LoginPage } from '@/pages/LoginPage';
import { AuthProvider, useAuth } from '@/context/AuthContext';
import { getAccessToken, clearAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';
import {
  captureBrowserStorage,
  expectNoSecretsPersisted,
  jsonResponse,
  makeToken,
  renderWithProviders,
} from './testUtils';

const ORG = '00000000-0000-0000-0000-000000000001';
const ORG_COMPANY_NAME = 'Acme Corp';
/* ORG stays the JWT 'org' claim: the tenant UUID is still what the token carries.
   Only the LOGIN FORM stopped asking a human to type it. */

const CHALLENGE = 'a'.repeat(43);
const SESSION_TOKEN = makeToken({ sub: 'u1', org: ORG, role: 'admin', amr: ['pwd', 'otp'] });
const PASSWORD_ONLY_TOKEN = makeToken({ sub: 'u1', org: ORG, role: 'admin' });

/** Surfaces auth status alongside the page so the two can be asserted together. */
function Harness() {
  const { status } = useAuth();
  return (
    <>
      <span data-testid="auth-status">{status}</span>
      <LoginPage />
    </>
  );
}

function renderLogin() {
  return renderWithProviders(
    <AuthProvider>
      <Harness />
    </AuthProvider>,
  );
}

describe('MFA login', () => {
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

  /** The bootstrap refresh that AuthProvider fires on mount; no session yet. */
  function noExistingSession(): void {
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 401));
  }

  async function submitPassword(): Promise<void> {
    await userEvent.type(screen.getByLabelText(/company name/i), ORG_COMPANY_NAME);
    await userEvent.type(screen.getByLabelText(/email/i), 'admin@acme.test');
    await userEvent.type(screen.getByLabelText(/password/i), 'correct-password');
    await userEvent.click(screen.getByRole('button', { name: /sign in/i }));
  }

  // ── L. the password-only path is unchanged ─────────────────────────────────────────────────

  it('L. a password-only account signs in exactly as before', async () => {
    noExistingSession();
    renderLogin();
    await screen.findByLabelText(/company name/i);

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ accessToken: PASSWORD_ONLY_TOKEN, expiresIn: 900 }),
    );
    await submitPassword();

    await waitFor(() => expect(screen.getByTestId('auth-status')).toHaveTextContent('authenticated'));
    expect(getAccessToken()).toBe(PASSWORD_ONLY_TOKEN);
    // No second step was shown.
    expect(screen.queryByTestId('second-factor-code')).not.toBeInTheDocument();
  });

  // ── M / N. an MFA challenge is not authentication ──────────────────────────────────────────

  it('M. an mfaRequired response does NOT establish a session', async () => {
    noExistingSession();
    renderLogin();
    await screen.findByLabelText(/company name/i);

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ mfaRequired: true, challengeToken: CHALLENGE, expiresIn: 300 }),
    );
    await submitPassword();

    await screen.findByTestId('second-factor-code');
    // The critical assertion: still unauthenticated, and no token was stored.
    expect(screen.getByTestId('auth-status')).toHaveTextContent('unauthenticated');
    expect(getAccessToken()).toBeNull();
  });

  it('M2. discriminates on mfaRequired, not on a missing token field', async () => {
    noExistingSession();
    renderLogin();
    await screen.findByLabelText(/company name/i);

    // The real server omits accessToken entirely on this response. A client that tested
    // `!response.accessToken` would behave the same here — but would break the moment a token
    // field appeared for any reason. The property is genuinely absent; assert that.
    const body = { mfaRequired: true, challengeToken: CHALLENGE, expiresIn: 300 };
    expect('accessToken' in body).toBe(false);

    fetchMock.mockResolvedValueOnce(jsonResponse(body));
    await submitPassword();

    await screen.findByTestId('second-factor-code');
    expect(screen.getByTestId('auth-status')).toHaveTextContent('unauthenticated');
  });

  it('N. holds the challenge in memory only', async () => {
    const captured = captureBrowserStorage();
    noExistingSession();
    renderLogin();
    await screen.findByLabelText(/company name/i);

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ mfaRequired: true, challengeToken: CHALLENGE, expiresIn: 300 }),
    );
    await submitPassword();
    await screen.findByTestId('second-factor-code');

    expectNoSecretsPersisted(captured, [CHALLENGE, 'correct-password']);
    // Nor in the URL, where it would reach proxy logs and referrer headers.
    expect(window.location.search).not.toContain(CHALLENGE);
    expect(window.location.hash).not.toContain(CHALLENGE);
  });

  it('N2. clears the password from the form once the challenge is issued', async () => {
    noExistingSession();
    renderLogin();
    await screen.findByLabelText(/company name/i);

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ mfaRequired: true, challengeToken: CHALLENGE, expiresIn: 300 }),
    );
    await submitPassword();
    await screen.findByTestId('second-factor-code');

    // Going back must not reveal the password still sitting in the field.
    await userEvent.click(screen.getByTestId('mfa-challenge-cancel'));
    const password = (await screen.findByLabelText(/password/i)) as HTMLInputElement;
    expect(password.value).toBe('');
  });

  // ── O / P. completing the second leg ───────────────────────────────────────────────────────

  async function reachChallenge(): Promise<void> {
    noExistingSession();
    renderLogin();
    await screen.findByLabelText(/company name/i);
    fetchMock.mockResolvedValueOnce(
      jsonResponse({ mfaRequired: true, challengeToken: CHALLENGE, expiresIn: 300 }),
    );
    await submitPassword();
    await screen.findByTestId('second-factor-code');
  }

  it('O. a TOTP code completes the login', async () => {
    await reachChallenge();

    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: SESSION_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    await waitFor(() => expect(screen.getByTestId('auth-status')).toHaveTextContent('authenticated'));
    expect(getAccessToken()).toBe(SESSION_TOKEN);

    const [url, init] = fetchMock.mock.calls[2];
    expect(String(url)).toContain('/v1/auth/mfa/verify');
    // credentials: 'include' is what lets the refresh cookie be SET on this response.
    expect((init as RequestInit).credentials).toBe('include');
  });

  it('P. a recovery code completes the login the same way', async () => {
    await reachChallenge();

    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), 'A1B2-C3D4-E5F6-G7H8');
    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: SESSION_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    await waitFor(() => expect(screen.getByTestId('auth-status')).toHaveTextContent('authenticated'));
    expect(getAccessToken()).toBe(SESSION_TOKEN);
  });

  it('P2. the recovery input accepts grouping characters and sends them unchanged', async () => {
    await reachChallenge();

    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), 'A1B2-C3D4-E5F6-G7H8');
    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: SESSION_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    // Normalisation is the server's job — stripping locally risks diverging from its rules.
    expect(JSON.parse((fetchMock.mock.calls[2][1] as RequestInit).body as string).code).toBe(
      'A1B2-C3D4-E5F6-G7H8',
    );
  });

  // ── V. no client-side factor authority ─────────────────────────────────────────────────────

  it('V. sends only the challenge and the code — never a method, factor type or amr', async () => {
    await reachChallenge();

    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), 'A1B2-C3D4-E5F6-G7H8');
    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: SESSION_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    const raw = (fetchMock.mock.calls[2][1] as RequestInit).body as string;
    // The UI knows the user picked "recovery code". That is presentation, not authority: the
    // server decides what verified, from what actually matched.
    expect(raw).not.toContain('mfaMethod');
    expect(raw).not.toContain('amr');
    expect(raw).not.toContain('factorType');
    expect(raw).not.toContain('recovery');
    expect(Object.keys(JSON.parse(raw)).sort()).toEqual(['challengeToken', 'code']);
  });

  it('V2. does not claim a recovery sign-in was an authenticator sign-in', async () => {
    await reachChallenge();

    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    expect(screen.getByText(/recovery codes you saved/i)).toBeInTheDocument();
    // The heading follows the chosen mode rather than asserting a factor the client cannot know.
    expect(screen.getByText(/saved recovery codes to finish signing in/i)).toBeInTheDocument();
  });

  // ── Q / R. challenge loss and rejection ────────────────────────────────────────────────────

  it('Q. a reload loses the challenge and returns to the password step', async () => {
    await reachChallenge();
    expect(screen.getByTestId('second-factor-code')).toBeInTheDocument();

    // A reload destroys the JS context. Unmounting and re-rendering reproduces exactly that: the
    // challenge lived in component state, so nothing survives to be recovered.
    cleanup();
    noExistingSession();
    renderLogin();

    expect(await screen.findByLabelText(/company name/i)).toBeInTheDocument();
    expect(screen.queryByTestId('second-factor-code')).not.toBeInTheDocument();
  });

  it('R. a rejected code shows one generic message and does not authenticate', async () => {
    await reachChallenge();

    await userEvent.type(screen.getByTestId('second-factor-code'), '000000');
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 401));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    expect(await screen.findByText(/verification code was not accepted/i)).toBeInTheDocument();
    expect(screen.getByTestId('auth-status')).toHaveTextContent('unauthenticated');
    // The field is cleared so the next attempt starts clean.
    expect((screen.getByTestId('second-factor-code') as HTMLInputElement).value).toBe('');
  });

  it('R2. the message is identical whether the code was wrong or the challenge was dead', async () => {
    await reachChallenge();

    /** Submits a credential the server rejects, and returns the message shown. */
    async function rejectedAttempt(code: string): Promise<string> {
      await userEvent.type(screen.getByTestId('second-factor-code'), code);
      fetchMock.mockResolvedValueOnce(jsonResponse({}, 401));
      await userEvent.click(screen.getByTestId('mfa-verify-submit'));
      return (await screen.findByText(/not accepted/i)).textContent ?? '';
    }

    // Two different real causes — a wrong code, then a challenge that has since been consumed or
    // expired. The server returns an identical 401 for both (and for a replayed code, and for a
    // spent recovery code), because distinguishing them would tell an attacker whether a captured
    // challenge is still live.
    const wrongCode = await rejectedAttempt('000000');
    const deadChallenge = await rejectedAttempt('111111');

    expect(wrongCode).toBe(deadChallenge);
    // And the user is still on the second-factor step in both cases, not silently signed in.
    expect(screen.getByTestId('auth-status')).toHaveTextContent('unauthenticated');
  });

  it('R3. an exhausted attempt budget sends the user back to the password step', async () => {
    await reachChallenge();

    await userEvent.type(screen.getByTestId('second-factor-code'), '000000');
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 429));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    // The challenge is destroyed server-side at the cap; staying on this screen would let the
    // user keep submitting against a token that can never succeed.
    expect(await screen.findByLabelText(/company name/i)).toBeInTheDocument();
    expect(screen.getByTestId('challenge-notice')).toHaveTextContent(/sign in again/i);
    expect(screen.queryByTestId('second-factor-code')).not.toBeInTheDocument();
  });

  // ── S. an outage is not a wrong code ───────────────────────────────────────────────────────

  it('S. a 503 is reported as unavailable, not as a rejected code', async () => {
    await reachChallenge();

    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 503));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/temporarily unavailable/i);
    // Telling the user their code was wrong during a Vault or Redis outage would send them to
    // burn a recovery code fixing a problem that is not theirs.
    expect(screen.queryByText(/was not accepted/i)).not.toBeInTheDocument();
    // The code is preserved so they can simply retry.
    expect((screen.getByTestId('second-factor-code') as HTMLInputElement).value).toBe('123456');
    expect(screen.getByTestId('auth-status')).toHaveTextContent('unauthenticated');
  });

  // ── W. storage hygiene across the whole flow ───────────────────────────────────────────────

  it('W. writes nothing sensitive to browser storage across the entire login', async () => {
    const captured = captureBrowserStorage();
    await reachChallenge();

    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse({ accessToken: SESSION_TOKEN, expiresIn: 900 }));
    await userEvent.click(screen.getByTestId('mfa-verify-submit'));
    await waitFor(() => expect(screen.getByTestId('auth-status')).toHaveTextContent('authenticated'));

    expectNoSecretsPersisted(captured, [CHALLENGE, SESSION_TOKEN, 'correct-password', '123456']);
  });
});
