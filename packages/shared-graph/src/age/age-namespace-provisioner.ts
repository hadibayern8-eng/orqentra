import { GraphClientError } from '../graph-errors';
import type { GraphNamespaceInspection, GraphNamespaceProvisioner } from '../graph-client.port';
import { assertDefinedVocabulary, type GraphVocabulary } from '../graph-vocabulary';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { classifyAgeFailure, type AgeFailurePhase } from './age-failure';
import type { AgePool, AgePoolClient, AgeQueryResult } from './age-graph-client';
import { AGE_NAMESPACE_PATTERN, ageGraphNamespace } from './age-namespace';
import { AGE_STATEMENTS } from './age-statements';

/**
 * BUILD ORDER STEP 12, S12-G1 — THE PER-ORGANIZATION AGE NAMESPACE PRIMITIVE (D-G2 Option A). NOT MOUNTED.
 *
 * Runs with BOOTSTRAP authority (the identity that owns the graph schemas), never with a runtime identity, and grants
 * nothing: runtime identities and their grants are S12-G2. ensureNamespace is idempotent and serialized per namespace
 * by a transaction advisory lock; one transaction creates, or verifies, all of:
 *
 *   1. the AGE graph `orq_g_<hex>` (ag_catalog.create_graph), only if absent;
 *   2. every label of the closed vocabulary (create_vlabel / create_elabel), only if absent — so a runtime identity
 *      never needs DDL;
 *   3. defense-in-depth tenant isolation on EVERY label table of the graph (the two AGE parents and each label):
 *        ENABLE + FORCE ROW LEVEL SECURITY and policy `orq_graph_tenant`
 *          USING / WITH CHECK  current_setting('app.current_organization_id', true) = '<this org>'
 *        — reads (direct SQL and Cypher MATCH) and direct-SQL writes from any other tenant context see / change nothing;
 *   4. CHECK constraint `orq_graph_org_stamp` on both AGE parents (inherited by every label table, now and later):
 *        the element's organization_id property equals this org, AND the transaction's tenant context is unset or this
 *        org. AGE's CREATE / MERGE / SET executors write tuples directly and do NOT evaluate RLS WITH CHECK, but they
 *        DO evaluate CHECK constraints (ExecConstraints) — so this is the layer that stops a Cypher write landing in
 *        another organization's graph. The context clause admits an UNSET context so pg_dump / restore keeps working.
 *        (AGE 1.6.0 sometimes reports the violation as XX000 "invalid perminfoindex" while formatting the message; the
 *        write is refused either way.)
 *
 * Every identifier in the generated DDL is the frozen namespace or an AGE label-table name re-checked against a fixed
 * pattern; the organization literal is a re-validated canonical UUID (hex digits and hyphens only).
 */
export const AGE_TENANT_POLICY = 'orq_graph_tenant';
export const AGE_ORG_STAMP_CONSTRAINT = 'orq_graph_org_stamp';
const AGE_PARENT_TABLES = ['_ag_label_vertex', '_ag_label_edge'] as const;
const LABEL_TABLE_PATTERN = /^(_ag_label_vertex|_ag_label_edge|[A-Z][A-Za-z0-9_]{0,47})$/;
const ORGANIZATION_LITERAL = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

const SQL = {
  lock: 'SELECT pg_advisory_xact_lock(hashtext($1))',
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
} as const;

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

export class AgeNamespaceProvisioner implements GraphNamespaceProvisioner {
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
      return { created };
    });
  }

  async inspectNamespace(organizationId: TrustedOrganizationId): Promise<GraphNamespaceInspection> {
    const org = assertTrustedOrganizationId(organizationId);
    const graph = ageGraphNamespace(org);
    return this.transaction(async (q) => {
      if ((await q(SQL.graph, [graph])).rows.length === 0) {
        return { status: 'absent', labelsComplete: false, isolationComplete: false };
      }
      const tables = await this.labelTables(q, graph);
      const names = new Set(tables.map((t) => t.name));
      const declared = [...this.vocabulary.vertexLabels, ...this.vocabulary.edgeLabels].map((l) => l.name);
      const labelsComplete = [...AGE_PARENT_TABLES, ...declared].every((n) => names.has(n));
      const isolationComplete =
        tables.length > 0 && tables.every((t) => t.rowSecurity && t.forceRowSecurity && t.hasPolicy && t.hasStamp);
      return { status: 'present', labelsComplete, isolationComplete };
    });
  }

  private async labelTables(q: (t: string, v?: readonly unknown[]) => Promise<AgeQueryResult>, graph: string): Promise<LabelTable[]> {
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

  private async transaction<T>(
    body: (q: (t: string, v?: readonly unknown[]) => Promise<AgeQueryResult>) => Promise<T>,
  ): Promise<T> {
    let client: AgePoolClient;
    try {
      client = await this.pool.connect();
    } catch (error) {
      throw new GraphClientError('graph_unavailable', error);
    }
    const q = (text: string, values?: readonly unknown[]) => client.query(text, values);
    let phase: AgeFailurePhase = 'prepare';
    let destroy = false;
    try {
      await q(AGE_STATEMENTS.begin.write);
      await q(AGE_STATEMENTS.loadAge);
      await q(AGE_STATEMENTS.searchPath);
      phase = 'execute';
      const result = await body(q);
      await q(AGE_STATEMENTS.commit);
      return result;
    } catch (error) {
      destroy = true; // never reuse a connection whose AGE session state saw a failure
      try {
        await q(AGE_STATEMENTS.rollback);
      } catch {
        // already unusable
      }
      throw classifyAgeFailure(error, phase);
    } finally {
      client.release(destroy ? true : undefined);
    }
  }
}
