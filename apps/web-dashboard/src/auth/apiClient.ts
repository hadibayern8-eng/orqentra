import { clearAccessToken, getAccessToken, setAccessToken } from './accessTokenStore';
import { AuthError, refresh } from './authApi';

/**
 * The single authenticated transport for every orqentra-api request.
 *
 * Two responsibilities that must not be duplicated per service module:
 *
 *  1. Attach `Authorization: Bearer <access token>` from the in-memory store.
 *  2. On 401, refresh ONCE — coordinated across all in-flight requests — and retry.
 *
 * SINGLE-FLIGHT IS A SECURITY REQUIREMENT, not an optimisation. Since Batch B the backend
 * treats reuse of a consumed refresh token as a replay attack and revokes the entire session
 * family. If three requests each 401'd and each called /auth/refresh, two of them would present
 * the same cookie value the first had already consumed, and the user would be forcibly signed
 * out by their own dashboard. One shared in-flight promise is what prevents that.
 */

const DEFAULT_API_URL = import.meta.env.VITE_ORQENTRA_API_URL ?? 'http://localhost:5000';

/** The one in-flight refresh, shared by every caller that needs a new token. */
let inFlightRefresh: Promise<string> | null = null;

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}

/**
 * Returns a fresh access token, coalescing concurrent callers onto one network request.
 *
 * Exported for tests so the coalescing behaviour can be asserted directly rather than inferred.
 */
export async function refreshAccessTokenSingleFlight(): Promise<string> {
  if (inFlightRefresh) return inFlightRefresh;

  inFlightRefresh = (async () => {
    try {
      const { accessToken } = await refresh();
      setAccessToken(accessToken);
      return accessToken;
    } catch (err) {
      // Unrecoverable: the cookie is missing, expired, revoked, or the family was compromised.
      // Clearing here (rather than only in React) keeps transport and UI state in agreement.
      clearAccessToken();
      throw err;
    } finally {
      // Cleared in `finally` so a failed refresh does not pin every later request to the same
      // rejected promise.
      inFlightRefresh = null;
    }
  })();

  return inFlightRefresh;
}

/** Test-only: drops any in-flight refresh so cases do not leak state into each other. */
export function resetRefreshCoordinatorForTests(): void {
  inFlightRefresh = null;
}

interface RequestOptions extends Omit<RequestInit, 'headers'> {
  headers?: Record<string, string>;
  /** Internal: prevents an infinite refresh/retry loop. */
  _isRetry?: boolean;
}

/**
 * Performs an authenticated request against orqentra-api.
 *
 * `credentials` is deliberately left at the default: the refresh cookie is scoped to IAM's
 * `/v1/auth` path and has no business being attached to resource calls.
 */
export async function apiFetch(path: string, options: RequestOptions = {}): Promise<Response> {
  const { headers = {}, _isRetry = false, ...rest } = options;

  const token = getAccessToken();
  const res = await fetch(`${DEFAULT_API_URL}${path}`, {
    ...rest,
    headers: {
      ...headers,
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
  });

  // 403 means authenticated but not permitted. Refreshing would be pointless — a new token
  // carries the same claims — and would burn a rotation for nothing. Only 401 is an
  // authentication problem.
  if (res.status !== 401 || _isRetry) return res;

  try {
    await refreshAccessTokenSingleFlight();
  } catch {
    // Refresh failed; surface the original 401 rather than the refresh error, so callers see a
    // consistent "not authenticated" signal.
    return res;
  }

  // Exactly one retry. `_isRetry` guarantees a second 401 propagates instead of looping.
  return apiFetch(path, { ...options, _isRetry: true });
}

/**
 * The user-facing message for a failed response.
 *
 * 403 gets human copy rather than `Request failed: 403`. Role-aware rendering means a user should
 * rarely reach one, but "rarely" is not "never": a stale tab, a bookmarked view, a role changed
 * mid-session, a direct API call, or a future UI defect can all produce one, and none of those
 * should surface a bare status code.
 *
 * The message deliberately names no policy, role or internal rule. Telling a user which policy
 * refused them describes the authorization model to someone who just failed it, and it would go
 * stale the moment the model changed.
 */
export function messageForStatus(status: number): string {
  if (status === 403) return "You don't have permission to perform this action.";
  return `Request failed: ${status}`;
}

/** Convenience wrapper returning the standard `{ data }` envelope's payload. */
export async function apiGet<T>(path: string): Promise<T> {
  const res = await apiFetch(path);
  if (!res.ok) throw new ApiError(messageForStatus(res.status), res.status);
  const json = (await res.json()) as { data: T };
  return json.data;
}

export async function apiSend<T>(
  path: string,
  method: 'POST' | 'PATCH' | 'PUT' | 'DELETE',
  body?: unknown,
): Promise<T> {
  const res = await apiFetch(path, {
    method,
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!res.ok) throw new ApiError(messageForStatus(res.status), res.status);
  const json = (await res.json()) as { data: T };
  return json.data;
}

export { AuthError };
