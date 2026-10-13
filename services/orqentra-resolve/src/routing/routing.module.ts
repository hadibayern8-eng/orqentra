import { DynamicModule, Global, Inject, Module, OnApplicationShutdown } from '@nestjs/common';
import type { Pool } from 'pg';
import { GRAPH_ROUTE_READER } from './graph-route';
import { PgGraphRouteReader } from './pg-graph-route-reader';
import { RoutingConfigService } from './routing-config.service';

const RESOLVE_POOL = Symbol('orqentra-resolve.database-pool');

/** The one orqentra_resolve pool (routing always; the entity registry when enabled) ends on shutdown. */
class ResolvePoolLifecycle implements OnApplicationShutdown {
  constructor(@Inject(RESOLVE_POOL) private readonly pool: Pick<Pool, 'end'>) {}

  async onApplicationShutdown(): Promise<void> {
    await this.pool.end().catch(() => undefined);
  }
}

/**
 * BUILD ORDER STEP 12, S12-G3 — graph routing over the posture-checked orqentra_resolve pool prepared by bootstrap.ts.
 * The route is read from PostgreSQL on every lookup; there is no routing cache (a stale engine choice cannot survive a
 * future cutover) and no Redis dependency.
 */
@Global()
@Module({})
export class RoutingModule {
  static register(pool: Pool): DynamicModule {
    return {
      module: RoutingModule,
      providers: [
        { provide: RESOLVE_POOL, useValue: pool },
        { provide: GRAPH_ROUTE_READER, useFactory: () => new PgGraphRouteReader(pool) },
        RoutingConfigService,
        ResolvePoolLifecycle,
      ],
      exports: [RoutingConfigService],
    };
  }
}
