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

const DEFAULT_IAM_URL = import.meta.env.VITE_ORQENTRA_IAM_URL ?? 'http://localhost:3001';

export interface AccessTokenResponse {
  accessToken: string;
  expiresIn: number;
}

export interface LoginCredentials {
  organizationId: string;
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

function iamUrl(path: string): string {
  return `${DEFAULT_IAM_URL}/v1/auth${path}`;
}

export async function login(
  credentials: LoginCredentials,
  signal?: AbortSignal,
): Promise<AccessTokenResponse> {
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

  return (await res.json()) as AccessTokenResponse;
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
