import { GraphClientError } from '../graph-errors';
import { EDGE_LABEL_PATTERN, PROPERTY_NAME_PATTERN, VERTEX_LABEL_PATTERN, type GraphEdgeLabel, type GraphVertexLabel } from '../graph-vocabulary';

/**
 * BUILD ORDER STEP 12, S12-G4 — THE ONE NEO4J STATEMENT ASSEMBLY SITE. NOT MOUNTED.
 *
 * Every Cypher statement the Neo4j adapter can send is built here and nowhere else (a static test enforces it). Templates
 * are fixed; EVERY value — organization, keys, element ids, frontier / visited sets, limits, properties — is a driver
 * parameter. The only spliced tokens are vertex labels and edge types, which come exclusively from a closed, code-defined
 * vocabulary object (defineGraphVocabulary) and are re-checked against their patterns here before being back-quoted.
 * No statement is variable-length: traversal is one bounded hop per statement (S12-G2 semantics).
 *
 * A statement is an opaque minted object: the session runner executes only objects created by this module, so no client
 * can hand it ad-hoc Cypher.
 */
export interface Neo4jStatement {
  readonly name: string;
  readonly text: string;
}

const MINTED = new WeakSet<Neo4jStatement>();
const BT = String.fromCharCode(96);

function mint(name: string, text: string): Neo4jStatement {
  const statement = Object.freeze({ name, text });
  MINTED.add(statement);
  return statement;
}

export function assertNeo4jStatement(statement: unknown): Neo4jStatement {
  if (typeof statement !== 'object' || statement === null || !MINTED.has(statement as Neo4jStatement)) {
    throw new GraphClientError('invalid_request');
  }
  return statement as Neo4jStatement;
}

function vertexToken(label: GraphVertexLabel): string {
  if (label?.kind !== 'vertex' || !VERTEX_LABEL_PATTERN.test(label.name)) throw new GraphClientError('invalid_request');
  return BT + label.name + BT;
}

function edgeToken(label: GraphEdgeLabel): string {
  if (label?.kind !== 'edge' || !EDGE_LABEL_PATTERN.test(label.name)) throw new GraphClientError('invalid_request');
  return BT + label.name + BT;
}

/** The infrastructure binding node of a dedicated instance (Step 12 metadata — never a domain entity). */
export const NEO4J_BINDING_LABEL = 'OrqentraInstanceBinding';
export const NEO4J_BINDING_SINGLETON = 'orqentra';
export const NEO4J_BINDING_CONSTRAINTS = Object.freeze({
  singleton: 'orq_instance_binding_singleton',
  organization: 'orq_instance_binding_organization',
});
export const neo4jKeyConstraintName = (label: GraphVertexLabel): string => {
  vertexToken(label);
  return 'orq_key_' + label.name;
};

const B = NEO4J_BINDING_LABEL;

export const NEO4J_STATEMENTS = Object.freeze({
  /** run first in EVERY runtime transaction: the organization the instance is bound to (0 or 1 row) */
  binding: mint('binding', 'MATCH (b:' + B + " {singleton: 'orqentra'}) RETURN b.organization_id AS organization_id"),
  ping: mint('ping', 'RETURN 1 AS ok'),
  components: mint('components', 'CALL dbms.components() YIELD name, versions, edition RETURN name, versions, edition'),
  currentUser: mint('currentUser', 'SHOW CURRENT USER YIELD user, roles RETURN user, roles'),
  userPrivileges: mint('userPrivileges', 'SHOW USER PRIVILEGES AS COMMANDS YIELD command RETURN command'),
  rolePrivileges: mint('rolePrivileges', 'SHOW ROLE $role PRIVILEGES AS COMMANDS YIELD command RETURN command'),
  constraints: mint('constraints', 'SHOW CONSTRAINTS YIELD name, type, labelsOrTypes, properties RETURN name, type, labelsOrTypes, properties'),
  ownTransactions: mint('ownTransactions',
    'SHOW TRANSACTIONS YIELD transactionId, currentQueryId, elapsedTime, status ' +
    'RETURN transactionId, elapsedTime.milliseconds AS elapsed_ms, status'),
  /** provisioning: create the binding only if absent; returns whichever organization holds it */
  bind: mint('bind',
    'MERGE (b:' + B + " {singleton: 'orqentra'}) ON CREATE SET b.organization_id = $organization_id " +
    'RETURN b.organization_id AS organization_id'),
  bindingSingletonConstraint: mint('bindingSingletonConstraint',
    'CREATE CONSTRAINT ' + NEO4J_BINDING_CONSTRAINTS.singleton + ' IF NOT EXISTS FOR (b:' + B + ') REQUIRE b.singleton IS UNIQUE'),
  bindingOrganizationConstraint: mint('bindingOrganizationConstraint',
    'CREATE CONSTRAINT ' + NEO4J_BINDING_CONSTRAINTS.organization + ' IF NOT EXISTS FOR (b:' + B + ') REQUIRE b.organization_id IS NOT NULL'),
  createRelationshipType: mint('createRelationshipType', 'CALL db.createRelationshipType($name)'),
  createProperty: mint('createProperty', 'CALL db.createProperty($name)'),
});

/** NODE KEY (organization_id, key) for one vocabulary label: one element per (organization, label, key). */
export function neo4jKeyConstraint(label: GraphVertexLabel): Neo4jStatement {
  return mint('keyConstraint',
    'CREATE CONSTRAINT ' + neo4jKeyConstraintName(label) + ' IF NOT EXISTS FOR (n:' + vertexToken(label) + ') ' +
    'REQUIRE (n.organization_id, n.key) IS NODE KEY');
}

export function neo4jStartVertex(label: GraphVertexLabel): Neo4jStatement {
  return mint('startVertex',
    'MATCH (s:' + vertexToken(label) + ' {organization_id: $organization_id, key: $key}) RETURN elementId(s) AS id');
}

/**
 * ONE bounded hop: neighbours of the frontier over one edge type, in the organization, never already visited (cycles can
 * never re-expand), never the binding node, de-duplicated, ordered (key, label) and limited to the rows still needed.
 */
export function neo4jNeighbors(edge: GraphEdgeLabel, direction: 'outbound' | 'inbound'): Neo4jStatement {
  if (direction !== 'outbound' && direction !== 'inbound') throw new GraphClientError('invalid_request');
  const rel = '[e:' + edgeToken(edge) + ']';
  const pattern = direction === 'outbound' ? '(s)-' + rel + '->(m)' : '(s)<-' + rel + '-(m)';
  return mint('neighbors',
    'MATCH (s) WHERE elementId(s) IN $frontier ' +
    'MATCH ' + pattern + ' ' +
    'WHERE e.organization_id = $organization_id AND m.organization_id = $organization_id ' +
    'AND NOT elementId(m) IN $visited AND NOT m:' + B + ' ' +
    'WITH DISTINCT m ' +
    'RETURN elementId(m) AS id, head(labels(m)) AS label, m.key AS key ' +
    'ORDER BY key, label LIMIT $needed');
}

export function neo4jUpsertVertex(label: GraphVertexLabel): Neo4jStatement {
  return mint('upsertVertex',
    'MERGE (n:' + vertexToken(label) + ' {organization_id: $organization_id, key: $key}) SET n += $properties');
}

export function neo4jUpsertEdge(edge: GraphEdgeLabel, from: GraphVertexLabel, to: GraphVertexLabel): Neo4jStatement {
  return mint('upsertEdge',
    'MATCH (a:' + vertexToken(from) + ' {organization_id: $organization_id, key: $from_key}) ' +
    'MATCH (b:' + vertexToken(to) + ' {organization_id: $organization_id, key: $to_key}) ' +
    'MERGE (a)-[r:' + edgeToken(edge) + ' {organization_id: $organization_id}]->(b) SET r += $properties ' +
    'RETURN count(r) AS written');
}

/** property-name tokens the provisioner pre-creates (the runtime roles cannot create new names). */
export function assertPropertyToken(name: string): string {
  if (!PROPERTY_NAME_PATTERN.test(name)) throw new GraphClientError('invalid_request');
  return name;
}

// ── Authority (system database; operator bootstrap and posture verification only) ─────────────────────────────────

export type Neo4jPrincipalRole = 'orqentra_graph_reader' | 'orqentra_graph_writer' | 'orqentra_graph_provisioner';
const PRINCIPAL_NAMES: readonly string[] = ['orqentra_graph_reader', 'orqentra_graph_writer', 'orqentra_graph_provisioner'];
const G = 'ON GRAPH ' + BT + 'neo4j' + BT;
const D = 'ON DATABASE ' + BT + 'neo4j' + BT;

function principal(name: string): string {
  if (!PRINCIPAL_NAMES.includes(name)) throw new GraphClientError('invalid_request');
  return name;
}

/**
 * THE EXACT PRIVILEGE MODEL, as Neo4j itself prints it (`SHOW ROLE … PRIVILEGES AS COMMANDS`), without the trailing
 * `TO <role>`. Reader: access, read everything, server version, constraint metadata. Writer: the same plus CREATE of the
 * vocabulary's labels / types and SET PROPERTY of their declared properties — no DELETE, label change, token creation,
 * schema, user / role / database authority, nothing on the binding node. Provisioner: constraints, tokens and the binding
 * node only (no data access, no DROP, no user / role management). User / role creation is the bootstrap admin's alone.
 */
export function neo4jPrivilegeModel(role: Neo4jPrincipalRole, vertices: readonly GraphVertexLabel[], edges: readonly GraphEdgeLabel[]): string[] {
  principal(role);
  const common = ['GRANT ACCESS ' + D, 'GRANT EXECUTE PROCEDURE dbms.components ON DBMS'];
  if (role === 'orqentra_graph_provisioner') {
    return [...common,
      'GRANT CREATE CONSTRAINT ' + D, 'GRANT SHOW CONSTRAINT ' + D,
      'GRANT CREATE NEW NODE LABEL ' + D, 'GRANT CREATE NEW RELATIONSHIP TYPE ' + D, 'GRANT CREATE NEW PROPERTY NAME ' + D,
      'GRANT EXECUTE PROCEDURE db.createProperty ON DBMS', 'GRANT EXECUTE PROCEDURE db.createRelationshipType ON DBMS',
      'GRANT MATCH {*} ' + G + ' NODE ' + B, 'GRANT CREATE ' + G + ' NODE ' + B,
      'GRANT SET PROPERTY {organization_id} ' + G + ' NODE ' + B, 'GRANT SET PROPERTY {singleton} ' + G + ' NODE ' + B,
      'GRANT SHOW ROLE ON DBMS', 'GRANT SHOW PRIVILEGE ON DBMS'].sort();
  }
  const read = [...common, 'GRANT MATCH {*} ' + G + ' NODE *', 'GRANT MATCH {*} ' + G + ' RELATIONSHIP *', 'GRANT SHOW CONSTRAINT ' + D];
  if (role === 'orqentra_graph_reader') return read.sort();
  const write: string[] = [];
  for (const v of vertices) {
    const t = vertexToken(v).slice(1, -1);
    write.push('GRANT CREATE ' + G + ' NODE ' + t);
    for (const p of ['key', 'organization_id', ...v.properties]) write.push('GRANT SET PROPERTY {' + assertPropertyToken(p) + '} ' + G + ' NODE ' + t);
  }
  for (const e of edges) {
    const t = edgeToken(e).slice(1, -1);
    write.push('GRANT CREATE ' + G + ' RELATIONSHIP ' + t);
    for (const p of ['organization_id', ...e.properties]) write.push('GRANT SET PROPERTY {' + assertPropertyToken(p) + '} ' + G + ' RELATIONSHIP ' + t);
  }
  return [...read, ...write].sort();
}

/** What PUBLIC keeps on a dedicated Orqentra instance: home-database access only (no LOAD, no procedure / UDF wildcard). */
export const NEO4J_PUBLIC_MODEL: readonly string[] = Object.freeze(['GRANT ACCESS ON HOME DATABASE']);

export const neo4jRoleQualified = (command: string, role: string): string => command + ' TO ' + BT + principal(role) + BT;
export const neo4jPublicQualified = (command: string): string => command + ' TO ' + BT + 'PUBLIC' + BT;

/** admin commands, minted from the model / closed names only */
export const NEO4J_ADMIN = Object.freeze({
  publicHardening: [
    mint('revokePublicProcedures', 'REVOKE GRANT EXECUTE PROCEDURE * ON DBMS FROM PUBLIC'),
    mint('revokePublicFunctions', 'REVOKE GRANT EXECUTE USER DEFINED FUNCTION * ON DBMS FROM PUBLIC'),
    mint('revokePublicLoad', 'REVOKE GRANT LOAD ON ALL DATA FROM PUBLIC'),
  ],
  publicPrivileges: mint('publicPrivileges', 'SHOW ROLE PUBLIC PRIVILEGES AS COMMANDS YIELD command RETURN command'),
  users: mint('users', 'SHOW USERS YIELD user, roles RETURN user, roles'),
});

export function neo4jCreateRole(role: string): Neo4jStatement {
  return mint('createRole', 'CREATE ROLE ' + principal(role) + ' IF NOT EXISTS');
}
export function neo4jCreateUser(user: string): Neo4jStatement {
  return mint('createUser', 'CREATE USER ' + principal(user) + ' IF NOT EXISTS SET PASSWORD $password CHANGE NOT REQUIRED');
}
export function neo4jSetPassword(user: string): Neo4jStatement {
  return mint('setPassword', 'ALTER USER ' + principal(user) + ' SET PASSWORD $password CHANGE NOT REQUIRED');
}
export function neo4jGrantRole(role: string): Neo4jStatement {
  return mint('grantRole', 'GRANT ROLE ' + principal(role) + ' TO ' + principal(role));
}
export function neo4jRevokeRoleFromUser(role: string, user: string): Neo4jStatement {
  if (!/^[A-Za-z][A-Za-z0-9_]{0,63}$/.test(role)) throw new GraphClientError('invalid_request');
  return mint('revokeRole', 'REVOKE ROLE ' + BT + role + BT + ' FROM ' + principal(user));
}
/** apply one model command (GRANT …) to a principal role */
export function neo4jGrantModel(command: string, role: string, model: readonly string[]): Neo4jStatement {
  if (!model.includes(command)) throw new GraphClientError('invalid_request');
  return mint('grantModel', neo4jRoleQualified(command, role));
}
/** revoke a command Neo4j REPORTED for the role (`GRANT … TO r` / `DENY … TO r`) — drift normalization */
export function neo4jRevokeReported(reported: string, role: string): Neo4jStatement {
  const suffix = ' TO ' + BT + principal(role) + BT;
  if (!reported.endsWith(suffix) || !/^(GRANT|DENY) [A-Z]/.test(reported) || /[;]/.test(reported)) throw new GraphClientError('invalid_request');
  return mint('revokeReported', 'REVOKE ' + reported.slice(0, -suffix.length) + ' FROM ' + BT + role + BT);
}
