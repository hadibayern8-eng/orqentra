import type { AuthMethod } from '../../mfa/mfa-assurance.js';
/**
 * Shape of the RS256 JWT access token payload issued by orqentra-iam.
 *
 * orqentra-iam is the ONLY issuer of these tokens. Downstream services
 * (orqentra-api and the pipeline services) validate and consume them; they
 * never mint tokens and never re-query the user table to re-derive claims.
 *
 * sub           — user UUID (standard JWT subject)
 * org           — organization_id, sourced from the user's VERIFIED organization_memberships
 *                 row, never from the transitional users.organization_id column
 * role          — organization role, sourced from that same verified membership, never from
 *                 the transitional users.role column
 * platform_role — OPTIONAL platform-wide operator role ('super_admin'), sourced ONLY from
 *                 users.platform_role. Present only for platform operators; absent for every
 *                 ordinary user. It is NOT an organization role and must never be used for
 *                 tenant scoping. An organization-level super_admin does NOT receive it.
 * iss           — token issuer, must match the value the resource API validates
 * jti           — unique token identifier, for correlation and future revocation work
 *
 * No audience claim is emitted: Orqentra has not defined an approved audience value, so the
 * API leaves audience validation disabled rather than validating an invented one.
 *
 * Never place passwords, refresh tokens, MFA secrets, Vault references or any other secret
 * in these claims.
 *
 * Tokens are short-lived (15 min). Membership and role changes take effect on the next login
 * or refresh — there is no real-time revocation for an already-issued access token.
 */
export interface JwtPayload {
  sub: string;
  org: string;
  role: string;
  platform_role?: string;

  /**
   * Authentication methods used, per RFC 8176. Omitted entirely for password-only sessions —
   * absent rather than a minimal value, so a downstream policy can never be satisfied by a
   * default. See mfa-assurance.ts for the mapping and why a recovery code is not `otp`.
   */
  amr?: readonly AuthMethod[];
  iss?: string;
  jti?: string;
  iat?: number;
  exp?: number;
}
