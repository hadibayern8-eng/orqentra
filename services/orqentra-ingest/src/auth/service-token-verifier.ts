import { createPublicKey, KeyObject } from 'node:crypto';
import { JsonWebTokenError, verify } from 'jsonwebtoken';
import { hasDuplicateTopLevelMembers } from './duplicate-json-members';
import {
  CANONICAL_ORGANIZATION_ID,
  EVENTS_PUBLISH_SCOPE,
  FORBIDDEN_SERVICE_TOKEN_CLAIMS,
  INGEST_AUDIENCE,
  MAX_SERVICE_TOKEN_LENGTH,
  SERVICE_TOKEN_ALGORITHM,
  SERVICE_TOKEN_USE,
} from './service-token.contract';

/**
 * WHY a token was refused — a CLOSED internal classification, and nothing more.
 *
 * It is not an HTTP status, not an error code and not a client contract: the public failure semantics
 * belong to ServiceTokenGuard on POST /v1/events (S5a), which maps EVERY rejection class to the same
 * generic 401. It exists so the tests can tell the refusals apart. It never carries a claim value — a rejected token is
 * attacker-controlled text, and echoing any of it into a log, a response or a diagnostic would let
 * an unauthenticated caller write into them.
 */
export const ServiceTokenRejection = {
  /** Not a bounded compact JWS whose header and payload are JSON objects with unique member names. */
  Malformed: 'malformed',
  /** Signature invalid, unsigned (`alg: none`), or signed with any algorithm other than RS256. */
  Signature: 'signature',
  /** `exp`/`iat` absent or not numeric, or `nbf` present and not numeric. */
  Lifetime: 'lifetime',
  Expired: 'expired',
  NotYetValid: 'not_yet_valid',
  Issuer: 'issuer',
  Audience: 'audience',
  TokenUse: 'token_use',
  Scope: 'scope',
  /** A claim no service token may carry: role, platform_role or amr. */
  ForbiddenClaim: 'forbidden_claim',
  Organization: 'organization',
  Subject: 'subject',
  TokenId: 'token_id',
} as const;

export type ServiceTokenRejection =
  (typeof ServiceTokenRejection)[keyof typeof ServiceTokenRejection];

/** What a verified service token establishes. Every value is a checked primitive. */
export interface VerifiedServicePrincipal {
  /** Canonical lowercase PostgreSQL UUID text. The ONLY tenant authority the token carries. */
  readonly organizationId: string;
  /** The service principal id (IAM's client id). */
  readonly subject: string;
  /** `jti`. */
  readonly tokenId: string;
  readonly expiresAt: Date;
}

export type ServiceTokenVerification =
  | { readonly ok: true; readonly principal: VerifiedServicePrincipal }
  | { readonly ok: false; readonly rejection: ServiceTokenRejection };

export interface ServiceTokenVerifierOptions {
  /** IAM's RS256 PUBLIC key, PEM. Private key material is refused. */
  readonly publicKeyPem: string;
  /** IAM's issuer, compared exactly. */
  readonly issuer: string;
  /** Clock in epoch milliseconds. Injectable for tests only. */
  readonly now?: () => number;
}

/**
 * Configuration the verifier cannot safely run with. Thrown at CONSTRUCTION, so a later mount
 * refuses to boot rather than serving with a broken verifier. The message is fixed text and never
 * contains the key or the issuer it was given.
 */
export class ServiceTokenVerifierConfigError extends Error {
  private constructor(message: string) {
    super(message);
    this.name = 'ServiceTokenVerifierConfigError';
  }

  /** @internal */
  static because(reason: 'issuer' | 'private_key' | 'public_key' | 'key_type' | 'key_size') {
    const messages = {
      issuer: 'Service-token verifier requires a non-empty issuer.',
      private_key: 'Service-token verifier must be given a PUBLIC key; private key material was supplied.',
      public_key: 'Service-token verifier could not load the configured public key.',
      key_type: 'Service-token verifier requires an RSA public key.',
      key_size: 'Service-token verifier requires an RSA key of at least 2048 bits.',
    } as const;
    return new ServiceTokenVerifierConfigError(messages[reason]);
  }
}

const MIN_RSA_MODULUS_BITS = 2048;
const BASE64URL_SEGMENT = /^[A-Za-z0-9_-]*$/;

type UntrustedClaims = Readonly<Record<string, unknown>>;

/**
 * Verifies an orqentra-iam SERVICE token addressed to orqentra-ingest (Item 12, S3a).
 *
 * <h3>MOUNTED (S5a)</h3>
 * <p>
 * IngestAuthModule constructs exactly one instance from the validated JWT_PUBLIC_KEY and JWT_ISSUER,
 * and ServiceTokenGuard consults it on POST /v1/events only, fail-closed: the service does not start
 * without that configuration, and /health and /health/ready stay anonymous. The mounted state is pinned
 * by ingest-auth-mounted.spec.ts.
 * </p>
 *
 * <h3>What it establishes, and what it does not</h3>
 * <p>
 * A verified token proves that IAM authenticated its service principal and bound this token to ONE
 * organization. It says nothing about any CONNECTOR: IAM is not the connector authority and performs
 * no connector lookup. Whether a connector id exists, is enabled and belongs to that organization is
 * the tenant-scoped binding query (S3b), and whether the request body's organization matches the
 * token's is ConnectorBinder's equality check, run after this verifier on the mounted route. Neither
 * belongs here.
 * </p>
 *
 * <h3>It never throws and never logs</h3>
 * <p>
 * Every input — including non-strings and garbage — yields a {@link ServiceTokenVerification}.
 * jsonwebtoken's own error messages are never read: a failure is classified by the error's TYPE and
 * then dropped, so no library text, and no claim value, leaves this method.
 * </p>
 */
export class ServiceTokenVerifier {
  private readonly key: KeyObject;
  private readonly issuer: string;
  private readonly now: () => number;

  constructor(options: ServiceTokenVerifierOptions) {
    if (typeof options.issuer !== 'string' || options.issuer.length === 0) {
      throw ServiceTokenVerifierConfigError.because('issuer');
    }
    this.issuer = options.issuer;
    this.key = loadRsaPublicKey(options.publicKeyPem);
    this.now = options.now ?? Date.now;
  }

  verify(token: unknown): ServiceTokenVerification {
    // ── Shape, before any cryptography ──────────────────────────────────────────────────────────
    if (typeof token !== 'string' || token.length === 0 || token.length > MAX_SERVICE_TOKEN_LENGTH) {
      return reject(ServiceTokenRejection.Malformed);
    }
    const segments = token.split('.');
    if (segments.length !== 3 || !segments.every((s) => BASE64URL_SEGMENT.test(s))) {
      return reject(ServiceTokenRejection.Malformed);
    }
    if (!isUniqueMemberObject(segments[0]) || !isUniqueMemberObject(segments[1])) {
      return reject(ServiceTokenRejection.Malformed);
    }

    // ── Signature and algorithm ─────────────────────────────────────────────────────────────────
    // jsonwebtoken establishes ONLY the signature and the algorithm here. Time, issuer and audience
    // are checked below by this class, so each refusal is classified by our own code rather than
    // by parsing a library message. `algorithms` is the single authority for RS256: it refuses
    // alg=none, HS256 (the public-key-as-HMAC-secret confusion) and every other RSA variant.
    let claims: UntrustedClaims;
    try {
      const decoded = verify(token, this.key, {
        algorithms: [SERVICE_TOKEN_ALGORITHM],
        complete: true,
        ignoreExpiration: true,
        ignoreNotBefore: true,
      });
      if (typeof decoded.payload !== 'object' || decoded.payload === null) {
        return reject(ServiceTokenRejection.Malformed);
      }
      claims = decoded.payload as UntrustedClaims;
    } catch (error) {
      return reject(
        error instanceof JsonWebTokenError
          ? ServiceTokenRejection.Signature
          : ServiceTokenRejection.Malformed,
      );
    }

    // ── Lifetime: exp required, nbf honoured when present, zero clock tolerance ──────────────────
    // Zero tolerance is the project posture — orqentra-api validates with ClockSkew = TimeSpan.Zero.
    const nowSeconds = Math.floor(this.now() / 1000);
    const { exp, nbf, iat } = claims;
    if (!isFiniteNumber(exp) || !isFiniteNumber(iat)) {
      return reject(ServiceTokenRejection.Lifetime);
    }
    if (nbf !== undefined && !isFiniteNumber(nbf)) {
      return reject(ServiceTokenRejection.Lifetime);
    }
    if (nowSeconds >= exp) {
      return reject(ServiceTokenRejection.Expired);
    }
    if (nbf !== undefined && nowSeconds < nbf) {
      return reject(ServiceTokenRejection.NotYetValid);
    }

    // ── Issuer, audience, principal class, scope — each an exact, ordinal, single-string match ────
    if (claims.iss !== this.issuer) {
      return reject(ServiceTokenRejection.Issuer);
    }
    if (claims.aud !== INGEST_AUDIENCE) {
      return reject(ServiceTokenRejection.Audience);
    }
    if (claims.token_use !== SERVICE_TOKEN_USE) {
      return reject(ServiceTokenRejection.TokenUse);
    }
    if (claims.scope !== EVENTS_PUBLISH_SCOPE) {
      return reject(ServiceTokenRejection.Scope);
    }
    if (FORBIDDEN_SERVICE_TOKEN_CLAIMS.some((name) => Object.prototype.hasOwnProperty.call(claims, name))) {
      return reject(ServiceTokenRejection.ForbiddenClaim);
    }

    // ── Identity ────────────────────────────────────────────────────────────────────────────────
    const { org, sub, jti } = claims;
    if (typeof org !== 'string' || !CANONICAL_ORGANIZATION_ID.test(org)) {
      return reject(ServiceTokenRejection.Organization);
    }
    if (typeof sub !== 'string' || sub.length === 0) {
      return reject(ServiceTokenRejection.Subject);
    }
    if (typeof jti !== 'string' || jti.length === 0) {
      return reject(ServiceTokenRejection.TokenId);
    }

    return {
      ok: true,
      principal: Object.freeze({
        organizationId: org,
        subject: sub,
        tokenId: jti,
        expiresAt: new Date(exp * 1000),
      }),
    };
  }
}

function reject(rejection: ServiceTokenRejection): ServiceTokenVerification {
  return { ok: false, rejection };
}

function isFiniteNumber(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value);
}

/** A base64url segment that decodes to a JSON object declaring no member name twice. */
function isUniqueMemberObject(segment: string): boolean {
  let text: string;
  let parsed: unknown;
  try {
    text = Buffer.from(segment, 'base64url').toString('utf8');
    parsed = JSON.parse(text);
  } catch {
    return false;
  }
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) {
    return false;
  }
  return !hasDuplicateTopLevelMembers(text);
}

function loadRsaPublicKey(pem: unknown): KeyObject {
  if (typeof pem !== 'string' || pem.length === 0) {
    throw ServiceTokenVerifierConfigError.because('public_key');
  }
  // createPublicKey happily DERIVES a public key from a private PEM, so "it loaded as a public key"
  // does not prove only public material was supplied. Ingest must never hold IAM's signing key.
  if (pem.includes('PRIVATE KEY')) {
    throw ServiceTokenVerifierConfigError.because('private_key');
  }
  let key: KeyObject;
  try {
    key = createPublicKey(pem);
  } catch {
    throw ServiceTokenVerifierConfigError.because('public_key');
  }
  if (key.asymmetricKeyType !== 'rsa') {
    throw ServiceTokenVerifierConfigError.because('key_type');
  }
  if ((key.asymmetricKeyDetails?.modulusLength ?? 0) < MIN_RSA_MODULUS_BITS) {
    throw ServiceTokenVerifierConfigError.because('key_size');
  }
  return key;
}
