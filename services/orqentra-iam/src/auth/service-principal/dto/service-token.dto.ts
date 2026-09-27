import { IsNotEmpty, IsString, MaxLength, MinLength } from 'class-validator';
import { IsPostgresUuid } from '../../../common/validators/is-postgres-uuid.validator.js';

/** Bounds the credential before any Argon2 work runs. Not a password policy. */
export const CLIENT_SECRET_MIN_LENGTH = 32;
export const CLIENT_SECRET_MAX_LENGTH = 512;
export const CLIENT_ID_MAX_LENGTH = 256;

/**
 * The complete request for POST /v1/auth/service-token. THREE FIELDS, AND NO OTHERS.
 *
 * <h3>Why there is no audience and no scope field</h3>
 * <p>
 * The caller must not be able to say what the token is FOR. IAM derives the audience
 * (orqentra-ingest) and the scope (events:publish) from code constants, so a request cannot even
 * express a different target. This is the same doctrine the Business Central endpoint policy
 * states for vendor origins: pinning makes an attacker-chosen destination UNEXPRESSIBLE rather
 * than merely validated.
 * </p>
 *
 * <p>
 * IAM's global ValidationPipe runs with `whitelist: true, forbidNonWhitelisted: true`, so a body
 * carrying `audience`, `scope`, `role` or `connectorId` is REJECTED WITH 400 rather than having
 * the extra property silently stripped. That rejection is the enforcement; this class is the
 * declaration of what is allowed.
 * </p>
 *
 * <h3>Field naming</h3>
 * <p>
 * camelCase, like every other IAM DTO (companyName, organizationId, currentPassword,
 * challengeToken). With forbidNonWhitelisted a snake_case body is a 400, so the wire spelling is
 * not cosmetic. JWT CLAIMS remain snake_case (token_use, platform_role) because those follow JWT
 * convention and are a different namespace entirely.
 * </p>
 */
export class ServiceTokenRequestDto {
  /** Non-secret identifier of the calling service principal. */
  @IsString()
  @IsNotEmpty()
  @MaxLength(CLIENT_ID_MAX_LENGTH)
  clientId!: string;

  /**
   * The shared secret. Never logged, never echoed, never stored in plaintext anywhere.
   *
   * The length bounds are applied to every request identically, before any credential lookup, so
   * they cannot distinguish a known client id from an unknown one. The maximum caps the input to
   * an intentionally expensive hash function.
   */
  @IsString()
  @IsNotEmpty()
  @MinLength(CLIENT_SECRET_MIN_LENGTH)
  @MaxLength(CLIENT_SECRET_MAX_LENGTH)
  clientSecret!: string;

  /**
   * The organization the minted token will be scoped to.
   *
   * IsPostgresUuid, NOT IsUUID: `@IsUUID()` requires an RFC 4122 version nibble and therefore
   * rejects Orqentra's seeded development organization identifiers such as
   * 00000000-0000-0000-0000-000000000001, which are real, stored, PostgreSQL-valid values.
   *
   * FORMAT ONLY. Passing this establishes no authority whatsoever — the platform-wide grant is
   * what permits minting for an organization, and the connector-to-organization binding at the
   * ingest boundary is what proves the token is being used for the right one.
   */
  @IsPostgresUuid()
  organizationId!: string;
}

/** Mirrors AccessTokenResponse: an access token and its lifetime. No refresh credential exists. */
export interface ServiceTokenResponse {
  accessToken: string;
  expiresIn: number;
}
