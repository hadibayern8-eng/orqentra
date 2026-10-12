import { GraphClientError } from '../graph-errors';
import { assertElementKey, assertProperties, GRAPH_DEFAULT_TIMEOUT_MS } from '../graph-bounds';
import type { GraphMutationClient, GraphUpsertEdgeCommand, GraphUpsertVertexCommand } from '../graph-client.port';
import { assertDefinedVocabulary, assertEdgeLabel, assertVertexLabel, type GraphVocabulary } from '../graph-vocabulary';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { AGE_STATEMENTS } from './age-statements';
import { runAgeSession, type AgePool } from './age-session';

/**
 * BUILD ORDER STEP 12, S12-G2 — TYPED UPSERTS over the hardened orq_graph writer wrappers. NOT MOUNTED.
 *
 * Built for the orqentra_graph_writer identity: EXECUTE on the reader wrappers + upsert_vertex / upsert_edge, nothing
 * else (no ag_catalog, no graph schema or table, no DDL, no grant). Properties are validated here against the label's
 * declared names AND again inside the wrapper against the bootstrap-registered vocabulary.
 */
export class AgeMutationClient implements GraphMutationClient {
  private readonly vocabulary: GraphVocabulary;

  constructor(
    private readonly pool: AgePool,
    vocabulary: GraphVocabulary,
  ) {
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  async upsertVertex(organizationId: TrustedOrganizationId, command: GraphUpsertVertexCommand): Promise<void> {
    const org = assertTrustedOrganizationId(organizationId);
    const label = assertVertexLabel(this.vocabulary, command?.vertex?.label);
    const key = assertElementKey(command.vertex.key);
    const props = assertProperties(label.properties, command.properties);
    await runAgeSession(this.pool, org, 'write', GRAPH_DEFAULT_TIMEOUT_MS, async (q) => {
      await q(AGE_STATEMENTS.upsertVertex, [label.name, key, propertiesJson(props)]);
    });
  }

  async upsertEdge(organizationId: TrustedOrganizationId, command: GraphUpsertEdgeCommand): Promise<void> {
    const org = assertTrustedOrganizationId(organizationId);
    const label = assertEdgeLabel(this.vocabulary, command?.label);
    const fromLabel = assertVertexLabel(this.vocabulary, command.from?.label);
    const toLabel = assertVertexLabel(this.vocabulary, command.to?.label);
    const fromKey = assertElementKey(command.from.key);
    const toKey = assertElementKey(command.to.key);
    const props = assertProperties(label.properties, command.properties);
    await runAgeSession(this.pool, org, 'write', GRAPH_DEFAULT_TIMEOUT_MS, async (q) => {
      const written = (await q(AGE_STATEMENTS.upsertEdge, [label.name, fromLabel.name, fromKey, toLabel.name, toKey, propertiesJson(props)]))
        .rows[0]?.['written'];
      if (written === false) throw new GraphClientError('endpoint_absent');
      if (written !== true) throw new GraphClientError('query_failed');
    });
  }
}

function propertiesJson(props: readonly [string, unknown][]): string | null {
  if (props.length === 0) return null;
  return JSON.stringify(Object.fromEntries(props));
}
