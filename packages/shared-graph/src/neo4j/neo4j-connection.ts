import neo4j, { type Driver } from 'neo4j-driver';
import { GraphClientError } from '../graph-errors';
import { assertMintedGraphRoute, assertNeo4jEndpoint, GraphRoutingError, SERVE_READY_STATES, type GraphRoute } from '../graph-routing';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';

/**
 * BUILD ORDER STEP 12, S12-G4 — THE ONE PLACE THE NEO4J DRIVER IS CONSTRUCTED. NOT MOUNTED.
 *
 * TLS IS THE CONTRACT. Every connection is `neo4j+s://<dns name>[:port]` (the S12-G3 route / V045 pattern, re-checked
 * here): the driver verifies the server chain against the process's trusted CAs AND the endpoint's DNS name (SNI +
 * hostname check). This module sets no `encrypted`, `trust`, `trustedCertificates`, resolver or any other transport
 * override, and accepts no driver configuration from callers.
 *
 * CREDENTIALS NEVER COME FROM A ROUTE ROW. V045's frozen `neo4j_credential_ref` is a non-secret CREDENTIAL ROOT
 * (`vault:secret/orqentra/<env>/organizations/<org>/graph/neo4j`); the runtime secret references are DERIVED from it by a
 * closed role list — `<root>/reader`, `<root>/writer` — so each runtime service can be given a Vault policy for exactly
 * its own path. A typed Neo4jCredentialProvider resolves a minted reference; the username it returns must be exactly the
 * role's principal (a provider cannot hand a reader the writer's identity). Nothing is logged; no value is retained
 * beyond the driver.
 */
export const NEO4J_DATABASE = 'neo4j';
export const NEO4J_RUNTIME_ROLES = Object.freeze(['reader', 'writer'] as const);
export type Neo4jRuntimeRole = (typeof NEO4J_RUNTIME_ROLES)[number];
export type Neo4jAuthority = Neo4jRuntimeRole | 'provisioner' | 'bootstrap';

/** The Neo4j principals (user = role name) of a dedicated instance. `bootstrap` is the operator's initial admin. */
export const NEO4J_PRINCIPALS = Object.freeze({
  reader: 'orqentra_graph_reader',
  writer: 'orqentra_graph_writer',
  provisioner: 'orqentra_graph_provisioner',
} as const);

export interface Neo4jCredentialReference {
  readonly organizationId: TrustedOrganizationId;
  readonly role: Neo4jRuntimeRole;
  /** `<route credential root>/<role>` — a Vault path, never a secret */
  readonly reference: string;
}

export interface Neo4jCredential {
  readonly username: string;
  readonly password: string;
}

/** Resolves a DERIVED reference (Vault in production; a disposable in-memory map in the S12-G4 proof). */
export interface Neo4jCredentialProvider {
  resolve(reference: Neo4jCredentialReference): Promise<Neo4jCredential>;
}

const MINTED_REFERENCES = new WeakSet<Neo4jCredentialReference>();

/**
 * The runtime credential reference for one role of a SERVING Neo4j route. The root is the route's validated credential
 * reference (organization-bound by V045 and graphRouteFromRecord); the suffix comes only from the closed role list, so no
 * caller can append a path, escape the root or name another organization.
 */
export function deriveNeo4jCredentialReference(route: GraphRoute, role: Neo4jRuntimeRole): Neo4jCredentialReference {
  const r = assertMintedGraphRoute(route);
  if (!(NEO4J_RUNTIME_ROLES as readonly string[]).includes(role)) throw new GraphClientError('invalid_request');
  if (r.engine !== 'neo4j') throw new GraphRoutingError('engine_unavailable');
  if (!SERVE_READY_STATES.has(r.state)) throw new GraphRoutingError('route_not_ready');
  if (r.neo4j === null) throw new GraphRoutingError('route_invalid');
  const reference = Object.freeze({ organizationId: r.organizationId, role, reference: r.neo4j.credentialReference + '/' + role });
  MINTED_REFERENCES.add(reference);
  return reference;
}

export function assertNeo4jCredentialReference(value: unknown): Neo4jCredentialReference {
  if (typeof value !== 'object' || value === null || !MINTED_REFERENCES.has(value as Neo4jCredentialReference)) {
    throw new GraphClientError('invalid_request');
  }
  return value as Neo4jCredentialReference;
}

/** A Bolt INTEGER parameter (a JavaScript number travels as a float; LIMIT and counts need integers). */
export function neo4jInteger(value: number): unknown {
  if (!Number.isSafeInteger(value) || value < 0) throw new GraphClientError('invalid_request');
  return neo4j.int(value);
}

/** Fixed driver configuration: bounded pool and timeouts, no retries (the caller's budget is the bound), no logging. */
const DRIVER_CONFIG = Object.freeze({
  maxConnectionPoolSize: 5,
  connectionAcquisitionTimeout: 3000,
  connectionTimeout: 3000,
  maxTransactionRetryTime: 0,
  disableLosslessIntegers: true,
  userAgent: 'orqentra-shared-graph/s12g4',
});

/**
 * An opaque, authority-tagged connection to ONE dedicated instance. Clients accept only these; the driver never leaves
 * this package's Neo4j modules. A runtime connection is bound to the route's organization.
 */
export class Neo4jGraphConnection {
  private constructor(
    readonly authority: Neo4jAuthority,
    readonly organizationId: TrustedOrganizationId | null,
    /** @internal */ readonly driver: Driver,
  ) {
    Object.freeze(this);
  }

  /** @internal */
  static create(authority: Neo4jAuthority, organizationId: TrustedOrganizationId | null, endpoint: string, credential: Neo4jCredential): Neo4jGraphConnection {
    const url = assertNeo4jEndpoint(endpoint);
    if (typeof credential?.username !== 'string' || typeof credential.password !== 'string' || credential.password.length === 0) {
      throw new GraphClientError('graph_misconfigured');
    }
    const driver = neo4j.driver(url, neo4j.auth.basic(credential.username, credential.password), { ...DRIVER_CONFIG });
    return new Neo4jGraphConnection(authority, organizationId, driver);
  }

  async close(): Promise<void> {
    await this.driver.close().catch(() => undefined);
  }
}

/** A runtime (reader / writer) connection for a serving Neo4j route: derived reference → provider → exact principal. */
export async function connectNeo4jRuntime(
  route: GraphRoute,
  role: Neo4jRuntimeRole,
  credentials: Neo4jCredentialProvider,
): Promise<Neo4jGraphConnection> {
  const reference = deriveNeo4jCredentialReference(route, role);
  let credential: Neo4jCredential;
  try {
    credential = await credentials.resolve(reference);
  } catch {
    throw new GraphClientError('graph_misconfigured');
  }
  if (credential?.username !== NEO4J_PRINCIPALS[role]) throw new GraphClientError('graph_misconfigured');
  return Neo4jGraphConnection.create(role, route.organizationId, (route.neo4j as { endpoint: string }).endpoint, credential);
}

/**
 * An OPERATOR connection (provisioning or bootstrap authority) — never a runtime service. The endpoint passes the same TLS
 * contract; the credential is supplied by the operator path (no route row, no derivation).
 */
export function connectNeo4jOperator(
  authority: 'provisioner' | 'bootstrap',
  endpoint: string,
  credential: Neo4jCredential,
): Neo4jGraphConnection {
  if (authority === 'provisioner' && credential?.username !== NEO4J_PRINCIPALS.provisioner) throw new GraphClientError('graph_misconfigured');
  if (authority !== 'provisioner' && authority !== 'bootstrap') throw new GraphClientError('invalid_request');
  return Neo4jGraphConnection.create(authority, null, endpoint, credential);
}

export function assertConnection(value: unknown, ...allowed: Neo4jAuthority[]): Neo4jGraphConnection {
  if (!(value instanceof Neo4jGraphConnection) || !allowed.includes(value.authority)) throw new GraphClientError('invalid_request');
  return value;
}

/** organization a runtime connection serves; a call for another organization is refused before any engine contact */
export function assertConnectionOrganization(connection: Neo4jGraphConnection, organizationId: TrustedOrganizationId): TrustedOrganizationId {
  const org = assertTrustedOrganizationId(organizationId);
  if (connection.organizationId !== null && connection.organizationId !== org) throw new GraphClientError('tenant_binding_mismatch');
  return org;
}
