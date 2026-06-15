/**
 * Shape of the RS256 JWT access token payload issued by orqentra-iam.
 *
 * sub  — user UUID (standard JWT subject)
 * org  — organization_id for tenant isolation on every downstream service
 * role — the user's RBAC role at time of issuance
 *
 * Tokens are short-lived (15 min). Role changes take effect on next login or
 * token refresh — no real-time revocation for access tokens.
 */
export interface JwtPayload {
  sub: string;
  org: string;
  role: string;
  iat?: number;
  exp?: number;
}
