/**
 * The ONLY SQL the AGE runtime clients send. Every statement is a fixed text; every value is a bind parameter.
 *
 * Since S12-G2 no Cypher is assembled in TypeScript at all: the runtime identities cannot reach ag_catalog.cypher, so
 * graph work happens only inside the hardened orq_graph wrappers (infra/docker/postgres/graph/orqentra_graph_runtime.sql),
 * which derive the namespace from the transaction tenant context and accept only bootstrap-registered labels. There is
 * no variable-length traversal: neighbors() is exactly one hop.
 */
export const AGE_STATEMENTS = {
  /** reads share one snapshot across hops; READ ONLY is a second fence, not the boundary (the wrappers are) */
  begin: { read: 'BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ, READ ONLY', write: 'BEGIN' },
  statementTimeout: "SELECT set_config('statement_timeout', $1, true)",
  tenantContext: "SELECT set_config('app.current_organization_id', $1, true) AS organization_id",
  namespacePresent: 'SELECT orq_graph.namespace_present() AS present',
  vertexId: 'SELECT orq_graph.vertex_id($1, $2) AS id',
  neighbors:
    'SELECT vertex_id, vertex_label, vertex_key FROM orq_graph.neighbors($1::bigint[], $2::bigint[], $3, $4, $5::integer)',
  upsertVertex: 'SELECT orq_graph.upsert_vertex($1, $2, $3::jsonb)',
  upsertEdge: 'SELECT orq_graph.upsert_edge($1, $2, $3, $4, $5, $6::jsonb) AS written',
  commit: 'COMMIT',
  rollback: 'ROLLBACK',
} as const;
