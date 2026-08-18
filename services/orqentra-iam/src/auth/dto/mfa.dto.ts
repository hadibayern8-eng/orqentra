import { IsNotEmpty, IsString, Matches, MaxLength } from 'class-validator';
import { IsPostgresUuid } from '../../common/validators/is-postgres-uuid.validator.js';

/**
 * Request bodies for the MFA surface.
 *
 * <h3>What a client is NOT allowed to say</h3>
 * <p>
 * None of these carry a user id, an organization id, a factor id belonging to someone else, an
 * {@code mfaMethod}, an {@code amr}, or a factor status. Every one of those is decided by the
 * server from the verified JWT or from the server-side challenge. A DTO field is an instruction
 * from an untrusted party, and the set of instructions the client may give is exactly: "here is a
 * password", "here is a code", "here is the challenge I was issued".
 * </p>
 *
 * <p>
 * Which METHOD was used is likewise not a client input. It is inferred from the shape of the
 * submitted credential and, more importantly, confirmed by what actually verified — see
 * MfaService.verifyFactor. Letting the client declare the method would let it steer verification
 * towards whichever factor it preferred to attack.
 * </p>
 */

/**
 * A TOTP code: exactly six digits, nothing else.
 *
 * Anchored, and applied before the value reaches any comparison. Surrounding whitespace is not
 * accepted here because the client controls its own input formatting on this endpoint; the login
 * endpoint, which must also accept recovery codes, is deliberately more permissive and normalises
 * server-side instead.
 */
const TOTP_CODE = /^\d{6}$/;

/**
 * A second-factor credential submitted at login: either a six-digit TOTP or a recovery code.
 *
 * Recovery codes are 16 Crockford base32 characters and are shown to the user grouped as
 * XXXX-XXXX-XXXX-XXXX, so grouping characters are accepted and stripped server-side by
 * RecoveryCodeService.normalize. The bound exists to reject obvious junk cheaply, not to
 * authenticate: the length window covers both credential shapes and nothing longer.
 */
const SECOND_FACTOR_CREDENTIAL = /^[0-9A-Za-z][0-9A-Za-z \-]{4,38}$/;

/**
 * The opaque login challenge: 32 CSPRNG bytes as base64url, which is exactly 43 characters.
 *
 * Pinned to the exact length and alphabet the issuer produces. This is input validation, not a
 * security control — the value is a lookup key into Redis and a wrong one simply finds nothing.
 */
const CHALLENGE_TOKEN = /^[A-Za-z0-9_-]{43}$/;

/** Starts enrollment. The access token alone is not enough — see MfaAuthService. */
export class MfaEnrollDto {
  @IsString()
  @IsNotEmpty()
  @MaxLength(256)
  currentPassword!: string;
}

/** Confirms the pending enrollment identified by enrollmentId. */
export class MfaEnrollConfirmDto {
  @IsPostgresUuid()
  enrollmentId!: string;

  @IsString()
  @Matches(TOTP_CODE, { message: 'code must be six digits' })
  code!: string;
}

/** Second leg of login. Unauthenticated: the challenge is what carries the identity. */
export class MfaVerifyDto {
  @IsString()
  @Matches(CHALLENGE_TOKEN, { message: 'challengeToken is malformed' })
  challengeToken!: string;

  @IsString()
  @Matches(SECOND_FACTOR_CREDENTIAL, { message: 'code is malformed' })
  code!: string;
}

/** Self-service disable: password AND a second factor, never one alone. */
export class MfaDisableDto {
  @IsString()
  @IsNotEmpty()
  @MaxLength(256)
  currentPassword!: string;

  @IsString()
  @Matches(SECOND_FACTOR_CREDENTIAL, { message: 'code is malformed' })
  code!: string;
}
