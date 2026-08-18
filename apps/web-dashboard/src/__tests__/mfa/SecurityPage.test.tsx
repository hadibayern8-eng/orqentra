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

/** A token whose amr claims TOTP, used to prove the page ignores it. */
const TOTP_SESSION_TOKEN = makeToken({ sub: 'u1', org: 'o1', role: 'admin', amr: ['pwd', 'otp'] });

describe('Settings -> Security', () => {
  let fetchMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    setAccessToken(TOTP_SESSION_TOKEN);
    endSessionAfterSecurityChange.mockReset();
  });

  afterEach(() => {
    clearAccessToken();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const statusResponse = (body: unknown) => fetchMock.mockResolvedValueOnce(jsonResponse(body));

  // ── A. disabled state ──────────────────────────────────────────────────────────────────────

  it('A. shows Off and offers to turn MFA on when no factor is active', async () => {
    statusResponse({ enabled: false });
    renderWithProviders(<SecurityPage />);

    expect(await screen.findByTestId('mfa-status-badge')).toHaveTextContent('Off');
    expect(screen.getByTestId('mfa-enable-button')).toBeInTheDocument();
    expect(screen.queryByTestId('mfa-disable-button')).not.toBeInTheDocument();
    // Names authenticator apps generally, without implying a Microsoft-only integration.
    expect(screen.getByText(/Microsoft Authenticator/i)).toBeInTheDocument();
  });

  // ── B. enabled state ───────────────────────────────────────────────────────────────────────

  it('B. shows On with the method, and offers to turn it off', async () => {
    statusResponse({ enabled: true, factorType: 'totp' });
    renderWithProviders(<SecurityPage />);

    expect(await screen.findByTestId('mfa-status-badge')).toHaveTextContent('On');
    expect(screen.getByTestId('mfa-method')).toHaveTextContent('Authenticator app');
    expect(screen.getByTestId('mfa-disable-button')).toBeInTheDocument();
    expect(screen.queryByTestId('mfa-enable-button')).not.toBeInTheDocument();
  });

  it('B2. never renders internal factor detail', async () => {
    // A defensive response carrying fields the endpoint does not actually return. Even if the
    // contract regressed, the page must not surface seeds, counters or Vault references.
    statusResponse({
      enabled: true,
      factorType: 'totp',
      secretCiphertext: 'vault:v1:LEAKED',
      lastUsedCounter: '58000000',
      secretKeyRef: 'orqentra-mfa',
      id: 'ffffffff-0000-0000-0000-00000000000a',
    });
    const { container } = renderWithProviders(<SecurityPage />);

    await screen.findByTestId('mfa-status-badge');
    const rendered = container.textContent ?? '';
    expect(rendered).not.toContain('vault:');
    expect(rendered).not.toContain('58000000');
    expect(rendered).not.toContain('orqentra-mfa');
    expect(rendered).not.toContain('ffffffff-0000');
  });

  // ── C. the status source ───────────────────────────────────────────────────────────────────

  it('C. reads status from /v1/auth/mfa/status, not from the token', async () => {
    statusResponse({ enabled: false });
    renderWithProviders(<SecurityPage />);

    await screen.findByTestId('mfa-status-badge');
    const [url, init] = fetchMock.mock.calls[0];
    expect(String(url)).toContain('/v1/auth/mfa/status');
    expect((init as RequestInit & { headers: Record<string, string> }).headers.Authorization).toBe(
      `Bearer ${TOTP_SESSION_TOKEN}`,
    );
  });

  it('C2. the token claiming amr=["pwd","otp"] does NOT make the page show On', async () => {
    // The session authenticated with TOTP and the user has since disabled MFA. Configuration
    // state must follow the endpoint, or the page would offer to disable a factor already gone.
    statusResponse({ enabled: false });
    renderWithProviders(<SecurityPage />);

    expect(await screen.findByTestId('mfa-status-badge')).toHaveTextContent('Off');
    expect(screen.getByTestId('mfa-enable-button')).toBeInTheDocument();
  });

  it('C3. surfaces a failure to load rather than guessing a state', async () => {
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 500));
    renderWithProviders(<SecurityPage />);

    expect(await screen.findByRole('alert')).toHaveTextContent(/could not load/i);
    // Neither action is offered: showing "Turn on" for an unknown state would be a guess.
    expect(screen.queryByTestId('mfa-enable-button')).not.toBeInTheDocument();
    expect(screen.queryByTestId('mfa-disable-button')).not.toBeInTheDocument();
  });

  // ── D. enable asks for the password ────────────────────────────────────────────────────────

  it('D. turning MFA on asks for the current password first', async () => {
    statusResponse({ enabled: false });
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-enable-button'));

    expect(await screen.findByTestId('mfa-enroll-password')).toBeInTheDocument();
    // No enrollment request has been made yet — the password gate comes first.
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  // ── T / U. disable ─────────────────────────────────────────────────────────────────────────

  it('T. turning MFA off requires BOTH a password and a second factor', async () => {
    statusResponse({ enabled: true, factorType: 'totp' });
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    expect(await screen.findByTestId('mfa-disable-password')).toBeInTheDocument();
    expect(screen.getByTestId('second-factor-code')).toBeInTheDocument();

    // Password alone is refused client-side without a request being made.
    await userEvent.type(screen.getByTestId('mfa-disable-password'), 'pw');
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));
    expect(fetchMock).toHaveBeenCalledTimes(1);

    // Both together do issue the request.
    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse(undefined, 204));
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    const body = JSON.parse((fetchMock.mock.calls[1][1] as RequestInit).body as string);
    expect(body).toEqual({ currentPassword: 'pw', code: '123456' });
  });

  it('U. a successful disable ends the local session', async () => {
    statusResponse({ enabled: true, factorType: 'totp' });
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    await userEvent.type(await screen.findByTestId('mfa-disable-password'), 'pw');
    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse(undefined, 204));
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));

    // The backend revoked every refresh family; the stateless access token is dropped here
    // because nothing else can revoke it.
    await waitFor(() => expect(endSessionAfterSecurityChange).toHaveBeenCalledTimes(1));
    expect(endSessionAfterSecurityChange.mock.calls[0][0]).toMatch(/sign in again/i);
  });

  it('U2. a recovery code is accepted as the second factor for disable', async () => {
    statusResponse({ enabled: true, factorType: 'totp' });
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    await userEvent.type(await screen.findByTestId('mfa-disable-password'), 'pw');
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), 'A1B2-C3D4-E5F6-G7H8');
    fetchMock.mockResolvedValueOnce(jsonResponse(undefined, 204));
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));

    await waitFor(() => expect(endSessionAfterSecurityChange).toHaveBeenCalled());
    const body = JSON.parse((fetchMock.mock.calls[1][1] as RequestInit).body as string);
    expect(body.code).toBe('A1B2-C3D4-E5F6-G7H8');
  });

  // ── S. an outage is not a wrong code ───────────────────────────────────────────────────────

  it('S. a 503 during disable is not reported as a wrong code', async () => {
    statusResponse({ enabled: true, factorType: 'totp' });
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    await userEvent.type(await screen.findByTestId('mfa-disable-password'), 'pw');
    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse({}, 503));
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/temporarily unavailable/i);
    expect(alert).not.toHaveTextContent(/password/i);
    expect(endSessionAfterSecurityChange).not.toHaveBeenCalled();
  });

  // ── V / W. client authority and storage ────────────────────────────────────────────────────

  it('V. never sends mfaMethod, amr or a factor type as client authority', async () => {
    statusResponse({ enabled: true, factorType: 'totp' });
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    await userEvent.type(await screen.findByTestId('mfa-disable-password'), 'pw');
    await userEvent.click(screen.getByTestId('toggle-second-factor-mode'));
    await userEvent.type(screen.getByTestId('second-factor-code'), 'A1B2-C3D4-E5F6-G7H8');
    fetchMock.mockResolvedValueOnce(jsonResponse(undefined, 204));
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    const raw = (fetchMock.mock.calls[1][1] as RequestInit).body as string;
    // Even though the UI knows the user chose "recovery code", that choice is presentation only.
    // The server decides what verified.
    expect(raw).not.toContain('mfaMethod');
    expect(raw).not.toContain('amr');
    expect(raw).not.toContain('factorType');
    expect(Object.keys(JSON.parse(raw)).sort()).toEqual(['code', 'currentPassword']);
  });

  it('W. writes no MFA material to browser storage', async () => {
    const captured = captureBrowserStorage();
    statusResponse({ enabled: true, factorType: 'totp' });
    renderWithProviders(<SecurityPage />);

    await userEvent.click(await screen.findByTestId('mfa-disable-button'));
    await userEvent.type(await screen.findByTestId('mfa-disable-password'), 'sup3r-secret-pw');
    await userEvent.type(screen.getByTestId('second-factor-code'), '123456');
    fetchMock.mockResolvedValueOnce(jsonResponse(undefined, 204));
    await userEvent.click(screen.getByTestId('mfa-disable-submit'));

    await waitFor(() => expect(endSessionAfterSecurityChange).toHaveBeenCalled());
    expectNoSecretsPersisted(captured, ['sup3r-secret-pw', '123456', TOTP_SESSION_TOKEN]);
  });
});
