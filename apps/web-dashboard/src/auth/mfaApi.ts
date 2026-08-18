/**
 * The MFA half of the orqentra-iam client.
 *
 * <p>
 * Deliberately part of the SAME module family as authApi rather than a second client: there is
 * one IAM base URL, one credential policy, and one error type. A parallel client would be a
 * second place for the cookie policy to drift.
 * </p>
 *
 * <h3>What never appears here</h3>
 * <p>
 * No value handled by this module is written to localStorage, sessionStorage, IndexedDB, a
 * cookie, a URL, or a log. The challenge token, the provisioning URI, the manual key, the
 * recovery codes and the submitted codes all live only in the calling component's state for the
 * duration of the flow. See the note on `mfaMethod` below for the one thing the client is not
 * allowed to decide at all.
 * </p>
 */

import { AuthError, iamUrl, type AccessTokenResponse } from './authApi';

/**
 * The account's CURRENT MFA configuration.
 *
 * The ONLY authority the UI may use for "is MFA on for this account". Not the token's `amr`
 * claim and not the session's `mfa_method` — both describe how the CURRENT SESSION authenticated,
 * which is a different question and diverges exactly when it matters: a user who disables MFA
 * keeps a live session whose recorded assurance still says `totp`.
 */
export interface MfaStatus {
  enabled: boolean;
  /** Present only when enabled. Absent — not null — when MFA is off. */
  factorType?: 'totp';
}

/**
 * Provisioning material, returned exactly ONCE by the server.
 *
 * There is no endpoint that re-reads any of this. A user who loses it restarts enrollment, which
 * supersedes the pending factor and generates a fresh seed. Treat every field as write-once,
 * display-once, and never persist.
 */
export interface MfaEnrollment {
  enrollmentId: string;
  /** Contains the seed. Render it to a QR code LOCALLY; never send it anywhere. */
  otpauthUri: string;
  /** The same seed in Base32, for manual entry. */
  manualKey: string;
  expiresAt: string;
}

/** Recovery codes, shown once and never retrievable again. */
export interface MfaRecoveryCodes {
  recoveryCodes: string[];
}

/**
 * A password submission that has not completed authentication.
 *
 * Note the absence of any token field. The server does not send `accessToken: null` — the
 * property is genuinely not there — so a client must discriminate on `mfaRequired` and NOT on
 * the truthiness of a token.
 */
export interface MfaChallengeRequired {
  mfaRequired: true;
  challengeToken: string;
  expiresIn: number;
}

export type LoginOutcome = AccessTokenResponse | MfaChallengeRequired;

/** Narrows a login response. The literal `true` makes this a compile-time discriminator too. */
export function isMfaRequired(outcome: LoginOutcome): outcome is MfaChallengeRequired {
  return (outcome as MfaChallengeRequired).mfaRequired === true;
}

/**
 * Distinguishes a dependency outage from a rejected credential.
 *
 * The distinction matters to the user and only to the user: telling someone their code was wrong
 * when Vault or Redis was unavailable sends them to re-check a correct authenticator, and — worse
 * — invites them to burn a recovery code fixing a problem that is not theirs. The server already
 * separates these (503 vs 401); the client must not flatten them back together.
 */
export class MfaUnavailableError extends Error {
  constructor() {
    super('Verification is temporarily unavailable');
    this.name = 'MfaUnavailableError';
  }
}

/**
 * One failure type for every REJECTED credential.
 *
 * Wrong code, replayed code, expired challenge, already-consumed challenge — the server returns
 * an identical 401 for all of them by design, and there is deliberately nothing more specific to
 * surface. `challengeDead` is inferred from the endpoint, not from any server detail, purely so
 * the UI knows whether to keep the code field or send the user back to the password step.
 */
export class MfaVerificationError extends Error {
  constructor(readonly kind: 'rejected' | 'throttled' | 'challengeDead') {
    super('Verification failed');
    this.name = 'MfaVerificationError';
  }
}

/** Maps a non-OK response to the right error type. Never reads the body for a reason. */
function verificationFailure(status: number): Error {
  // 503 is an operational fault: Vault sealed, Redis down, PostgreSQL unreachable. It is NOT a
  // statement about the submitted code.
  if (status === 503) return new MfaUnavailableError();
  // 429 means the attempt budget is spent. The user must start again; the counters themselves
  // are not the user's business.
  if (status === 429) return new MfaVerificationError('throttled');
  return new MfaVerificationError('rejected');
}

async function postJson<T>(path: string, body: unknown, accessToken?: string | null): Promise<T> {
  const res = await fetch(iamUrl(path), {
    method: 'POST',
    // Included so the refresh cookie is SET on the response for a completing login, and sent for
    // the authenticated calls. The value itself is never visible to this code.
    credentials: 'include',
    headers: {
      'Content-Type': 'application/json',
      ...(accessToken ? { Authorization: `Bearer ${accessToken}` } : {}),
    },
    body: JSON.stringify(body),
  });

  if (!res.ok) throw verificationFailure(res.status);
  if (res.status === 204) return undefined as T;
  return (await res.json()) as T;
}

/** Current MFA configuration for the signed-in user. */
export async function getMfaStatus(accessToken: string | null): Promise<MfaStatus> {
  const res = await fetch(iamUrl('/mfa/status'), {
    credentials: 'include',
    headers: accessToken ? { Authorization: `Bearer ${accessToken}` } : undefined,
  });

  if (!res.ok) throw new AuthError('Could not load security settings', res.status);
  return (await res.json()) as MfaStatus;
}

/**
 * Begins enrollment. Requires the account password on top of a valid access token.
 *
 * The token proves who the caller is; it does not prove the person at the keyboard is them, and
 * adding a second factor changes the account's security posture.
 */
export async function beginMfaEnrollment(
  accessToken: string | null,
  currentPassword: string,
): Promise<MfaEnrollment> {
  return postJson<MfaEnrollment>('/mfa/enroll', { currentPassword }, accessToken);
}

/** Confirms the pending enrollment and returns the recovery codes — once. */
export async function confirmMfaEnrollment(
  accessToken: string | null,
  enrollmentId: string,
  code: string,
): Promise<MfaRecoveryCodes> {
  return postJson<MfaRecoveryCodes>('/mfa/enroll/confirm', { enrollmentId, code }, accessToken);
}

/**
 * Completes a login by presenting the second factor.
 *
 * <p>
 * Sends the challenge and the code, and NOTHING ELSE. In particular it does not send an
 * `mfaMethod`, a factor type, or an `amr`: which factor verified is the server's determination,
 * made from what actually matched. Letting the client assert it would let a caller steer
 * verification toward whichever factor it preferred to attack.
 * </p>
 */
export async function verifyMfaChallenge(
  challengeToken: string,
  code: string,
): Promise<AccessTokenResponse> {
  return postJson<AccessTokenResponse>('/mfa/verify', { challengeToken, code });
}

/** Disables MFA. Requires the password AND a working second factor. */
export async function disableMfa(
  accessToken: string | null,
  currentPassword: string,
  code: string,
): Promise<void> {
  await postJson<void>('/mfa/disable', { currentPassword, code }, accessToken);
}
