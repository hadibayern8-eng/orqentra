import { assertTrustedOrganizationId, TrustedOrganizationId } from './organization-identity';

/**
 * BUILD ORDER STEP 12, S12-G3 — GRAPH ENGINE SELECTION THROUGH THE AUTHORITATIVE PER-ORGANIZATION ROUTE (D-G4 Option A).
 * NOT MOUNTED.
 *
 * public.organization_graph_routing (V045) is the operational authority for which engine serves an organization;
 * tenant_plans.graph_engine only seeded the initial route and is never a runtime fallback. This module turns one route
 * record into a validated GraphRoute and selects that route's engine client — and nothing else:
 *
 *   route absent                         → route_missing
 *   route for another organization       → route_unauthorized
 *   route not minted by graphRouteFromRecord, or inconsistent with the V045 constraints → route_invalid
 *   engine unknown                       → engine_unsupported
 *   route unprovisioned (not serve-ready) → route_not_ready
 *   engine has no registered adapter      → engine_unavailable   (e.g. neo4j: S12-G4 owns that adapter)
 *
 * There is NO fallback in any direction — never neo4j → AGE, never missing / invalid / not-ready → AGE. A caller cannot
 * name an engine, an endpoint or a graph: it names only a TrustedOrganizationId, and the route decides. The AGE graph
 * namespace stays derived from the organization UUID inside the AGE adapter (D-G2); a route never carries it.
 *
 * The Neo4j binding (endpoint + Vault credential REFERENCE) is validated exactly as V045 constrains it and is carried
 * only inside GraphRoute for a future adapter; it is never logged, never put on the wire, and never a credential.
 */
export const GRAPH_ENGINES = Object.freeze(['age', 'neo4j'] as const);
export type GraphEngine = (typeof GRAPH_ENGINES)[number];

export const GRAPH_ROUTING_STATES = Object.freeze([
  'unprovisioned',
  'ready',
  'target_provisioning',
  'dual_write',
  'rollback_window',
] as const);
export type GraphRoutingState = (typeof GRAPH_ROUTING_STATES)[number];

/** Every state except `unprovisioned` serves graph traffic from the effective engine. */
export const SERVE_READY_STATES: ReadonlySet<GraphRoutingState> = new Set<GraphRoutingState>([
  'ready',
  'target_provisioning',
  'dual_write',
  'rollback_window',
]);

export type GraphRoutingFailureCode =
  | 'route_missing'
  | 'route_invalid'
  | 'route_not_ready'
  | 'engine_unsupported'
  | 'engine_unavailable'
  | 'route_unauthorized';

/** Fixed message; no route value, endpoint or reference is ever carried. */
export class GraphRoutingError extends Error {
  constructor(readonly failure: GraphRoutingFailureCode) {
    super(`Graph routing failed: ${failure}.`);
    this.name = 'GraphRoutingError';
  }
}

export interface Neo4jRouteBinding {
  /** `neo4j+s://<dns name>[:port]` — TLS, no user info, path, query or fragment */
  readonly endpoint: string;
  /** `vault:secret/orqentra/<environment>/organizations/<this organization>/graph/neo4j` — a reference, never a secret */
  readonly credentialReference: string;
}

export interface GraphRoute {
  readonly organizationId: TrustedOrganizationId;
  readonly engine: GraphEngine;
  readonly state: GraphRoutingState;
  /** the engine being provisioned / dual-written (target_provisioning, dual_write only) */
  readonly targetEngine: GraphEngine | null;
  /** the engine retained for rollback (rollback_window only) */
  readonly previousEngine: GraphEngine | null;
  readonly revision: number;
  readonly neo4j: Neo4jRouteBinding | null;
}

/** One organization_graph_routing row as a route store returns it (column names in camelCase). */
export interface GraphRouteRecord {
  readonly organizationId: unknown;
  readonly effectiveEngine: unknown;
  readonly routingState: unknown;
  readonly targetEngine: unknown;
  readonly previousEngine: unknown;
  readonly revision: unknown;
  readonly neo4jUri: unknown;
  readonly neo4jCredentialRef: unknown;
}

/** The route store a routed client reads. `null` = no route row for that organization. */
export interface GraphRouteSource {
  readRoute(organizationId: TrustedOrganizationId): Promise<GraphRouteRecord | null>;
}

// The V045 CHECK patterns (organization_graph_routing_neo4j_uri_check / _neo4j_credential_ref_check), equivalently.
const NEO4J_ENDPOINT =
  /^neo4j[+]s:[/][/][a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?([.][a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)+(:[0-9]{1,5})?$/;
const NEO4J_CREDENTIAL_REFERENCE =
  /^vault:secret[/]orqentra[/][a-z]{1,32}[/]organizations[/][0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}[/]graph[/]neo4j$/;

const isEngine = (v: unknown): v is GraphEngine => typeof v === 'string' && (GRAPH_ENGINES as readonly string[]).includes(v);
const isState = (v: unknown): v is GraphRoutingState =>
  typeof v === 'string' && (GRAPH_ROUTING_STATES as readonly string[]).includes(v);
const optionalEngine = (v: unknown): GraphEngine | null => {
  if (v === null) return null;
  if (!isEngine(v)) throw new GraphRoutingError('engine_unsupported');
  return v;
};

/** Routes minted here, and only these, can be selected: a hand-built or mutated object is refused. */
const MINTED = new WeakSet<GraphRoute>();

/** S12-G4: the production endpoint contract, shared by every Neo4j connection (route-derived or operator). */
export function assertNeo4jEndpoint(value: unknown): string {
  if (typeof value !== 'string' || value.length > 270 || !NEO4J_ENDPOINT.test(value)) throw new GraphRoutingError('route_invalid');
  // stricter than V045 (which admits numeric labels): the host must be a DNS NAME — an IP literal is refused, so the TLS
  // hostname check always runs against a name. A route row holding an IP therefore fails closed here.
  const host = value.slice('neo4j+s://'.length).split(':')[0] as string;
  const tld = host.split('.').pop() as string;
  if (!/^[a-z]/.test(tld)) throw new GraphRoutingError('route_invalid');
  return value;
}

/** S12-G4: only a route minted by graphRouteFromRecord (frozen, validated, unmodified) is usable by an adapter. */
export function assertMintedGraphRoute(route: unknown): GraphRoute {
  if (typeof route !== 'object' || route === null || !MINTED.has(route as GraphRoute)) throw new GraphRoutingError('route_invalid');
  return route as GraphRoute;
}

/**
 * Validates one route record against the V045 contract and the organization the caller trusts. Anything the database
 * would have refused is refused here too; a route that passes is frozen and minted.
 */
export function graphRouteFromRecord(organizationId: TrustedOrganizationId, record: GraphRouteRecord): GraphRoute {
  const org = assertTrustedOrganizationId(organizationId);
  if (record.organizationId !== org) throw new GraphRoutingError('route_unauthorized');
  if (!isState(record.routingState)) throw new GraphRoutingError('route_invalid');
  if (!isEngine(record.effectiveEngine)) throw new GraphRoutingError('engine_unsupported');
  const engine = record.effectiveEngine;
  const state = record.routingState;
  const targetEngine = optionalEngine(record.targetEngine);
  const previousEngine = optionalEngine(record.previousEngine);
  const revision = record.revision;
  if (typeof revision !== 'number' || !Number.isSafeInteger(revision) || revision < 1) throw new GraphRoutingError('route_invalid');

  const migrating = state === 'target_provisioning' || state === 'dual_write';
  if ((targetEngine !== null) !== migrating || targetEngine === engine) throw new GraphRoutingError('route_invalid');
  if ((previousEngine !== null) !== (state === 'rollback_window') || previousEngine === engine) throw new GraphRoutingError('route_invalid');

  const bindingRequired =
    (state !== 'unprovisioned' && engine === 'neo4j') || targetEngine === 'neo4j' || previousEngine === 'neo4j';
  const { neo4jUri, neo4jCredentialRef } = record;
  if ((neo4jUri === null) !== (neo4jCredentialRef === null)) throw new GraphRoutingError('route_invalid');
  if ((neo4jUri !== null) !== bindingRequired) throw new GraphRoutingError('route_invalid');
  let neo4j: Neo4jRouteBinding | null = null;
  if (neo4jUri !== null) {
    if (typeof neo4jUri !== 'string' || neo4jUri.length > 270 || !NEO4J_ENDPOINT.test(neo4jUri)) {
      throw new GraphRoutingError('route_invalid');
    }
    if (typeof neo4jCredentialRef !== 'string' || !NEO4J_CREDENTIAL_REFERENCE.test(neo4jCredentialRef)
        || neo4jCredentialRef.split('/')[4] !== org) {
      throw new GraphRoutingError('route_invalid');
    }
    neo4j = Object.freeze({ endpoint: neo4jUri, credentialReference: neo4jCredentialRef });
  }

  const route: GraphRoute = Object.freeze({ organizationId: org, engine, state, targetEngine, previousEngine, revision, neo4j });
  MINTED.add(route);
  return route;
}

/** The engine adapters a deployment registered. Only `age` exists today; `neo4j` is S12-G4's. */
export type GraphEngineAdapters<TClient> = Readonly<Partial<Record<GraphEngine, TClient>>>;

/**
 * Selects the client of the route's engine. Holds a frozen copy of the adapters it was built with; an adapter is
 * looked up only by the route's own engine.
 */
export class GraphEngineSelector<TClient> {
  private readonly adapters: GraphEngineAdapters<TClient>;

  constructor(adapters: GraphEngineAdapters<TClient>) {
    for (const key of Object.keys(adapters)) {
      if (!isEngine(key)) throw new GraphRoutingError('engine_unsupported');
    }
    this.adapters = Object.freeze({ ...adapters });
  }

  select(organizationId: TrustedOrganizationId, route: GraphRoute | null): TClient {
    const org = assertTrustedOrganizationId(organizationId);
    if (route === null) throw new GraphRoutingError('route_missing');
    if (!MINTED.has(route)) throw new GraphRoutingError('route_invalid');
    if (route.organizationId !== org) throw new GraphRoutingError('route_unauthorized');
    if (!SERVE_READY_STATES.has(route.state)) throw new GraphRoutingError('route_not_ready');
    const adapter = Object.prototype.hasOwnProperty.call(this.adapters, route.engine) ? this.adapters[route.engine] : undefined;
    if (adapter === undefined) throw new GraphRoutingError('engine_unavailable');
    return adapter;
  }
}

/** Reads the organization's route from the authoritative source on every call (no cache) and selects its client. */
export class RoutedGraphClientProvider<TClient> {
  constructor(
    private readonly routes: GraphRouteSource,
    private readonly selector: GraphEngineSelector<TClient>,
  ) {}

  async clientFor(organizationId: TrustedOrganizationId): Promise<TClient> {
    const org = assertTrustedOrganizationId(organizationId);
    const record = await this.routes.readRoute(org);
    return this.selector.select(org, record === null ? null : graphRouteFromRecord(org, record));
  }
}
