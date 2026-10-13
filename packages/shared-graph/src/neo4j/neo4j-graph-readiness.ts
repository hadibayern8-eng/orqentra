import type { GraphFailureCode } from '../graph-errors';
import { GraphClientError } from '../graph-errors';
import {
  GRAPH_DEFAULT_RESULT_LIMIT,
  GRAPH_DEFAULT_TIMEOUT_MS,
  GRAPH_MAX_HOPS,
  GRAPH_MAX_RESULT_LIMIT,
  GRAPH_MAX_TIMEOUT_MS,
  GRAPH_MIN_TIMEOUT_MS,
} from '../graph-bounds';
import type { GraphHealthReport, GraphReadinessCheck, GraphReadinessReport } from '../age/age-graph-readiness';
import { assertDefinedVocabulary, type GraphVocabulary } from '../graph-vocabulary';
import type { TrustedOrganizationId } from '../organization-identity';
import { neo4jRoleModel } from './neo4j-authority';
import { assertConnection, assertConnectionOrganization, NEO4J_PRINCIPALS, type Neo4jGraphConnection } from './neo4j-connection';
import { classifyNeo4jFailure } from './neo4j-failure';
import { runNeo4jWork, type Neo4jQuery } from './neo4j-session';
import { NEO4J_BINDING_CONSTRAINTS, NEO4J_PUBLIC_MODEL, NEO4J_STATEMENTS, neo4jKeyConstraintName } from './neo4j-statements';

/**
 * BUILD ORDER STEP 12, S12-G4 — NEO4J HEALTH / READINESS (runtime identities). NOT MOUNTED.
 *
 * HEALTH    — the instance answers (`RETURN 1` over the TLS connection).
 * READINESS — it is SAFE for this identity to do its graph job on this organization's dedicated instance: Neo4j
 *             5.26.31 Enterprise; the connection is `neo4j+s` (TLS-verified by construction); the instance is bound to
 *             exactly this organization; the session user is exactly the role's principal holding exactly its role (and
 *             PUBLIC); the user's privileges are EXACTLY the role model plus PUBLIC's hardened home access (any excess —
 *             a DELETE, an admin privilege, PUBLIC LOAD — is NOT READY); the binding and NODE KEY constraints exist; the
 *             frozen bounds are intact; no transaction of this user has run longer than the threshold.
 *
 * Read-only: one READ transaction, rolled back; never writes, never terminates anything; fail closed per check with its
 * classified code — never "healthy and empty".
 */
export const EXPECTED_NEO4J_VERSION = '5.26.31';
export const EXPECTED_NEO4J_EDITION = 'enterprise';
export const NEO4J_DEFAULT_LONG_RUNNING_THRESHOLD_MS = 10_000;
const READINESS_TIMEOUT_MS = 4000;

export class Neo4jGraphHealth {
  private readonly connection: Neo4jGraphConnection;
  private readonly vocabulary: GraphVocabulary;
  private readonly thresholdMs: number;

  constructor(connection: Neo4jGraphConnection, vocabulary: GraphVocabulary, thresholdMs: number = NEO4J_DEFAULT_LONG_RUNNING_THRESHOLD_MS) {
    this.connection = assertConnection(connection, 'reader', 'writer');
    this.vocabulary = assertDefinedVocabulary(vocabulary);
    if (!Number.isInteger(thresholdMs) || thresholdMs < 1000) throw new GraphClientError('invalid_request');
    this.thresholdMs = thresholdMs;
  }

  async health(): Promise<GraphHealthReport> {
    try {
      const rows = await runNeo4jWork(this.connection, null, { mode: 'read', timeoutMs: GRAPH_DEFAULT_TIMEOUT_MS, checkBinding: false }, (q) => q(NEO4J_STATEMENTS.ping));
      return rows[0]?.['ok'] === 1 ? { healthy: true } : { healthy: false, failure: 'query_failed' };
    } catch (error) {
      return { healthy: false, failure: classifyNeo4jFailure(error).failure };
    }
  }

  async readiness(organizationId: TrustedOrganizationId): Promise<GraphReadinessReport> {
    const checks: GraphReadinessCheck[] = [];
    const role = this.connection.authority === 'reader' ? 'orqentra_graph_reader' : 'orqentra_graph_writer';
    const principal = NEO4J_PRINCIPALS[this.connection.authority as 'reader' | 'writer'];
    let org: TrustedOrganizationId;
    try {
      org = assertConnectionOrganization(this.connection, organizationId);
    } catch (error) {
      return { ready: false, checks: [{ name: 'organization', ok: false, failure: classifyNeo4jFailure(error).failure }] };
    }
    const check = async (name: string, database: 'neo4j' | 'system', fn: (q: Neo4jQuery) => Promise<boolean>) => {
      try {
        const ok = await runNeo4jWork(this.connection, null, { mode: 'read', timeoutMs: READINESS_TIMEOUT_MS, checkBinding: false, database }, fn);
        checks.push(ok ? { name, ok } : { name, ok, failure: 'graph_misconfigured' as GraphFailureCode });
      } catch (error) {
        checks.push({ name, ok: false, failure: classifyNeo4jFailure(error).failure });
      }
    };

    await check('server_version', 'neo4j', async (q) => {
      const rows = await q(NEO4J_STATEMENTS.components);
      const c = rows[0];
      return rows.length === 1 && c !== undefined && c['name'] === 'Neo4j Kernel' && c['edition'] === EXPECTED_NEO4J_EDITION
        && Array.isArray(c['versions']) && (c['versions'] as unknown[])[0] === EXPECTED_NEO4J_VERSION;
    });
    checks.push({ name: 'tls', ok: true });
    await check('tenant_binding', 'neo4j', async (q) => {
      const rows = await q(NEO4J_STATEMENTS.binding);
      if (rows.length === 1 && rows[0]?.['organization_id'] !== org) throw new GraphClientError('tenant_binding_mismatch');
      if (rows.length === 0) throw new GraphClientError('namespace_absent');
      return rows.length === 1;
    });
    await check('identity', 'system', async (q) => {
      const rows = await q(NEO4J_STATEMENTS.currentUser);
      const roles = ((rows[0]?.['roles'] as unknown[] | undefined) ?? []).map(String).sort();
      return rows.length === 1 && rows[0]?.['user'] === principal && roles.join('|') === ['PUBLIC', role].sort().join('|');
    });
    await check('privileges_exact', 'system', async (q) => {
      const rows = await q(NEO4J_STATEMENTS.userPrivileges);
      const reported = rows.map((r) => String(r['command'])).sort();
      const expected = [...neo4jRoleModel(role, this.vocabulary), ...NEO4J_PUBLIC_MODEL].map((c) => c + ' TO $role').sort();
      return reported.join('|') === expected.join('|');
    });
    await check('constraints', 'neo4j', async (q) => {
      const rows = await q(NEO4J_STATEMENTS.constraints);
      const has = (name: string, type: string) => rows.some((c) => c['name'] === name && c['type'] === type);
      return has(NEO4J_BINDING_CONSTRAINTS.singleton, 'UNIQUENESS') && has(NEO4J_BINDING_CONSTRAINTS.organization, 'NODE_PROPERTY_EXISTENCE')
        && this.vocabulary.vertexLabels.every((l) => has(neo4jKeyConstraintName(l), 'NODE_KEY'));
    });
    checks.push({
      name: 'bounds',
      ok: GRAPH_MAX_HOPS === 5 && GRAPH_DEFAULT_RESULT_LIMIT === 100 && GRAPH_MAX_RESULT_LIMIT === 500
        && GRAPH_DEFAULT_TIMEOUT_MS === 2000 && GRAPH_MIN_TIMEOUT_MS === 50 && GRAPH_MAX_TIMEOUT_MS === 4000,
    });
    await check('no_long_running', 'neo4j', async (q) => {
      const rows = await q(NEO4J_STATEMENTS.ownTransactions);
      return rows.every((r) => typeof r['elapsed_ms'] === 'number' && (r['elapsed_ms'] as number) < this.thresholdMs);
    });
    return { ready: checks.every((c) => c.ok), checks };
  }
}
