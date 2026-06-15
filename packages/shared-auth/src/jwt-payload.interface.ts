/**
 * Shape of the RS256 JWT access token payload issued by orqentra-iam.
 *
 * sub  — user UUID (standard JWT subject)
 * org  — organization_id for tenant isolation on every downstream service
 * role — the user's RBAC role at time of issuance
 *
 * Must stay in sync with services/orqentra-iam/src/auth/jwt/jwt-payload.interface.ts.
 * Do not add new claims here without a corresponding change in IAM.
 */
export interface JwtPayload {
  sub: string;
  org: string;
  role: string;
  iat?: number;
  exp?: number;
}
