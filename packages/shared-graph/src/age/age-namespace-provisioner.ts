import { GraphClientError } from '../graph-errors';
import type { GraphNamespaceInspection, GraphProvisioningClient } from '../graph-client.port';
import { assertDefinedVocabulary, type GraphVocabulary } from '../graph-vocabulary';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { classifyAgeFailure } from './age-failure';
import type { AgePool, AgePoolClient, AgeQueryResult } from './age-session';
import { AGE_NAMESPACE_PATTERN, ageGraphNamespace } from './age-namespace';

/**
 * BUILD ORDER STEP 12 — THE PER-ORGANIZATION AGE NAMESPACE PRIMITIVE (S12-G1; S12-G2 adds the runtime boundary).
 * NOT MOUNTED.
 *
 * Runs with BOOTSTRAP authority (the identity that owns the graph schemas), never with a runtime identity. Requires
 * CREATE EXTENSION age, orqentra_graph_bootstrap.sql, orqentra_graph_runtime.sql and orqentra_graph_grants.sql.
 * ensureNamespace is idempotent and serialized per namespace by a transaction advisory lock; one transaction creates,
 * or verifies, all of:
 *
 *   1. the vocabulary in orq_graph.label_registry (inserted if absent; a conflicting registration is REFUSED) — the
 *      wrappers accept only registered labels;
 *   2. the AGE graph `orq_g_<hex>` (ag_catalog.create_graph) and every vocabulary label, only if absent — so no runtime
 *      identity ever needs DDL;
 *   3. CHECK constraint `orq_graph_org_stamp` on both AGE parents (inherited by every label table): the element's
 *      organization_id equals this org AND the tenant context is unset or this org. AGE's CREATE / MERGE / SET bypass RLS
 *      WITH CHECK but evaluate CHECK constraints, so this refuses every cross-org Cypher write (S12-G1);
 *   4. on EVERY label table: ENABLE + FORCE ROW LEVEL SECURITY and policy `orq_graph_tenant`
 *      (current_setting('app.current_organization_id', true) = '<this org>');
 *   5. the executor roles' table privileges in this namespace — orqentra_graph_read_exec: SELECT;
 *      orqentra_graph_write_exec: SELECT, INSERT, UPDATE + sequence USAGE. Never DELETE / TRUNCATE, never a runtime role.
 *
 * inspectNamespace asks the same orq_graph.namespace_posture() wrapper the readiness check uses.
 * Every identifier in generated DDL is the frozen namespace or an AGE label-table name re-checked against a fixed
 * pattern; the organization literal is a re-validated canonical UUID.
 */
export const AGE_TENANT_POLICY = 'orq_graph_tenant';
export const AGE_ORG_STAMP_CONSTRAINT = 'orq_graph_org_stamp';
const AGE_PARENT_TABLES = ['_ag_label_vertex', '_ag_label_edge'] as const;
const LABEL_TABLE_PATTERN = /^(_ag_label_vertex|_ag_label_edge|[A-Z][A-Za-z0-9_]{0,47})$/;
const ORGANIZATION_LITERAL = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

const SQL = {
  begin: 'BEGIN',
  load: "LOAD '$libdir/plugins/age'",
  searchPath: "SELECT set_config('search_path', 'ag_catalog, pg_catalog', true)",
  tenantContext: "SELECT set_config('app.current_organization_id', $1, true)",
  commit: 'COMMIT',
  rollback: 'ROLLBACK',
  lock: 'SELECT pg_advisory_xact_lock(hashtext($1))',
  register:
    'INSERT INTO orq_graph.label_registry (name, kind, properties) VALUES ($1, $2, $3::text[]) ON CONFLICT (name) DO NOTHING',
  registered: 'SELECT kind, properties FROM orq_graph.label_registry WHERE name = $1',
  graph: 'SELECT graphid FROM ag_catalog.ag_graph WHERE name = $1',
  createGraph: 'SELECT ag_catalog.create_graph($1::name)',
  label: 'SELECT l.kind FROM ag_catalog.ag_label l JOIN ag_catalog.ag_graph g ON g.graphid = l.graph WHERE g.name = $1 AND l.name = $2',
  createVertexLabel: 'SELECT ag_catalog.create_vlabel($1::text::cstring, $2::text::cstring)',
  createEdgeLabel: 'SELECT ag_catalog.create_elabel($1::text::cstring, $2::text::cstring)',
  labelTables:
    'SELECT c.relname, c.relrowsecurity, c.relforcerowsecurity, ' +
    'EXISTS (SELECT 1 FROM pg_catalog.pg_policy p WHERE p.polrelid = c.oid AND p.polname = $2) AS has_policy, ' +
    'EXISTS (SELECT 1 FROM pg_catalog.pg_constraint k WHERE k.conrelid = c.oid AND k.conname = $3) AS has_stamp ' +
    'FROM ag_catalog.ag_label l JOIN ag_catalog.ag_graph g ON g.graphid = l.graph ' +
    'JOIN pg_catalog.pg_class c ON c.oid = l.relation WHERE g.name = $1 ORDER BY c.relname',
  posture: 'SELECT present, labels_complete, isolation_complete, executor_grants FROM orq_graph.namespace_posture()',
} as const;

type Query = (t: string, v?: readonly unknown[]) => Promise<AgeQueryResult>;

interface LabelTable {
  readonly name: string;
  readonly rowSecurity: boolean;
  readonly forceRowSecurity: boolean;
  readonly hasPolicy: boolean;
  readonly hasStamp: boolean;
}

function ident(value: string, pattern: RegExp): string {
  if (!pattern.test(value)) throw new GraphClientError('invalid_request');
  return `"${value}"`;
}
function orgLiteral(org: string): string {
  if (!ORGANIZATION_LITERAL.test(org)) throw new GraphClientError('invalid_organization');
  return `'${org}'`;
}

export function tenantPredicate(org: TrustedOrganizationId): string {
  return `(current_setting('app.current_organization_id', true) = ${orgLiteral(org)})`;
}

export function orgStampPredicate(org: TrustedOrganizationId): string {
  const literal = orgLiteral(org);
  const stamp = `'"${literal.slice(1, -1)}"'::ag_catalog.agtype`;
  return (
    `(COALESCE(ag_catalog.agtype_access_operator(VARIADIC ARRAY[properties, '"organization_id"'::ag_catalog.agtype]) ` +
    `OPERATOR(ag_catalog.=) ${stamp}, false) ` +
    `AND COALESCE(NULLIF(current_setting('app.current_organization_id', true), ''), ${literal}) = ${literal})`
  );
}

export class AgeNamespaceProvisioner implements GraphProvisioningClient {
  private readonly vocabulary: GraphVocabulary;

  constructor(
    private readonly pool: AgePool,
    vocabulary: GraphVocabulary,
  ) {
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  async ensureNamespace(organizationId: TrustedOrganizationId): Promise<{ readonly created: boolean }> {
    const org = assertTrustedOrganizationId(organizationId);
    const graph = ageGraphNamespace(org);
    return this.transaction(async (q) => {
      await q(SQL.lock, [`orqentra.graph.namespace:${graph}`]);
      for (const label of [...this.vocabulary.vertexLabels, ...this.vocabulary.edgeLabels]) {
        await q(SQL.register, [label.name, label.kind, [...label.properties]]);
        const row = (await q(SQL.registered, [label.name])).rows[0];
        const props = row?.['properties'];
        if (row?.['kind'] !== label.kind || !Array.isArray(props) || props.join(',') !== label.properties.join(',')) {
          throw new GraphClientError('graph_misconfigured');
        }
      }
      let created = false;
      if ((await q(SQL.graph, [graph])).rows.length === 0) {
        await q(SQL.createGraph, [graph]);
        created = true;
      }
      for (const label of this.vocabulary.vertexLabels) {
        if ((await q(SQL.label, [graph, label.name])).rows.length === 0) await q(SQL.createVertexLabel, [graph, label.name]);
      }
      for (const label of this.vocabulary.edgeLabels) {
        if ((await q(SQL.label, [graph, label.name])).rows.length === 0) await q(SQL.createEdgeLabel, [graph, label.name]);
      }
      const schema = ident(graph, AGE_NAMESPACE_PATTERN);
      for (const parent of AGE_PARENT_TABLES) {
        const tables = await this.labelTables(q, graph);
        if (!tables.find((t) => t.name === parent)?.hasStamp) {
          await q(
            `ALTER TABLE ${schema}.${ident(parent, LABEL_TABLE_PATTERN)} ADD CONSTRAINT ${AGE_ORG_STAMP_CONSTRAINT} ` +
              `CHECK ${orgStampPredicate(org)}`,
          );
        }
      }
      for (const table of await this.labelTables(q, graph)) {
        const target = `${schema}.${ident(table.name, LABEL_TABLE_PATTERN)}`;
        if (!table.rowSecurity) await q(`ALTER TABLE ${target} ENABLE ROW LEVEL SECURITY`);
        if (!table.forceRowSecurity) await q(`ALTER TABLE ${target} FORCE ROW LEVEL SECURITY`);
        if (!table.hasPolicy) {
          const predicate = tenantPredicate(org);
          await q(`CREATE POLICY ${AGE_TENANT_POLICY} ON ${target} FOR ALL TO PUBLIC USING ${predicate} WITH CHECK ${predicate}`);
        }
      }
      // Executor privileges (idempotent). Never a runtime role, never DELETE / TRUNCATE.
      await q(`GRANT USAGE ON SCHEMA ${schema} TO orqentra_graph_read_exec, orqentra_graph_write_exec`);
      await q(`GRANT SELECT ON ALL TABLES IN SCHEMA ${schema} TO orqentra_graph_read_exec`);
      await q(`GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA ${schema} TO orqentra_graph_write_exec`);
      await q(`GRANT USAGE ON ALL SEQUENCES IN SCHEMA ${schema} TO orqentra_graph_write_exec`);
      return { created };
    });
  }

  async inspectNamespace(organizationId: TrustedOrganizationId): Promise<GraphNamespaceInspection> {
    const org = assertTrustedOrganizationId(organizationId);
    return this.transaction(async (q) => {
      await q(SQL.tenantContext, [org]);
      const row = (await q(SQL.posture)).rows[0];
      if (!row || typeof row['present'] !== 'boolean') throw new GraphClientError('query_failed');
      return {
        status: row['present'] ? 'present' : 'absent',
        labelsComplete: row['labels_complete'] === true,
        isolationComplete: row['isolation_complete'] === true,
        executorGrants: row['executor_grants'] === true,
      };
    });
  }

  private async labelTables(q: Query, graph: string): Promise<LabelTable[]> {
    const rows = (await q(SQL.labelTables, [graph, AGE_TENANT_POLICY, AGE_ORG_STAMP_CONSTRAINT])).rows;
    return rows.map((r) => {
      const name = r['relname'];
      if (typeof name !== 'string' || !LABEL_TABLE_PATTERN.test(name)) throw new GraphClientError('query_failed');
      return {
        name,
        rowSecurity: r['relrowsecurity'] === true,
        forceRowSecurity: r['relforcerowsecurity'] === true,
        hasPolicy: r['has_policy'] === true,
        hasStamp: r['has_stamp'] === true,
      };
    });
  }

  private async transaction<T>(body: (q: Query) => Promise<T>): Promise<T> {
    let client: AgePoolClient;
    try {
      client = await this.pool.connect();
    } catch (error) {
      throw new GraphClientError('graph_unavailable', error);
    }
    const q: Query = (text, values) => client.query(text, values);
    let destroy = false;
    try {
      await q(SQL.begin);
      await q(SQL.load);
      await q(SQL.searchPath);
      const result = await body(q);
      await q(SQL.commit);
      return result;
    } catch (error) {
      destroy = true; // never reuse a connection whose AGE session state saw a failure
      try {
        await q(SQL.rollback);
      } catch {
        // already unusable
      }
      throw classifyAgeFailure(error);
    } finally {
      client.release(destroy ? true : undefined);
    }
  }
}
