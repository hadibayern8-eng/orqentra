/**
 * How authentication methods are reported in the JWT `amr` claim.
 *
 * <p>
 * Centralised deliberately. `amr` is part of the token contract that downstream policy will
 * eventually consume, so the mapping lives in exactly one place and a future standards or policy
 * decision is a single edit rather than a search.
 * </p>
 *
 * <p>
 * Values come from RFC 8176 / the IANA AMR registry and NOTHING is invented:
 * </p>
 *
 * <ul>
 *   <li>{@code pwd} — password-based authentication.</li>
 *   <li>{@code otp} — one-time password, explicitly covering RFC 4226 / RFC 6238.</li>
 *   <li>{@code mfa} — multiple-factor authentication.</li>
 * </ul>
 *
 * <p>
 * The registry has no value meaning "recovery code" or "backup code". A recovery code is a
 * pre-generated single-use secret, NOT an HOTP/TOTP value, so reporting {@code otp} for one would
 * be untrue — it would tell a downstream policy that a time-based authenticator was used when it
 * was not. {@code ["pwd","mfa"]} is the honest standards-only statement: two factors were
 * presented, and the second was not an OTP.
 * </p>
 */
export type AuthMethod = 'pwd' | 'otp' | 'mfa';

/** How the second factor was satisfied, or that it was not required. */
export type MfaMethod = 'totp' | 'recovery_code';

/** Password only — no MFA factor is active for this account. */
export const AMR_PASSWORD_ONLY: readonly AuthMethod[] = ['pwd'];

/** Password plus a time-based one-time password. */
export const AMR_PASSWORD_TOTP: readonly AuthMethod[] = ['pwd', 'otp'];

/** Password plus a recovery code. See the note above on why this is not `otp`. */
export const AMR_PASSWORD_RECOVERY: readonly AuthMethod[] = ['pwd', 'mfa'];

/**
 * The `amr` value for a completed authentication.
 *
 * Returns undefined for password-only so the claim is OMITTED rather than emitted as a
 * single-element array. That matches how `platform_role` is handled: absent rather than a falsy
 * or minimal value, so a downstream policy can never be satisfied by a default.
 */
export function amrFor(method: MfaMethod | null): readonly AuthMethod[] | undefined {
  switch (method) {
    case 'totp':
      return AMR_PASSWORD_TOTP;
    case 'recovery_code':
      return AMR_PASSWORD_RECOVERY;
    default:
      return undefined;
  }
}

/**
 * Raised when authoritative session state carries an assurance value this service does not
 * recognise. Never surfaced to a client — the caller maps it to a generic failure.
 */
export class InvalidSessionAssuranceError extends Error {
  constructor() {
    // Deliberately carries no value: the corrupt content must not reach a log line that might be
    // shipped somewhere less trusted.
    super('Session carries an unrecognised mfa_method');
    this.name = 'InvalidSessionAssuranceError';
  }
}

/**
 * The `amr` for a session, read from authoritative server-side state.
 *
 * <p>
 * Use this — NOT {@link amrFor} — anywhere the value comes from {@code user_sessions.mfa_method}.
 * The two differ on exactly one case, and it is the case that matters.
 * </p>
 *
 * <p>
 * {@link amrFor} is a total function that degrades unknown input to "no assurance". That is right
 * for arbitrary or client-influenced input, where inventing assurance would be the danger. It is
 * WRONG for authoritative session state, because there the same behaviour silently downgrades a
 * corrupted high-assurance session into a valid password-only token: a database fault, a bad
 * migration, or a manual UPDATE would quietly hand out tokens that understate how the caller
 * authenticated, and every downstream policy keyed on `otp` would start passing them through as
 * ordinary password sessions.
 * </p>
 *
 * <p>
 * So an unrecognised persisted value is treated as an internal invariant violation and fails
 * closed — no token is issued at all. The CHECK constraint on the column should make this
 * unreachable; this exists because "should be unreachable" is not a security control.
 * </p>
 */
export function amrForSession(mfaMethod: string | null): readonly AuthMethod[] | undefined {
  if (mfaMethod === null) return undefined;
  if (mfaMethod === 'totp') return AMR_PASSWORD_TOTP;
  if (mfaMethod === 'recovery_code') return AMR_PASSWORD_RECOVERY;
  throw new InvalidSessionAssuranceError();
}
