import type { GraphFailureCode } from '../graph-errors';
import {
  GRAPH_DEFAULT_RESULT_LIMIT,
  GRAPH_DEFAULT_TIMEOUT_MS,
  GRAPH_MAX_HOPS,
  GRAPH_MAX_RESULT_LIMIT,
  GRAPH_MAX_TIMEOUT_MS,
  GRAPH_MIN_TIMEOUT_MS,
} from '../graph-bounds';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { classifyAgeFailure } from './age-failure';
import type { AgePool, AgePoolClient } from './age-session';

/**
 * BUILD ORDER STEP 12, S12-G2 — GRAPH HEALTH / READINESS FOUNDATION. NOT MOUNTED (no endpoint exists yet).
 *
 * HEALTH    — the engine answers (one `SELECT 1`).
 * READINESS — it is SAFE for this identity to do its graph job: AGE 1.6.0 present and loadable, the orq_graph wrapper
 *             schema at the expected version, the session is exactly the expected runtime role, every
 *             orq_graph.runtime_posture() check is true AND the set of checks is exactly the expected one (a weakened
 *             verifier that drops a check is itself a failure), each requested namespace is present / labelled /
 *             isolated / granted, the frozen query bounds are intact, and no backend of this role has been running a
 *             statement longer than the threshold (a runaway would mean the server-side bound failed).
 *
 * Read-only by construction: one READ ONLY transaction that is rolled back; it never writes graph data, never reads
 * query text (only counts of backends), and never terminates anything (the runtime roles hold no signalling right).
 * Fail closed: an error in any check marks that check failed with its classified code — never "healthy and empty".
 */
export const GRAPH_RUNTIME_ROLES = ['orqentra_graph_writer', 'orqentra_graph_reader'] as const;
export type GraphRuntimeRole = (typeof GRAPH_RUNTIME_ROLES)[number];

export const EXPECTED_AGE_VERSION = '1.6.0';
export const EXPECTED_RUNTIME_VERSION = 'orq_graph/s12g2.1';
export const DEFAULT_LONG_RUNNING_THRESHOLD_MS = 10_000;

/** Exactly the checks orq_graph.runtime_posture() must return (infra/docker/postgres/graph/orqentra_graph_runtime.sql). */
export const RUNTIME_POSTURE_CHECKS: readonly string[] = Object.freeze([
  'role_exists',
  'role_posture',
  'no_memberships',
  'owns_nothing',
  'connect',
  'wrapper_schema_usage_only',
  'no_age_catalog_usage',
  'no_age_entrypoint_execute',
  'no_graph_schema_access',
  'no_relation_privileges',
  'no_public_schema_create',
  'execute_allowlist_exact',
  'executors_posture',
  'executors_own_no_relation',
  'wrappers_definer_owned',
  'wrappers_search_path_pinned',
  'no_public_execute',
  'executors_no_destructive_privilege',
  'executors_age_access',
  'runtime_version',
]);

export interface GraphReadinessCheck {
  readonly name: string;
  readonly ok: boolean;
  readonly failure?: GraphFailureCode;
}

export interface GraphReadinessReport {
  readonly ready: boolean;
  readonly checks: readonly GraphReadinessCheck[];
}

export interface GraphHealthReport {
  readonly healthy: boolean;
  readonly failure?: GraphFailureCode;
}

export class AgeGraphHealth {
  private readonly thresholdMs: number;

  constructor(
    private readonly pool: AgePool,
    private readonly role: GraphRuntimeRole,
    options: { readonly longRunningThresholdMs?: number } = {},
  ) {
    if (!(GRAPH_RUNTIME_ROLES as readonly string[]).includes(role)) throw new Error('unknown graph runtime role');
    const t = options.longRunningThresholdMs ?? DEFAULT_LONG_RUNNING_THRESHOLD_MS;
    if (!Number.isInteger(t) || t < 100 || t > 600_000) throw new Error('invalid long-running threshold');
    this.thresholdMs = t;
  }

  async health(): Promise<GraphHealthReport> {
    let client: AgePoolClient | undefined;
    try {
      client = await this.pool.connect();
      const r = await client.query('SELECT 1 AS ok');
      client.release();
      return r.rows[0]?.['ok'] === 1 ? { healthy: true } : { healthy: false, failure: 'query_failed' };
    } catch (error) {
      client?.release(true);
      return { healthy: false, failure: client ? classifyAgeFailure(error).failure : 'graph_unavailable' };
    }
  }

  async readiness(organizations: readonly TrustedOrganizationId[] = []): Promise<GraphReadinessReport> {
    const checks: GraphReadinessCheck[] = [];
    let client: AgePoolClient;
    try {
      client = await this.pool.connect();
    } catch {
      return { ready: false, checks: [{ name: 'engine_reachable', ok: false, failure: 'graph_unavailable' }] };
    }
    checks.push({ name: 'engine_reachable', ok: true });
    let broken = false;
    const check = async (name: string, probe: () => Promise<boolean>) => {
      if (broken) {
        checks.push({ name, ok: false, failure: 'graph_unavailable' });
        return;
      }
      try {
        await client.query('SAVEPOINT readiness_check');
        const ok = await probe();
        await client.query('RELEASE SAVEPOINT readiness_check');
        checks.push(ok ? { name, ok } : { name, ok, failure: 'graph_misconfigured' });
      } catch (error) {
        const failure = classifyAgeFailure(error).failure;
        checks.push({ name, ok: false, failure });
        try {
          await client.query('ROLLBACK TO SAVEPOINT readiness_check');
        } catch {
          broken = true;
        }
      }
    };
    try {
      await client.query('BEGIN TRANSACTION READ ONLY');
      await client.query("SELECT set_config('statement_timeout', '2000', true)");
    } catch (error) {
      client.release(true);
      return { ready: false, checks: [...checks, { name: 'session', ok: false, failure: classifyAgeFailure(error).failure }] };
    }

    await check('age_extension', async () =>
      (await client.query("SELECT extversion FROM pg_catalog.pg_extension WHERE extname = 'age'")).rows[0]?.['extversion'] === EXPECTED_AGE_VERSION);
    await check('age_plugin_loadable', async () => {
      await client.query("LOAD '$libdir/plugins/age'");
      return true;
    });
    await check('wrapper_version', async () =>
      (await client.query('SELECT orq_graph.runtime_version() AS v')).rows[0]?.['v'] === EXPECTED_RUNTIME_VERSION);
    await check('runtime_identity', async () => {
      const r = (await client.query('SELECT session_user::text AS s, current_user::text AS c')).rows[0];
      return r?.['s'] === this.role && r?.['c'] === this.role;
    });
    await check('runtime_posture_exact', async () => {
      const rows = (await client.query('SELECT check_name, ok FROM orq_graph.runtime_posture($1)', [this.role])).rows;
      const names = rows.map((r) => String(r['check_name'])).sort();
      return rows.every((r) => r['ok'] === true) && names.join(',') === [...RUNTIME_POSTURE_CHECKS].sort().join(',');
    });
    for (const organization of organizations) {
      let org: TrustedOrganizationId | null = null;
      try {
        org = assertTrustedOrganizationId(organization);
      } catch {
        checks.push({ name: 'namespace', ok: false, failure: 'invalid_organization' });
        continue;
      }
      await check(`namespace:${org}`, async () => {
        await client.query("SELECT set_config('app.current_organization_id', $1, true)", [org]);
        const r = (await client.query('SELECT present, labels_complete, isolation_complete, executor_grants FROM orq_graph.namespace_posture()')).rows[0];
        return r?.['present'] === true && r['labels_complete'] === true && r['isolation_complete'] === true && r['executor_grants'] === true;
      });
    }
    await check('query_safety_bounds', async () =>
      GRAPH_MAX_HOPS === 5 &&
      GRAPH_DEFAULT_RESULT_LIMIT === 100 &&
      GRAPH_MAX_RESULT_LIMIT === 500 &&
      GRAPH_DEFAULT_TIMEOUT_MS === 2000 &&
      GRAPH_MIN_TIMEOUT_MS === 50 &&
      GRAPH_MAX_TIMEOUT_MS === 4000);
    await check('no_long_running_backend', async () => {
      const r = await client.query(
        "SELECT count(*)::int AS n FROM pg_catalog.pg_stat_activity WHERE usename = current_user AND pid <> pg_backend_pid() " +
          "AND state = 'active' AND now() - query_start > make_interval(secs => $1::double precision / 1000)",
        [this.thresholdMs],
      );
      return r.rows[0]?.['n'] === 0;
    });

    try {
      await client.query('ROLLBACK');
      client.release();
    } catch {
      client.release(true);
    }
    return { ready: checks.every((c) => c.ok), checks };
  }
}
