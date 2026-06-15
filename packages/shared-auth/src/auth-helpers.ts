import type { JwtPayload } from './jwt-payload.interface.js';
import { AuthError } from './auth-error.js';

/**
 * Extracts and returns the organization_id from a verified JWT payload.
 * Throws AuthError if the claim is absent or empty.
 */
export function requireOrganizationId(payload: JwtPayload): string {
  if (!payload.org) {
    throw new AuthError(
      'AUTH_ORG_MISSING',
      'JWT payload is missing the required organization (org) claim',
    );
  }
  return payload.org;
}

/**
 * Asserts the JWT role claim is one of the allowed roles.
 * Throws AuthError if the role is not permitted.
 */
export function requireRole(payload: JwtPayload, allowedRoles: readonly string[]): void {
  if (!allowedRoles.includes(payload.role)) {
    throw new AuthError(
      'AUTH_INSUFFICIENT_ROLE',
      `Role '${payload.role}' is not permitted. Allowed: ${allowedRoles.join(', ')}`,
    );
  }
}

/**
 * Extracts the bearer token string from an Authorization header.
 * Throws AuthError if the header is missing, malformed, or not a Bearer scheme.
 */
export function parseBearerToken(authorizationHeader: string): string {
  const spaceIndex = authorizationHeader.indexOf(' ');
  if (spaceIndex < 1) {
    throw new AuthError(
      'AUTH_TOKEN_MISSING',
      'Authorization header must be in the format: Bearer <token>',
    );
  }
  const scheme = authorizationHeader.substring(0, spaceIndex).toLowerCase();
  const token = authorizationHeader.substring(spaceIndex + 1).trim();
  if (scheme !== 'bearer' || !token) {
    throw new AuthError(
      'AUTH_TOKEN_INVALID',
      'Authorization header must be in the format: Bearer <token>',
    );
  }
  return token;
}

/**
 * Non-sensitive auth context safe to include in structured logs.
 * Contains only non-secret identity claims — never the raw token or credentials.
 */
export interface SafeAuthContext {
  sub: string;
  org: string;
  role: string;
  exp: number | undefined;
}

export function safeAuthContext(payload: JwtPayload): SafeAuthContext {
  return {
    sub: payload.sub,
    org: payload.org,
    role: payload.role,
    exp: payload.exp,
  };
}
