import type { DataSource } from 'typeorm';

/**
 * Refuses to let a mutation-capable integration suite run against an operator's MANUAL smoke
 * database.
 *
 * <h3>Why this exists</h3>
 * <p>
 * A manual browser-smoke cycle was invalidated when these suites ran against the database the
 * operator was testing by hand. The suites reset MFA state and overwrite fixture passwords in
 * `beforeEach` — entirely correct against a disposable database of their own, and destructive to a
 * hand-driven session. The operator then met a login failure with no obvious cause, and the
 * environment had to be rebuilt.
 * </p>
 *
 * <p>
 * Separation had been by naming convention and care alone. This makes it structural: the suite
 * asks PostgreSQL which database it is actually attached to, rather than trusting the connection
 * string it was handed.
 * </p>
 *
 * <h3>Hard failure, never a skip</h3>
 * <p>
 * A skipped suite reports green and tells the operator nothing. Pointing an automated suite at a
 * manual smoke database is a configuration mistake that should stop the run loudly.
 * </p>
 */

/** Naming convention for databases reserved to manual, operator-driven browser proof. */
export const MANUAL_SMOKE_PATTERN = /manual_smoke/i;

/**
 * Whether a database name is reserved for manual smoke testing.
 *
 * Deliberately a pure function so the rule can be tested without a database, and deliberately a
 * SUBSTRING match: the guard should catch any future `*_manual_smoke_*` naming rather than one
 * exact prefix. Ordinary disposable databases such as `orqentra_mfa_smoke_...` are unaffected, as
 * are dedicated test databases like `orqentra_rls_test`.
 */
export function isManualSmokeDatabase(name: string): boolean {
  return MANUAL_SMOKE_PATTERN.test(name);
}

/**
 * Throws if the connection is attached to a manual smoke database.
 *
 * The message carries the database NAME only — never the connection string, never credentials.
 */
export async function assertNotManualSmokeDatabase(dataSource: DataSource): Promise<void> {
  const [row] = (await dataSource.query('SELECT current_database() AS name')) as Array<{
    name: string;
  }>;
  const name = row?.name ?? '(unknown)';

  if (isManualSmokeDatabase(name)) {
    throw new Error(
      `REFUSING TO RUN: "${name}" is a MANUAL smoke database reserved for operator browser ` +
        'testing. These suites reset MFA state and overwrite fixture passwords, which would ' +
        'invalidate a hand-driven session. Point ORQENTRA_IAM_TEST_DB_CONNSTRING at a disposable ' +
        'automated database instead.',
    );
  }
}
