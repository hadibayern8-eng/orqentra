import { Injectable, Logger } from '@nestjs/common';
import { RedisService } from '../redis/redis.service';

export interface RoutingConfig {
  graph_engine: 'age' | 'neo4j';
  kafka_topic_mode: 'priority' | 'bulk';
}

const DEFAULT_ROUTING_CONFIG: RoutingConfig = {
  graph_engine: 'age',
  kafka_topic_mode: 'bulk',
};

@Injectable()
export class RoutingConfigService {
  private readonly logger = new Logger(RoutingConfigService.name);
  private readonly cacheTtlSec = 60;

  constructor(private readonly redis: RedisService) {}

  /**
   * Look up the routing configuration for an organization.
   * 1. Redis cache lookup
   * 2. PostgreSQL fallback (placeholder — returns default until wired)
   *
   * Organization isolation: cache key always includes organization_id.
   */
  async lookup(organizationId: string): Promise<RoutingConfig> {
    const cacheKey = `routing:${organizationId}`;

    const cached = await this.redis.get(cacheKey);
    if (cached) {
      return JSON.parse(cached) as RoutingConfig;
    }

    // Placeholder: returns default config until PostgreSQL is wired.
    // Production query: SELECT graph_engine, kafka_topic_mode
    // FROM organization_routing_config WHERE organization_id = $1
    const config = await this.queryPostgres(organizationId);

    await this.redis.set(cacheKey, JSON.stringify(config), this.cacheTtlSec);

    this.logger.log(
      JSON.stringify({
        msg: 'Routing config resolved',
        organization_id: organizationId,
        graph_engine: config.graph_engine,
        kafka_topic_mode: config.kafka_topic_mode,
      }),
    );

    return config;
  }

  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  private async queryPostgres(_organizationId: string): Promise<RoutingConfig> {
    // Placeholder: returns the default config for all orgs until wired.
    return { ...DEFAULT_ROUTING_CONFIG };
  }
}
