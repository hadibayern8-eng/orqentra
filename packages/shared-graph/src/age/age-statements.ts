import { GraphClientError } from '../graph-errors';
import { EDGE_LABEL_PATTERN, PROPERTY_NAME_PATTERN, VERTEX_LABEL_PATTERN } from '../graph-vocabulary';
import { GRAPH_MAX_HOPS, GRAPH_MAX_RESULT_LIMIT } from '../graph-bounds';
import { AGE_NAMESPACE_PATTERN } from './age-namespace';

/**
 * The ONLY place AGE statement text is assembled.
 *
 * AGE's cypher() takes the graph name as a string constant and the Cypher as a dollar-quoted constant; neither can be
 * a bind parameter, and neither can a label, a property name, a variable-length bound or a LIMIT. So every
 * non-parameterizable token is re-checked here against the same fixed patterns that produced it (namespace from
 * ageGraphNamespace, labels / properties from the closed vocabulary, integers from graph-bounds). Every VALUE — the
 * organization stamp, keys, property values — travels in the single agtype parameter `$1`, never in the text.
 *
 * Traversal uses `WITH DISTINCT m … ORDER BY m.key`: AGE 1.6.0 rejects ORDER BY on a RETURN DISTINCT alias.
 */
function namespace(value: string): string {
  if (!AGE_NAMESPACE_PATTERN.test(value)) throw new GraphClientError('invalid_request');
  return value;
}
function vertexLabel(value: string): string {
  if (!VERTEX_LABEL_PATTERN.test(value)) throw new GraphClientError('invalid_request');
  return '`' + value + '`';
}
function edgeLabel(value: string): string {
  if (!EDGE_LABEL_PATTERN.test(value)) throw new GraphClientError('invalid_request');
  return '`' + value + '`';
}
function property(value: string): string {
  if (!PROPERTY_NAME_PATTERN.test(value)) throw new GraphClientError('invalid_request');
  return value;
}
function integer(value: number, min: number, max: number): string {
  if (!Number.isInteger(value) || value < min || value > max) throw new GraphClientError('invalid_request');
  return String(value);
}

function wrap(graph: string, cypher: string, columns: readonly string[]): string {
  const cols = columns.map((c) => `${property(c)} ag_catalog.agtype`).join(', ');
  return `SELECT * FROM ag_catalog.cypher('${namespace(graph)}', $$ ${cypher} $$, $1) AS (${cols})`;
}

function setClause(variable: string, propertyNames: readonly string[]): string {
  if (propertyNames.length === 0) return '';
  return ' SET ' + propertyNames.map((p) => `${variable}.${property(p)} = $p_${property(p)}`).join(', ');
}

export const AGE_STATEMENTS = {
  begin: { read: 'BEGIN READ ONLY', write: 'BEGIN' },
  statementTimeout: "SELECT set_config('statement_timeout', $1, true)",
  tenantContext: "SELECT set_config('app.current_organization_id', $1, true) AS organization_id",
  /** `$libdir/plugins` is the one place PostgreSQL lets a non-superuser LOAD a library from (S12-G1 image symlink) */
  loadAge: "LOAD '$libdir/plugins/age'",
  searchPath: "SELECT set_config('search_path', 'ag_catalog, pg_catalog', true)",
  namespaceExists: 'SELECT 1 AS present FROM ag_catalog.ag_graph WHERE name = $1',
  commit: 'COMMIT',
  rollback: 'ROLLBACK',
} as const;

export function upsertVertexStatement(graph: string, label: string, propertyNames: readonly string[]): string {
  return wrap(
    graph,
    `MERGE (v:${vertexLabel(label)} {organization_id: $organization_id, key: $key})` +
      setClause('v', propertyNames) +
      ' RETURN v.key',
    ['k'],
  );
}

export function upsertEdgeStatement(
  graph: string,
  label: string,
  fromLabel: string,
  toLabel: string,
  propertyNames: readonly string[],
): string {
  return wrap(
    graph,
    `MATCH (a:${vertexLabel(fromLabel)} {organization_id: $organization_id, key: $from_key}), ` +
      `(b:${vertexLabel(toLabel)} {organization_id: $organization_id, key: $to_key}) ` +
      `MERGE (a)-[e:${edgeLabel(label)} {organization_id: $organization_id}]->(b)` +
      setClause('e', propertyNames) +
      ' RETURN e.organization_id',
    ['o'],
  );
}

export function startVertexStatement(graph: string, label: string): string {
  return wrap(graph, `MATCH (s:${vertexLabel(label)} {organization_id: $organization_id, key: $key}) RETURN count(s)`, ['c']);
}

export function traversalStatement(
  graph: string,
  startLabel: string,
  edge: string,
  direction: 'outbound' | 'inbound',
  maxHops: number,
  fetchLimit: number,
): string {
  const hops = integer(maxHops, 1, GRAPH_MAX_HOPS);
  const limit = integer(fetchLimit, 1, GRAPH_MAX_RESULT_LIMIT + 1);
  const rel = `[:${edgeLabel(edge)}*1..${hops} {organization_id: $organization_id}]`;
  const pattern = direction === 'outbound' ? `-${rel}->` : `<-${rel}-`;
  return wrap(
    graph,
    `MATCH (s:${vertexLabel(startLabel)} {organization_id: $organization_id, key: $key})${pattern}(m) ` +
      'WHERE m.organization_id = $organization_id AND id(m) <> id(s) ' +
      `WITH DISTINCT m RETURN label(m), m.key ORDER BY m.key, label(m) LIMIT ${limit}`,
    ['l', 'k'],
  );
}

/** AGE returns agtype text; scalars are JSON-compatible. */
export function parseAgtypeScalar(value: unknown): unknown {
  if (typeof value !== 'string') throw new GraphClientError('query_failed');
  try {
    return JSON.parse(value);
  } catch (error) {
    throw new GraphClientError('query_failed', error);
  }
}
