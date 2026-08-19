import { isManualSmokeDatabase, assertNotManualSmokeDatabase } from './support/manual-smoke-guard.js';
import type { DataSource } from 'typeorm';

/**
 * Regression cover for the isolation guard.
 *
 * A manual browser-smoke cycle was invalidated when these suites ran against the database the
 * operator was testing by hand, resetting MFA state and overwriting fixture passwords. The guard
 * turns a naming convention into a structural refusal; these tests keep it honest.
 */
describe('manual smoke database guard', () => {
  describe('isManualSmokeDatabase', () => {
    it.each([
      'orqentra_mfa_manual_smoke_20260818_2315',
      'orqentra_manual_smoke',
      'something_MANUAL_SMOKE_1',
    ])('refuses %s', (name) => expect(isManualSmokeDatabase(name)).toBe(true));

    it.each([
      // Ordinary disposable automated databases must remain usable.
      'orqentra_mfa_smoke_20260818_2029',
      'orqentra_iam_proof',
      // Dedicated test databases must remain usable.
      'orqentra_rls_test',
      'orqentra_iam_harness_fresh',
      // And the guard must not accidentally block development itself; a different check
      // protects that, and blocking here would be for the wrong reason.
      'orqentra',
    ])('permits %s', (name) => expect(isManualSmokeDatabase(name)).toBe(false));
  });

  describe('assertNotManualSmokeDatabase', () => {
    const fakeSource = (name: string): DataSource =>
      ({ query: async () => [{ name }] }) as unknown as DataSource;

    it('throws HARD on a manual smoke database rather than skipping', async () => {
      // A skip would report green and tell the operator nothing; pointing an automated suite at a
      // manual database is a configuration mistake that must stop the run.
      await expect(
        assertNotManualSmokeDatabase(fakeSource('orqentra_mfa_manual_smoke_20260818_2315')),
      ).rejects.toThrow(/REFUSING TO RUN/);
    });

    it('names the database in the message, and nothing else', async () => {
      const err = await assertNotManualSmokeDatabase(
        fakeSource('orqentra_mfa_manual_smoke_20260818_2315'),
      ).catch((e: Error) => e);

      const message = (err as Error).message;
      expect(message).toContain('orqentra_mfa_manual_smoke_20260818_2315');

      // Credential VALUES and connection strings, not the WORD "password": the message explains
      // that the suites overwrite fixture passwords, which is the reason the guard exists and is
      // exactly what the operator needs to read. A blunt /password/i check failed on that prose
      // and would have pushed the explanation out of the message for no security gain.
      expect(message).not.toMatch(/postgres(ql)?:\/\//);
      expect(message).not.toMatch(/@localhost/);
      expect(message).not.toMatch(/:\d{4,5}\//);
      expect(message).not.toMatch(/PGPASSWORD|ORQENTRA_PG_/);
    });

    it('passes silently for an automated disposable database', async () => {
      await expect(
        assertNotManualSmokeDatabase(fakeSource('orqentra_mfa_smoke_20260818_2029')),
      ).resolves.toBeUndefined();
    });
  });
});
