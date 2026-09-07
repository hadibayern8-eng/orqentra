/**
 * Direct calls to orqentra-iam.
 *
 * Every one of these uses `credentials: 'include'` so the browser sends and accepts the HttpOnly
 * `orqentra_refresh` cookie. The cookie's value is never visible to this code — that is the
 * point. IAM's CORS allowlist must name this origin explicitly; a wildcard is rejected by
 * browsers once credentials are involved.
 *
 * These functions never return, log, or store a refresh token, because IAM never puts one in the
 * response body.
 */

import type { LoginOutcome } from './mfaApi';

const DEFAULT_IAM_URL = import.meta.env.VITE_ORQENTRA_IAM_URL ?? 'http://localhost:3001';

export interface AccessTokenResponse {
  accessToken: string;
  expiresIn: number;
}

export interface LoginCredentials {
  /**
   * The company name as the operator knows it - NOT a tenant UUID.
   *
   * Sent verbatim. Normalization (NFKC, whitespace, case) is the server's decision and must
   * stay there: a client that pre-normalized would be a second implementation of a rule that
   * has to hold identically in three places, and the browser is the one place it cannot be
   * enforced.
   */
  companyName: string;
  email: string;
  password: string;
}

/** Thrown for any authentication failure. Carries no server detail beyond the status. */
export class AuthError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
    this.name = 'AuthError';
  }
}

/** Shared by authApi and mfaApi so there is exactly one IAM base URL in the client. */
export function iamUrl(path: string): string {
  return `${DEFAULT_IAM_URL}/v1/auth${path}`;
}

/**
 * Submits a password.
 *
 * <p>
 * Returns EITHER an authenticated session OR an MFA challenge — see {@link LoginOutcome}. The
 * caller MUST discriminate on `mfaRequired`. Checking whether `accessToken` is truthy is the
 * wrong test and a dangerous habit: on the challenge response the property is genuinely absent
 * rather than null, so any code that treats "no token yet" as a transient condition rather than
 * as "not authenticated" would be reading a shape that does not exist.
 * </p>
 *
 * <p>
 * A challenge response is NOT authentication. No session, no refresh cookie and no access token
 * exist at that point; the password proved only the first factor.
 * </p>
 */
export async function login(
  credentials: LoginCredentials,
  signal?: AbortSignal,
): Promise<LoginOutcome> {
  const res = await fetch(iamUrl('/login'), {
    method: 'POST',
    credentials: 'include',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(credentials),
    signal,
  });

  if (!res.ok) {
    // Deliberately uniform: IAM already refuses to say whether the email exists, and repeating
    // a distinct message per status here would rebuild that oracle in the UI.
    throw new AuthError('Sign-in failed', res.status);
  }

  return (await res.json()) as LoginOutcome;
}

/**
 * Exchanges the HttpOnly refresh cookie for a new access token. Sends no body: the credential
 * is the cookie, which keeps it out of URLs, request logs and referrers.
 */
export async function refresh(signal?: AbortSignal): Promise<AccessTokenResponse> {
  const res = await fetch(iamUrl('/refresh'), {
    method: 'POST',
    credentials: 'include',
    signal,
  });

  if (!res.ok) throw new AuthError('Session expired', res.status);

  return (await res.json()) as AccessTokenResponse;
}

/**
 * Revokes the session family server-side. The access token is required because IAM's logout
 * endpoint is JWT-guarded; the refresh cookie identifies which family to revoke.
 */
export async function logout(accessToken: string | null): Promise<void> {
  const res = await fetch(iamUrl('/logout'), {
    method: 'POST',
    credentials: 'include',
    headers: accessToken ? { Authorization: `Bearer ${accessToken}` } : undefined,
  });

  // Surfaced rather than swallowed: the caller still clears local state, but it must not report
  // that the server revoked the session when it did not.
  if (!res.ok && res.status !== 204) {
    throw new AuthError('Sign-out could not be completed on the server', res.status);
  }
}
