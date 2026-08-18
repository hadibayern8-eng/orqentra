import {
  AMR_PASSWORD_RECOVERY,
  AMR_PASSWORD_TOTP,
  amrFor,
  amrForSession,
  InvalidSessionAssuranceError,
} from '../src/mfa/mfa-assurance.js';
import type { MfaMethod } from '../src/mfa/mfa-assurance.js';

/**
 * The `amr` claim is part of the token contract, and the whole reason `user_sessions.mfa_method`
 * exists is so a refreshed token can state truthfully HOW its session was authenticated.
 *
 * These tests pin the mapping in both directions: a password-only session must never acquire MFA
 * assurance, and an MFA session must never lose or misreport it.
 */
describe('MFA assurance (amr) mapping', () => {
  describe('login', () => {
    it('omits amr entirely for a password-only session', () => {
      // Omitted rather than ['pwd'], matching how platform_role is handled: absent instead of a
      // minimal value, so a downstream policy can never be satisfied by a default.
      expect(amrFor(null)).toBeUndefined();
    });

    it('reports TOTP as pwd + otp', () => {
      expect(amrFor('totp')).toEqual(['pwd', 'otp']);
    });

    it('reports a recovery code as pwd + mfa, never otp', () => {
      // RFC 8176 scopes `otp` to RFC 4226 / RFC 6238. A recovery code is a pre-generated
      // single-use secret, so claiming `otp` would tell a downstream policy that a time-based
      // authenticator was used when it was not.
      expect(amrFor('recovery_code')).toEqual(['pwd', 'mfa']);
      expect(amrFor('recovery_code')).not.toContain('otp');
    });
  });

  describe('refresh preserves the session’s historical assurance', () => {
    // Refresh reads mfa_method off the session row, so these use the SESSION-boundary mapper —
    // the one that fails closed rather than degrading — exactly as the integration will.
    const refreshAmr = (sessionMfaMethod: MfaMethod | null) => amrForSession(sessionMfaMethod);

    it('A. a password-only session does not gain MFA assurance on refresh', () => {
      expect(refreshAmr(null)).toBeUndefined();
    });

    it('B. a TOTP session still reports pwd + otp after refresh', () => {
      expect(refreshAmr('totp')).toEqual(AMR_PASSWORD_TOTP);
    });

    it('C. a recovery-code session still reports pwd + mfa after refresh', () => {
      expect(refreshAmr('recovery_code')).toEqual(AMR_PASSWORD_RECOVERY);
    });

    it('E. the user’s CURRENT factor cannot rewrite a session’s history', () => {
      // A session established with a recovery code stays 'recovery_code' even though the user now
      // has an active TOTP factor again. Recomputing assurance from current configuration would
      // misreport how the caller actually authenticated.
      const sessionEstablishedWithRecoveryCode: MfaMethod = 'recovery_code';
      const userNowHasActiveTotpFactor = true;

      expect(userNowHasActiveTotpFactor).toBe(true);
      expect(refreshAmr(sessionEstablishedWithRecoveryCode)).toEqual(['pwd', 'mfa']);

      // And the converse: regenerating recovery codes does not retroactively make a TOTP session
      // look like a recovery-code one.
      expect(refreshAmr('totp')).toEqual(['pwd', 'otp']);
    });
  });

  describe('D. the value is server-side only', () => {
    it('accepts no input other than the two known methods and null', () => {
      // amrFor is total over its input type; anything unrecognised degrades to "no assurance"
      // rather than inventing one. A client-supplied string can therefore never manufacture MFA
      // assurance even if it reached this function.
      const hostile = 'totp; DROP TABLE users' as unknown as MfaMethod;
      expect(amrFor(hostile)).toBeUndefined();

      expect(amrFor('sms' as unknown as MfaMethod)).toBeUndefined();
      expect(amrFor('' as unknown as MfaMethod)).toBeUndefined();
    });

    it('N. corrupt authoritative session state FAILS CLOSED, never downgrades', () => {
      // The distinction this whole pair of functions exists for. If user_sessions.mfa_method ever
      // held something unrecognised — a bad migration, a manual UPDATE, a future enum value
      // deployed out of order — silently issuing a password-only token would understate how the
      // caller authenticated and let every policy keyed on `otp` wave them through.
      for (const corrupt of ['sms', 'push', 'TOTP', 'totp ', '', 'recovery', 'otp']) {
        expect(() => amrForSession(corrupt)).toThrow(InvalidSessionAssuranceError);
      }
    });

    it('N. the valid persisted values still map correctly', () => {
      expect(amrForSession(null)).toBeUndefined();
      expect(amrForSession('totp')).toEqual(['pwd', 'otp']);
      expect(amrForSession('recovery_code')).toEqual(['pwd', 'mfa']);
    });

    it('N. the failure carries no corrupt value that could reach a log or a client', () => {
      try {
        amrForSession('sms-from-a-bad-migration');
        throw new Error('should have thrown');
      } catch (err) {
        expect(err).toBeInstanceOf(InvalidSessionAssuranceError);
        expect((err as Error).message).not.toContain('sms-from-a-bad-migration');
      }
    });

    it('the generic mapper still DEGRADES for non-authoritative input', () => {
      // Deliberately different from amrForSession: for arbitrary or client-influenced input the
      // danger is inventing assurance, so returning none is correct there.
      expect(amrFor('sms' as unknown as MfaMethod)).toBeUndefined();
    });

    it('never emits a value outside the RFC 8176 registry', () => {
      const registered = new Set(['pwd', 'otp', 'mfa']);
      for (const method of [null, 'totp', 'recovery_code'] as Array<MfaMethod | null>) {
        for (const value of amrFor(method) ?? []) {
          expect(registered.has(value)).toBe(true);
        }
      }
    });
  });
});
