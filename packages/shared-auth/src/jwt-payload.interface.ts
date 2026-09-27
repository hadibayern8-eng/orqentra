/**
 * THE AUDIENCE VOCABULARY. Every value names a deployable Orqentra SERVICE, never a class of
 * caller — `aud` identifies intended recipients, and a class name here would duplicate what
 * `token_use` already says while leaving the vocabulary mixed.
 *
 * Must stay in sync with services/orqentra-iam/src/auth/jwt/jwt-payload.interface.ts.
 */
export const TokenAudience = {
  Api: 'orqentra-api',
  Iam: 'orqentra-iam',
  Ingest: 'orqentra-ingest',
} as const;

/**
 * The audiences a HUMAN access token carries. BOTH, because both are genuine resource servers for
 * the same session: orqentra-api serves the product and orqentra-iam serves the user's own
 * account-security surface (logout, MFA status/enroll/confirm/disable).
 *
 * This does not isolate the API from IAM for human tokens and is not meant to. The isolation it
 * delivers is HUMAN vs SERVICE.
 */
export const HUMAN_TOKEN_AUDIENCES = [TokenAudience.Api, TokenAudience.Iam] as const;

/** PRINCIPAL CLASS. Orthogonal to audience: which KIND of caller, not which service. */
export const TokenUse = {
  User: 'user',
  Service: 'service',
} as const;

/** The only scope any Orqentra service token carries today. */
export const SERVICE_TOKEN_SCOPE = 'events:publish';

/** Claims common to every token orqentra-iam mints. */
interface CommonJwtClaims {
  /** user UUID for a human token; the service principal id for a service token */
  sub: string;
  /** organization_id for tenant isolation on every downstream service */
  org: string;
  iat?: number;
  exp?: number;
  iss?: string;
  jti?: string;
}

/**
 * Shape of the RS256 JWT access token payload issued by orqentra-iam for a HUMAN session.
 *
 * sub       — user UUID (standard JWT subject)
 * org       — organization_id for tenant isolation on every downstream service
 * role      — the user's RBAC role at time of issuance
 * aud       — HUMAN_TOKEN_AUDIENCES. Each resource server validates that its OWN identity is
 *             present; a token addressed elsewhere fails AUTHENTICATION, not authorization.
 * token_use — the literal 'user'.
 *
 * No scope claim: human authority is `role` plus each resource server's policy handlers.
 *
 * Must stay in sync with services/orqentra-iam/src/auth/jwt/jwt-payload.interface.ts.
 * Do not add new claims here without a corresponding change in IAM.
 */
export interface HumanJwtPayload extends CommonJwtClaims {
  role: string;
  platform_role?: string;
  amr?: readonly string[];
  aud?: readonly string[];

  /**
   * REQUIRED. This interface describes a VALID human token, and every valid one carries it.
   *
   * A validator must still check it at runtime: decoded JWT data is untrusted regardless of what
   * the compile-time contract promises. Model untrusted input as `Partial<HumanJwtPayload>` (or an
   * equivalently narrow local type) and narrow to this shape only after the checks pass — never by
   * making the claim optional here.
   */
  token_use: typeof TokenUse.User;
}

/**
 * Shape of the RS256 JWT access token payload issued for a SERVICE PRINCIPAL.
 *
 * role, platform_role and amr are ABSENT and must stay absent: `role` so the token cannot satisfy
 * an organization policy even if a resource server's audience validation were misconfigured,
 * `platform_role` because platform authority is the opposite of least privilege, and `amr` because
 * it describes how a PERSON authenticated and emitting one for a machine would be a falsehood.
 *
 * A separate interface rather than a union arm: every validator rejects the wrong token_use during
 * authentication, so a consumer holding a payload already knows which kind it has.
 */
export interface ServiceJwtPayload extends CommonJwtClaims {
  aud: typeof TokenAudience.Ingest;
  token_use: typeof TokenUse.Service;
  scope: typeof SERVICE_TOKEN_SCOPE;
}

/** Backwards-compatible alias: existing consumers only ever receive validated human tokens. */
export type JwtPayload = HumanJwtPayload;
