import type { CookieOptions, Response, Request } from 'express';
import type { ConfigService } from '@nestjs/config';

/**
 * The refresh token is delivered to browsers as an HttpOnly cookie and is never returned in
 * response JSON.
 *
 * docs/08_SECURITY_RULES.md is explicit: refresh tokens belong in an HttpOnly Secure cookie and
 * are forbidden from JavaScript memory and localStorage. The previous implementation returned
 * the raw token in the login/refresh response body, which meant any client had to hold it in JS
 * — exactly the storage the rules forbid, and reachable by any XSS on the page.
 */
export const REFRESH_COOKIE_NAME = 'orqentra_refresh';

/**
 * Path scoping: the cookie is only ever sent to the auth surface, so ordinary resource calls
 * never carry the refresh credential and it cannot leak through an unrelated handler's logs.
 */
export const REFRESH_COOKIE_PATH = '/v1/auth';

/** Exported for test: only the literal 'false' disables Secure; everything else stays secure. */
export function isSecureEnabled(config: ConfigService): boolean {
  const raw = config.get<unknown>('REFRESH_COOKIE_SECURE');
  if (raw === false) return false;
  return String(raw ?? 'true').trim().toLowerCase() !== 'false';
}

/**
 * Cookie lifetime, tracking the session's absolute ceiling.
 *
 * Lives here rather than on a controller so that every endpoint which sets the cookie — password
 * login, refresh, and MFA completion — derives it from one place. Three controllers each reading
 * the config key themselves is three chances for one of them to drift.
 */
export function refreshCookieMaxAgeMs(config: ConfigService): number {
  return config.get<number>('REFRESH_TOKEN_EXPIRES_DAYS', 7) * 86_400_000;
}

export function refreshCookieOptions(config: ConfigService, maxAgeMs: number): CookieOptions {
  return {
    httpOnly: true,

    // Configurable ONLY so a local http://localhost dev origin can work. Defaults to true, so
    // disabling it is deliberate and visible rather than an accident of environment detection.
    //
    // Parsed from the raw string here rather than trusting a boolean conversion: ConfigService
    // returns process.env values verbatim, and the string 'false' is truthy in JavaScript. Only
    // the exact literal 'false' disables the flag; anything else keeps the secure default, so
    // a typo fails safe rather than silently sending the refresh cookie over plaintext HTTP.
    secure: isSecureEnabled(config),

    // Strict is viable because Orqentra is same-site: in development the dashboard and IAM are
    // both on localhost (different ports do not make a request cross-site), and in production
    // Kong is documented as the single entry point. Strict means the browser withholds this
    // cookie on cross-site requests, which is what removes CSRF exposure for the cookie-
    // authenticated refresh and logout endpoints.
    //
    // If the deployment ever becomes genuinely cross-site, Strict stops working and the correct
    // response is a dedicated CSRF mechanism — NOT quietly relaxing this to 'none'.
    sameSite: 'strict',

    path: REFRESH_COOKIE_PATH,

    // Host-only: no Domain attribute, so the cookie is not shared with sibling subdomains.
    maxAge: maxAgeMs,
  };
}

export function setRefreshCookie(
  res: Response,
  config: ConfigService,
  rawToken: string,
  maxAgeMs: number,
): void {
  res.cookie(REFRESH_COOKIE_NAME, rawToken, refreshCookieOptions(config, maxAgeMs));
}

/**
 * Clears the cookie. Attributes must match those used when setting it or the browser keeps the
 * original. Note that clearing the cookie is only the client-side half of logout — database
 * family revocation is what actually ends the session.
 */
export function clearRefreshCookie(res: Response, config: ConfigService): void {
  res.clearCookie(REFRESH_COOKIE_NAME, { ...refreshCookieOptions(config, 0), maxAge: undefined });
}

export function readRefreshCookie(req: Request): string | null {
  const cookies = (req as Request & { cookies?: Record<string, string> }).cookies;
  const value = cookies?.[REFRESH_COOKIE_NAME];
  return typeof value === 'string' && value.length > 0 ? value : null;
}
