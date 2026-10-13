import { GraphClientError } from '../graph-errors';
import { assertElementKey, assertProperties, GRAPH_DEFAULT_TIMEOUT_MS } from '../graph-bounds';
import type { GraphMutationClient, GraphUpsertEdgeCommand, GraphUpsertVertexCommand } from '../graph-client.port';
import { assertDefinedVocabulary, assertEdgeLabel, assertVertexLabel, type GraphVocabulary } from '../graph-vocabulary';
import type { TrustedOrganizationId } from '../organization-identity';
import { assertConnection, assertConnectionOrganization, type Neo4jGraphConnection } from './neo4j-connection';
import { runNeo4jWork } from './neo4j-session';
import { neo4jUpsertEdge, neo4jUpsertVertex } from './neo4j-statements';

/**
 * BUILD ORDER STEP 12, S12-G4 — TYPED, IDEMPOTENT UPSERTS on a dedicated Neo4j instance. NOT MOUNTED.
 *
 * Built only on a WRITER connection (orqentra_graph_writer: MATCH, CREATE of the vocabulary's labels / types and SET
 * PROPERTY of their declared properties only — no DELETE, no label change, no new token, no schema, user, role or
 * database authority, nothing on the binding node). Identity: MERGE on (organization, label, key) for a vertex (backed by
 * the provisioner's NODE KEY constraint) and on (organization, type, from, to) for an edge. A replay writes the same
 * element again, never a second one. At-least-once safe; never exactly-once.
 */
export class Neo4jMutationClient implements GraphMutationClient {
  private readonly connection: Neo4jGraphConnection;
  private readonly vocabulary: GraphVocabulary;

  constructor(connection: Neo4jGraphConnection, vocabulary: GraphVocabulary) {
    this.connection = assertConnection(connection, 'writer');
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  async upsertVertex(organizationId: TrustedOrganizationId, command: GraphUpsertVertexCommand): Promise<void> {
    const org = assertConnectionOrganization(this.connection, organizationId);
    const label = assertVertexLabel(this.vocabulary, command?.vertex?.label);
    const key = assertElementKey(command.vertex.key);
    const properties = Object.fromEntries(assertProperties(label.properties, command.properties));
    const statement = neo4jUpsertVertex(label);
    await runNeo4jWork(this.connection, org, { mode: 'write', timeoutMs: GRAPH_DEFAULT_TIMEOUT_MS, checkBinding: true }, async (q) => {
      await q(statement, { organization_id: org, key, properties });
    });
  }

  async upsertEdge(organizationId: TrustedOrganizationId, command: GraphUpsertEdgeCommand): Promise<void> {
    const org = assertConnectionOrganization(this.connection, organizationId);
    const label = assertEdgeLabel(this.vocabulary, command?.label);
    const fromLabel = assertVertexLabel(this.vocabulary, command.from?.label);
    const toLabel = assertVertexLabel(this.vocabulary, command.to?.label);
    const fromKey = assertElementKey(command.from.key);
    const toKey = assertElementKey(command.to.key);
    const properties = Object.fromEntries(assertProperties(label.properties, command.properties));
    const statement = neo4jUpsertEdge(label, fromLabel, toLabel);
    await runNeo4jWork(this.connection, org, { mode: 'write', timeoutMs: GRAPH_DEFAULT_TIMEOUT_MS, checkBinding: true }, async (q) => {
      const rows = await q(statement, { organization_id: org, from_key: fromKey, to_key: toKey, properties });
      const written = rows[0]?.['written'];
      if (written === 0) throw new GraphClientError('endpoint_absent');
      if (written !== 1) throw new GraphClientError('query_failed');
    });
  }
}
