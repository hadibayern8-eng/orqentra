/**
 * BUILD ORDER STEP 12, S12-G3 — the resolver's view of the per-organization graph route (D-G4 Option A, V045).
 *
 * public.organization_graph_routing is the OPERATIONAL authority for which graph engine serves an organization;
 * tenant_plans.graph_engine only seeded the initial route and is never consulted at runtime. The resolver reads three
 * columns (organization_id, effective_engine, routing_state — its whole grant) and emits exactly one fact downstream:
 * the serving engine, as routing_config.graph_engine. Never the Neo4j endpoint, the Vault credential reference, the
 * target / previous engine or the revision.
 *
 * FAIL CLOSED. A missing, invalid, unsupported or unprovisioned route THROWS GraphRoutingError. There is no default
 * engine and no fallback to the plan: an event whose route cannot be proven is never published as resolved.
 */

/** The engines V045 admits (organization_graph_routing_effective_engine_check). Nothing else is an engine. */
export const GRAPH_ENGINES = Object.freeze(['age', 'neo4j'] as const);
export type GraphEngine = (typeof GRAPH_ENGINES)[number];

/** The V045 routing_state vocabulary (organization_graph_routing_state_check), in lifecycle order. */
export const GRAPH_ROUTING_STATES = Object.freeze([
  'unprovisioned',
  'ready',
  'target_provisioning',
  'dual_write',
  'rollback_window',
] as const);
export type GraphRoutingState = (typeof GRAPH_ROUTING_STATES)[number];

/** The states in which effective_engine serves graph traffic. `unprovisioned` is the only one that does not. */
export const SERVE_READY_STATES: ReadonlySet<GraphRoutingState> = new Set<GraphRoutingState>([
  'ready',
  'target_provisioning',
  'dual_write',
  'rollback_window',
]);

export type GraphRoutingFailureCode =
  /** the organization has no route row (visible under its own tenant context) */
  | 'route_missing'
  /** the row's shape or routing_state is not the V045 contract */
  | 'route_invalid'
  /** the route exists but is unprovisioned: its engine serves nothing yet */
  | 'route_not_ready'
  /** effective_engine is not an engine this code knows */
  | 'engine_unsupported'
  /** the organization id is not canonical, the tenant context did not echo, the row named another organization, or
   *  the database refused the read (SQLSTATE 42501) */
  | 'route_unauthorized'
  /** the route store could not be reached or the read transaction failed */
  | 'route_store_unavailable';

const SQLSTATE = /^[0-9A-Z]{5}$/;

/**
 * The one routing failure type. Fixed message: no driver text, no row value, no endpoint and no Vault reference is
 * carried — only the closed code and, for a server error, its five-character SQLSTATE.
 */
export class GraphRoutingError extends Error {
  readonly sqlState: string | null;

  constructor(
    readonly failure: GraphRoutingFailureCode,
    cause?: unknown,
  ) {
    super(`Graph routing failed: ${failure}.`);
    this.name = 'GraphRoutingError';
    const code = (cause as { code?: unknown } | null | undefined)?.code;
    this.sqlState = typeof code === 'string' && SQLSTATE.test(code) ? code : null;
  }
}

/** A route proven serve-ready for exactly one organization: the only routing fact the resolver passes on. */
export interface ServingGraphRoute {
  readonly organizationId: string;
  readonly engine: GraphEngine;
}

const isEngine = (value: unknown): value is GraphEngine =>
  typeof value === 'string' && (GRAPH_ENGINES as readonly string[]).includes(value);
const isState = (value: unknown): value is GraphRoutingState =>
  typeof value === 'string' && (GRAPH_ROUTING_STATES as readonly string[]).includes(value);

/**
 * Validates the rows the route read returned for `organizationId` and yields the serving route, or throws. Pure: the
 * whole fail-closed decision is here, so it is tested without a database.
 */
export function servingRouteFromRows(organizationId: string, rows: ReadonlyArray<Record<string, unknown>>): ServingGraphRoute {
  if (rows.length === 0) throw new GraphRoutingError('route_missing');
  if (rows.length !== 1) throw new GraphRoutingError('route_invalid');
  const [row] = rows;
  if (row.organization_id !== organizationId) throw new GraphRoutingError('route_unauthorized');
  if (!isState(row.routing_state)) throw new GraphRoutingError('route_invalid');
  if (!isEngine(row.effective_engine)) throw new GraphRoutingError('engine_unsupported');
  if (!SERVE_READY_STATES.has(row.routing_state)) throw new GraphRoutingError('route_not_ready');
  return Object.freeze({ organizationId, engine: row.effective_engine });
}

/** The route source the resolver depends on. Production: PgGraphRouteReader over the orqentra_resolve pool. */
export interface GraphRouteReader {
  readServingRoute(organizationId: string): Promise<ServingGraphRoute>;
}

export const GRAPH_ROUTE_READER = Symbol('orqentra-resolve.graph-route-reader');
