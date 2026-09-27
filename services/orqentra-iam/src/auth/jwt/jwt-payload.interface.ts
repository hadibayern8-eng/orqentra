import type { AuthMethod } from '../../mfa/mfa-assurance.js';

/**
 * THE AUDIENCE VOCABULARY. Every value is a SERVICE IDENTITY, never a class of caller.
 *
 * <p>
 * `aud` identifies the recipients a token is intended for, so a value here always names a
 * deployable Orqentra service. A "class" audience such as `orqentra-human` was rejected: it would
 * duplicate what {@link TokenUse} already says, and it would leave this vocabulary mixed — a class
 * name sitting beside a service name — which is a permanent reading hazard.
 * </p>
 */
export const TokenAudience = {
  /** The resource API. */
  Api: 'orqentra-api',
  /** IAM's own protected user routes — logout and the MFA self-service surface. */
  Iam: 'orqentra-iam',
  /** The ingest boundary. Only a service token is ever addressed to it. */
  Ingest: 'orqentra-ingest',
} as const;

/**
 * The audiences a HUMAN access token is addressed to.
 *
 * <p>
 * BOTH, because both are genuine resource servers for the same session: orqentra-api serves the
 * product, and orqentra-iam serves the user's own account-security surface (logout, MFA status,
 * enroll, confirm, disable), which needs the access token and cannot be redesigned off it without
 * weakening it.
 * </p>
 *
 * <p>
 * This deliberately does NOT isolate the API from IAM for human tokens. The isolation this claim
 * delivers is HUMAN vs SERVICE, which is the actual threat: without it, a token minted for
 * orqentra-ingest authenticates at orqentra-api, whose fallback authorization policy admits any
 * authenticated principal.
 * </p>
 */
export const HUMAN_TOKEN_AUDIENCES = [TokenAudience.Api, TokenAudience.Iam] as const;

/**
 * PRINCIPAL CLASS. Orthogonal to {@link TokenAudience}: audience says which service, this says
 * which kind of caller. Every resource server checks both.
 */
export const TokenUse = {
  User: 'user',
  Service: 'service',
} as const;

/** The only scope any Orqentra service token carries today. */
export const SERVICE_TOKEN_SCOPE = 'events:publish';

/** Claims shared by every token orqentra-iam mints. */
interface CommonJwtClaims {
  /** Subject. A user UUID for a human token; the service principal id for a service token. */
  sub: string;
  /** organization_id. Tenant scope, and the only source of tenant authority downstream. */
  org: string;
  iss?: string;
  jti?: string;
  iat?: number;
  exp?: number;
}

/**
 * Shape of the RS256 JWT access token payload issued by orqentra-iam for a HUMAN session.
 *
 * orqentra-iam is the ONLY issuer of these tokens. Downstream services (orqentra-api and the
 * pipeline services) validate and consume them; they never mint tokens and never re-query the
 * user table to re-derive claims.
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
 * aud           — {@link HUMAN_TOKEN_AUDIENCES}. Each resource server validates that its OWN
 *                 identity is present; a token addressed elsewhere fails AUTHENTICATION.
 * token_use     — the literal 'user'. A service token can never satisfy it.
 * jti           — unique token identifier, for correlation and future revocation work
 *
 * NO SCOPE CLAIM. Human authority is `role` plus the resource servers' policy handlers; a second
 * authorization vocabulary on human tokens would be a standing source of disagreement.
 *
 * Never place passwords, refresh tokens, MFA secrets, Vault references or any other secret
 * in these claims.
 *
 * Tokens are short-lived (15 min). Membership and role changes take effect on the next login
 * or refresh — there is no real-time revocation for an already-issued access token.
 */
export interface HumanJwtPayload extends CommonJwtClaims {
  role: string;
  platform_role?: string;

  /**
   * Authentication methods used, per RFC 8176. Omitted entirely for password-only sessions —
   * absent rather than a minimal value, so a downstream policy can never be satisfied by a
   * default. See mfa-assurance.ts for the mapping and why a recovery code is not `otp`.
   */
  amr?: readonly AuthMethod[];

  aud?: readonly string[];

  /**
   * REQUIRED, because this interface describes a VALID human token and every valid one carries it.
   *
   * It is deliberately not optional. An optional claim here would let a minting path omit it and
   * still typecheck, which is precisely the mistake the claim exists to prevent — and it would
   * make the type a description of "whatever arrived" rather than of what the platform promises.
   *
   * A VALIDATOR does not get to assume this: decoded JWT data is untrusted until it has been
   * checked at runtime, whatever the compile-time contract says. JwtStrategy therefore accepts a
   * deliberately untrusted shape and narrows to this one only after its checks pass.
   */
  token_use: typeof TokenUse.User;
}

/**
 * Shape of the RS256 JWT access token payload issued for a SERVICE PRINCIPAL.
 *
 * <p>
 * A separate interface rather than an arm of a union on {@link HumanJwtPayload}: IAM's JwtStrategy
 * rejects anything whose token_use is not 'user', so by the time a guard hands a payload to a
 * controller it IS a human token. A union would force narrowing at five call sites for a case the
 * validator has already made unreachable, and would buy no safety the literal token_use types
 * below do not already give.
 * </p>
 *
 * <p>
 * role, platform_role and amr are ABSENT and must stay absent. role so the token cannot satisfy an
 * organization policy even if a resource server's audience validation were later misconfigured;
 * platform_role because platform authority is the opposite of least privilege; amr because it
 * describes how a PERSON authenticated (RFC 8176) and emitting one for a machine would be a
 * falsehood.
 * </p>
 */
export interface ServiceJwtPayload extends CommonJwtClaims {
  aud: typeof TokenAudience.Ingest;
  token_use: typeof TokenUse.Service;
  scope: typeof SERVICE_TOKEN_SCOPE;
}

/**
 * Backwards-compatible alias.
 *
 * Every existing consumer — the guards, `@CurrentUser()`, the controllers — receives a payload
 * that has already passed JwtStrategy, which admits human tokens only. Keeping the old name
 * pointing at the human shape means those call sites stay correct without a narrowing rewrite.
 */
export type JwtPayload = HumanJwtPayload;
