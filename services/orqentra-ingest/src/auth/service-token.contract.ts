/**
 * THE SERVICE-TOKEN CONTRACT orqentra-ingest verifies (Item 12, S3a).
 *
 * orqentra-iam is the ONLY issuer. These values are the ones IAM stamps onto a service token in
 * services/orqentra-iam/src/auth/service-principal/service-principal.service.ts, and they must stay
 * in sync with packages/shared-auth/src/jwt-payload.interface.ts and
 * services/orqentra-iam/src/auth/jwt/jwt-payload.interface.ts.
 *
 * WHY A LOCAL COPY rather than a dependency on @orqentra/shared-auth: no service in this repository
 * consumes that package today, its entry point is its built dist/, and the pipeline image builds only
 * the one service it packages. Taking the dependency would make this service's build depend on a
 * second package being built first — a build-graph change S3a has no business making. IAM keeps its
 * own copy for the same reason. service-token.contract.spec.ts pins every value below against BOTH
 * sources, so a drift fails a test rather than a production request.
 */

/** RS256 and nothing else. Never widen: a second algorithm reintroduces downgrade attacks. */
export const SERVICE_TOKEN_ALGORITHM = 'RS256';

/**
 * This service's own resource identity. A service token carries it as a SINGLE STRING, exactly as
 * IAM mints it. An audience ARRAY is refused even when it contains this value: IAM never mints one
 * for a service token, and membership matching is how a token addressed to several recipients
 * would be accepted here.
 */
export const INGEST_AUDIENCE = 'orqentra-ingest';

/** Principal class. A human token carries 'user' and can never satisfy this. */
export const SERVICE_TOKEN_USE = 'service';

/**
 * The one scope a service token carries — a single string, never a space-delimited list and never
 * an array. Exact match; there is no scope grammar to parse because there is exactly one scope.
 */
export const EVENTS_PUBLISH_SCOPE = 'events:publish';

/**
 * Claims a service token must NOT carry. `role` so the token can never satisfy an organization
 * policy, `platform_role` because platform authority is the opposite of least privilege, `amr`
 * because it describes how a PERSON authenticated. IAM's ServiceJwtPayload makes all three
 * unexpressible; a signed body carrying one is not a service token.
 */
export const FORBIDDEN_SERVICE_TOKEN_CLAIMS = ['role', 'platform_role', 'amr'] as const;

/**
 * The organization identifier at this internal boundary: PostgreSQL UUID text (8-4-4-4-12 hex, no
 * RFC version-nibble requirement, so the seeded 00000000-0000-0000-0000-000000000001 identifiers are
 * valid) in its CANONICAL LOWERCASE form — the form PostgreSQL itself renders.
 *
 * Deliberately case-SENSITIVE, with no trimming and no folding. The `org` claim is authority, not
 * input to be tidied: two spellings of one organization must not both authorize, so anything but the
 * canonical spelling is refused rather than normalized.
 */
export const CANONICAL_ORGANIZATION_ID =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/**
 * Upper bound on the compact token, checked before anything is decoded. An IAM service token is well
 * under 1 KiB; the bound exists so an unauthenticated caller cannot make this boundary base64-decode
 * and JSON-parse an arbitrarily large blob.
 */
export const MAX_SERVICE_TOKEN_LENGTH = 8192;
