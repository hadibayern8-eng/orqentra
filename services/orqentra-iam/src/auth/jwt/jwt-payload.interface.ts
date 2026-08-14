/**
 * Shape of the RS256 JWT access token payload issued by orqentra-iam.
 *
 * orqentra-iam is the ONLY issuer of these tokens. Downstream services
 * (orqentra-api and the pipeline services) validate and consume them; they
 * never mint tokens and never re-query the user table to re-derive claims.
 *
 * sub           — user UUID (standard JWT subject)
 * org           — organization_id for tenant isolation on every downstream service
 * role          — the user's RBAC role WITHIN that organization at time of issuance
 * platform_role — OPTIONAL platform-wide operator role ('super_admin'). Present only
 *                 for platform operators; absent for every ordinary user. It is NOT
 *                 an organization role and must never be used for tenant scoping.
 *
 * Tokens are short-lived (15 min). Role changes take effect on next login or
 * token refresh — no real-time revocation for access tokens. The same applies to
 * platform_role: granting or revoking it takes effect on the next token issuance.
 */
export interface JwtPayload {
  sub: string;
  org: string;
  role: string;
  platform_role?: string;
  iat?: number;
  exp?: number;
}
