import { Inject, Injectable } from '@nestjs/common';
import { GRAPH_ROUTE_READER, GraphEngine, GraphRouteReader } from './graph-route';

/** The existing routing_config wire shape on orqentra.pipeline.resolved — unchanged by S12-G3. */
export interface RoutingConfig {
  graph_engine: GraphEngine;
  kafka_topic_mode: 'priority' | 'bulk';
}

/**
 * kafka_topic_mode is NOT graph routing and has no authority yet: it keeps its pre-S12-G3 placeholder value. Only
 * graph_engine comes from the per-organization route.
 */
const KAFKA_TOPIC_MODE: RoutingConfig['kafka_topic_mode'] = 'bulk';

@Injectable()
export class RoutingConfigService {
  constructor(@Inject(GRAPH_ROUTE_READER) private readonly routes: GraphRouteReader) {}

  /**
   * BUILD ORDER STEP 12, S12-G3 — the routing configuration for one VERIFIED organization, from the authoritative
   * per-organization graph route (PostgreSQL, read on every call; no cache). There is no default engine: a missing,
   * invalid, unsupported or unprovisioned route throws GraphRoutingError, and the caller publishes nothing.
   */
  async lookup(organizationId: string): Promise<RoutingConfig> {
    const route = await this.routes.readServingRoute(organizationId);
    return { graph_engine: route.engine, kafka_topic_mode: KAFKA_TOPIC_MODE };
  }
}
