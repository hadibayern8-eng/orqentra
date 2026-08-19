/**
 * Sanitises a post-authentication redirect target.
 *
 * <h3>Why this is not just a string</h3>
 * <p>
 * A `returnTo` taken at face value is a textbook open redirect: a link to
 * `/login?returnTo=https://evil.example/login` sends the user somewhere that looks like a
 * continuation of signing in, on a domain the attacker controls. That is a credential-phishing
 * primitive handed out by our own application, so the value is treated as untrusted input and
 * reduced to an internal path or discarded.
 * </p>
 *
 * <h3>What is rejected, and why each case matters</h3>
 * <ul>
 *   <li><b>Absolute URLs</b> — `https://evil.example/x`. The obvious case.</li>
 *   <li><b>Protocol-relative URLs</b> — `//evil.example/x`. These carry no scheme, so a naive
 *       "starts with /" check accepts them and the browser then treats them as absolute. This is
 *       the case such checks miss most often.</li>
 *   <li><b>Backslash variants</b> — `/\evil.example`, `\\evil.example`. Browsers normalise
 *       backslashes to forward slashes, so these become protocol-relative too.</li>
 *   <li><b>Control characters</b> — a tab or newline is STRIPPED by the browser before the URL is
 *       parsed, so a value can look harmless here and become protocol-relative afterwards.</li>
 *   <li><b>Anything not starting with a single `/`</b> — a bare `evil.example` resolves relative
 *       to the current directory, which is unpredictable rather than safe.</li>
 *   <li><b>`/login` itself</b> — harmless but pointless, and it produces a redirect loop.</li>
 * </ul>
 *
 * <p>
 * An allowlist of known routes was considered and rejected: it would silently drop legitimate
 * deep links carrying path parameters, and the property that actually matters is "same origin,
 * path only", which this expresses directly.
 * </p>
 */
export const LOGIN_PATH = '/login';

/** True when the string contains any C0 control character or DEL. */
function hasControlCharacter(value: string): boolean {
  for (let i = 0; i < value.length; i += 1) {
    const code = value.charCodeAt(i);
    if (code <= 0x1f || code === 0x7f) return true;
  }
  return false;
}

export function safeReturnTo(raw: string | null | undefined): string | null {
  if (!raw) return null;

  // Percent-encoding can hide a leading slash pair, so decode before inspecting. A malformed
  // sequence is not something to reason about — discard it.
  let value: string;
  try {
    value = decodeURIComponent(raw);
  } catch {
    return null;
  }

  value = value.trim();
  if (value.length === 0) return null;

  // Checked BEFORE the shape rules: stripping happens in the browser, so a control character
  // could turn an apparently-safe value into a protocol-relative one after these checks pass.
  if (hasControlCharacter(value)) return null;

  // Must be a rooted path, and must not be protocol-relative in any spelling.
  if (!value.startsWith('/')) return null;
  if (value.startsWith('//')) return null;
  if (value.includes('\\')) return null;

  // A scheme is disqualifying even behind leading slashes.
  if (/^\/+[a-z][a-z0-9+.-]*:/i.test(value)) return null;

  if (value === LOGIN_PATH || value.startsWith(`${LOGIN_PATH}?`)) return null;

  return value;
}
