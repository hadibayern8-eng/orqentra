import type { ReactElement } from 'react';
// Imported explicitly rather than relying on `globals: true`: the vitest global types are not in
// this project's tsconfig, so `npx tsc --noEmit` would report them as undefined names.
import { expect, vi } from 'vitest';
import { render } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';

/** Minimal palette: these tests assert behaviour, not brand colour. */
const theme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

export function renderWithProviders(ui: ReactElement) {
  return render(
    <FluentProvider theme={theme}>
      <MemoryRouter>{ui}</MemoryRouter>
    </FluentProvider>,
  );
}

/**
 * Records everything written to localStorage and sessionStorage during a test.
 *
 * <p>
 * Used to prove a NEGATIVE, which is the whole point: no MFA material — challenge token, seed,
 * manual key, otpauth URI, recovery codes, submitted codes or password — may reach persistent
 * browser storage, where an XSS could read it long after the tab closed. Asserting that a
 * specific key is absent would only prove that one key; recording every write and then scanning
 * for the actual secret values proves it regardless of what name the code chose.
 * </p>
 */
export function captureBrowserStorage(): { writes: Array<{ key: string; value: string }> } {
  const writes: Array<{ key: string; value: string }> = [];

  for (const storage of [window.localStorage, window.sessionStorage]) {
    const original = storage.setItem.bind(storage);
    vi.spyOn(storage, 'setItem').mockImplementation((key: string, value: string) => {
      writes.push({ key, value });
      original(key, value);
    });
  }

  return { writes };
}

/** Asserts none of the given secrets reached browser storage. */
export function expectNoSecretsPersisted(
  captured: { writes: Array<{ key: string; value: string }> },
  secrets: string[],
): void {
  const haystack = captured.writes.map((w) => `${w.key}=${w.value}`).join('\n');
  for (const secret of secrets) {
    expect(haystack).not.toContain(secret);
  }
}

/** A JWT-shaped string. Only the payload matters; the UI never verifies the signature. */
export function makeToken(claims: Record<string, unknown>): string {
  const b64 = (o: unknown) =>
    btoa(JSON.stringify(o)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${b64({ alg: 'RS256', typ: 'JWT' })}.${b64(claims)}.sig`;
}

/** A `fetch` response double. */
export function jsonResponse(body: unknown, status = 200): Response {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
  } as Response;
}
