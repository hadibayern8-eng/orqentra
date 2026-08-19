import type { DataSource } from 'typeorm';

/**
 * Creates the organization, users and memberships an integration suite needs, idempotently.
 *
 * <h3>Why suites must provision their own fixtures</h3>
 * <p>
 * The automated disposable database is not necessarily a copy of development. The proof harness
 * builds one from a FRESH migration chain, which carries only what the migrations seed — no
 * `admin@integration-test.local`, no development organization. Two suites assumed those rows
 * existed and failed with a foreign-key violation the moment they ran against a fresh database
 * rather than a dev copy.
 * </p>
 *
 * <p>
 * Provisioning here makes the suites portable across both, which matters now that manual smoke
 * databases and automated test databases are deliberately separate.
 * </p>
 *
 * <p>
 * Runs on the ADMIN connection: the restricted runtime role cannot create organizations, and a
 * fixture should be built with unrestricted eyes.
 * </p>
 */
export async function ensureFixtures(
  admin: DataSource,
  organizationId: string,
  userId: string,
): Promise<void> {
  await admin.query(
    `INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
     SELECT $1, 'Integration Test Org', 'integration-test-org', 'UTC', 'eu-west', p.id
       FROM tenant_plans p WHERE p.plan_code = 'starter'
     ON CONFLICT (id) DO NOTHING`,
    [organizationId],
  );

  // A placeholder verifier. Suites that drive real logins overwrite it with a known password;
  // this only has to satisfy NOT NULL so the row can exist.
  const accounts: Array<[string, string, string]> = [
    [userId, 'admin@integration-test.local', 'admin'],
    ['10000000-0000-0000-0000-000000000002', 'analyst@integration-test.local', 'analyst'],
    ['10000000-0000-0000-0000-000000000003', 'manager@integration-test.local', 'manager'],
  ];

  for (const [id, email, role] of accounts) {
    await admin.query(
      `INSERT INTO users (id, organization_id, email, password_hash, role, mfa_enabled)
       VALUES ($1, $2, $3, 'placeholder-overwritten-by-suite', $4, false)
       ON CONFLICT (id) DO NOTHING`,
      [id, organizationId, email, role],
    );
    await admin.query(
      `INSERT INTO organization_memberships (user_id, organization_id, role)
       VALUES ($1, $2, $3) ON CONFLICT DO NOTHING`,
      [id, organizationId, role],
    );
  }
}
