import { GraphClientError } from '../graph-errors';
import type { GraphNamespaceInspection, GraphProvisioningClient } from '../graph-client.port';
import { assertDefinedVocabulary, type GraphVocabulary } from '../graph-vocabulary';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { neo4jRoleModel } from './neo4j-authority';
import { assertConnection, type Neo4jGraphConnection } from './neo4j-connection';
import { runNeo4jWork, type Neo4jRows } from './neo4j-session';
import {
  assertPropertyToken,
  NEO4J_BINDING_CONSTRAINTS,
  NEO4J_STATEMENTS,
  neo4jKeyConstraint,
  neo4jKeyConstraintName,
  neo4jRoleQualified,
  type Neo4jPrincipalRole,
  type Neo4jStatement,
} from './neo4j-statements';

/**
 * BUILD ORDER STEP 12, S12-G4 — DEDICATED-INSTANCE PROVISIONING (provisioning authority only). NOT MOUNTED.
 *
 * ONE Enterprise tenant per Neo4j instance. The instance's tenant authority is a single infrastructure node
 * `(:OrqentraInstanceBinding {singleton: 'orqentra', organization_id})` — Step 12 metadata, never a domain entity —
 * guarded by a UNIQUE constraint on `singleton` (at most one binding) and an existence constraint on `organization_id`.
 *
 * ensureNamespace(org), idempotent: (1) read the binding — bound to another organization → tenant_binding_mismatch with
 * NOTHING changed; (2) the binding constraints, the NODE KEY (organization_id, key) constraint of every vocabulary label,
 * and the relationship-type / property-name tokens the runtime roles may not create themselves (all `IF NOT EXISTS`);
 * (3) MERGE the binding (created only if absent) and re-check the organization it holds. A replay for the same
 * organization creates nothing; any other organization is refused. No domain data, no DEPENDS_ON, no credentials.
 */
const PROVISION_TIMEOUT_MS = 4000;

export class Neo4jInstanceProvisioner implements GraphProvisioningClient {
  private readonly connection: Neo4jGraphConnection;
  private readonly vocabulary: GraphVocabulary;

  constructor(connection: Neo4jGraphConnection, vocabulary: GraphVocabulary) {
    this.connection = assertConnection(connection, 'provisioner');
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  private exec(statement: Neo4jStatement, parameters?: Record<string, unknown>, database: 'neo4j' | 'system' = 'neo4j', mode: 'read' | 'write' = 'write'): Promise<Neo4jRows> {
    return runNeo4jWork(this.connection, null, { mode, timeoutMs: PROVISION_TIMEOUT_MS, checkBinding: false, database }, (q) => q(statement, parameters));
  }

  private async boundOrganization(): Promise<string | null> {
    const rows = await this.exec(NEO4J_STATEMENTS.binding, {}, 'neo4j', 'read');
    if (rows.length > 1) throw new GraphClientError('graph_misconfigured');
    const org = rows[0]?.['organization_id'];
    if (rows.length === 1 && typeof org !== 'string') throw new GraphClientError('graph_misconfigured');
    return rows.length === 0 ? null : (org as string);
  }

  async ensureNamespace(organizationId: TrustedOrganizationId): Promise<{ readonly created: boolean }> {
    const org = assertTrustedOrganizationId(organizationId);
    const before = await this.boundOrganization();
    if (before !== null && before !== org) throw new GraphClientError('tenant_binding_mismatch');

    await this.exec(NEO4J_STATEMENTS.bindingSingletonConstraint);
    await this.exec(NEO4J_STATEMENTS.bindingOrganizationConstraint);
    for (const label of this.vocabulary.vertexLabels) await this.exec(neo4jKeyConstraint(label));
    for (const edge of this.vocabulary.edgeLabels) await this.exec(NEO4J_STATEMENTS.createRelationshipType, { name: edge.name });
    const names = new Set<string>(['organization_id', 'key']);
    for (const l of [...this.vocabulary.vertexLabels, ...this.vocabulary.edgeLabels]) for (const p of l.properties) names.add(p);
    for (const name of [...names].sort()) await this.exec(NEO4J_STATEMENTS.createProperty, { name: assertPropertyToken(name) });

    const bound = (await this.exec(NEO4J_STATEMENTS.bind, { organization_id: org }))[0]?.['organization_id'];
    if (bound !== org) throw new GraphClientError('tenant_binding_mismatch');
    return { created: before === null };
  }

  async inspectNamespace(organizationId: TrustedOrganizationId): Promise<GraphNamespaceInspection> {
    const org = assertTrustedOrganizationId(organizationId);
    const bound = await this.boundOrganization();
    if (bound !== null && bound !== org) throw new GraphClientError('tenant_binding_mismatch');
    const constraints = await this.exec(NEO4J_STATEMENTS.constraints, {}, 'neo4j', 'read');
    const has = (name: string, type: string) => constraints.some((c) => c['name'] === name && c['type'] === type);
    const labelsComplete = this.vocabulary.vertexLabels.every((l) => has(neo4jKeyConstraintName(l), 'NODE_KEY'));
    const isolationComplete = has(NEO4J_BINDING_CONSTRAINTS.singleton, 'UNIQUENESS') && has(NEO4J_BINDING_CONSTRAINTS.organization, 'NODE_PROPERTY_EXISTENCE');
    let executorGrants = true;
    for (const role of ['orqentra_graph_reader', 'orqentra_graph_writer'] as Neo4jPrincipalRole[]) {
      const reported = (await this.exec(NEO4J_STATEMENTS.rolePrivileges, { role }, 'system', 'read')).map((r) => String(r['command'])).sort();
      const expected = neo4jRoleModel(role, this.vocabulary).map((c) => neo4jRoleQualified(c, role)).sort();
      if (reported.join('|') !== expected.join('|')) executorGrants = false;
    }
    return { status: bound === null ? 'absent' : 'present', labelsComplete, isolationComplete, executorGrants };
  }
}
