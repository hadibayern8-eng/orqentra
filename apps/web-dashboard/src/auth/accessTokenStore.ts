/**
 * In-memory access-token store.
 *
 * The access token lives in a module-scoped variable and NOWHERE else. It is deliberately not
 * written to localStorage, sessionStorage, IndexedDB, cookies, or any other persistent browser
 * storage: docs/08_SECURITY_RULES.md permits "JavaScript memory only" for access tokens, and
 * anything persistent is readable by an XSS long after the tab is closed.
 *
 * Losing the token on reload is the intended consequence. The application recovers it at
 * startup by exchanging the HttpOnly refresh cookie — see AuthProvider's bootstrap.
 *
 * The refresh token never appears here at all: it is HttpOnly, so JavaScript cannot read it
 * even in principle.
 */

let accessToken: string | null = null;

/** Notifies the auth layer when the token is cleared by the transport (e.g. refresh failed). */
type ClearedListener = () => void;
let onCleared: ClearedListener | null = null;

export function getAccessToken(): string | null {
  return accessToken;
}

export function setAccessToken(token: string | null): void {
  accessToken = token;
}

export function clearAccessToken(): void {
  accessToken = null;
  onCleared?.();
}

/**
 * Lets AuthProvider react when the API client clears the token after an unrecoverable refresh
 * failure, so React state and the transport cannot disagree about whether we are signed in.
 */
export function setOnAccessTokenCleared(listener: ClearedListener | null): void {
  onCleared = listener;
}
