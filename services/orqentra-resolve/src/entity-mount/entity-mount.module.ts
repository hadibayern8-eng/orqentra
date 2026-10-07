import { DynamicModule, Global, Inject, Logger, Module, OnApplicationShutdown } from '@nestjs/common';
import type { Pool } from 'pg';
import { PgEntityRegistry } from '../entity-registry/pg-entity-registry';
import { RedisService } from '../redis/redis.service';
import { PersistentEntityResolver, PersistentResolverObservation } from './persistent-entity-resolver';
import { RedisEntityCacheStore } from './redis-entity-cache-store';

/**
 * BUILD ORDER STEP 13, S13-4 — the persistent entity registry, MOUNTED behind the explicit activation gate.
 *
 * Composed only from a runtime bootstrap.ts prepared BEFORE Nest existed:
 *   - DISABLED (the checked-in default): PERSISTENT_ENTITY_RESOLVER is `null`. No pool exists, no PostgreSQL
 *     connection is opened and ResolutionService runs the legacy placeholder path for every event, exactly as before.
 *   - ENABLED: one PersistentEntityResolver over PgEntityRegistry (the accepted S13-3 core) on the posture-checked
 *     orqentra_resolve pool, and the existing RedisService as its non-authoritative cache. The pool ends on shutdown.
 */
export const PERSISTENT_ENTITY_RESOLVER = Symbol('orqentra-resolve.persistent-entity-resolver');
export const ENTITY_REGISTRY_STATUS = Symbol('orqentra-resolve.entity-registry-status');
const REGISTRY_POOL = Symbol('orqentra-resolve.entity-registry-pool');

export type ResolveRuntime =
  | { readonly persistentRegistry: false }
  | { readonly persistentRegistry: true; readonly pool: Pool; readonly entityCacheTtlSec: number };

/** What startup proved. Only a verified enabled runtime is ever composed. */
export interface EntityRegistryStatus {
  readonly enabled: boolean;
  readonly verified: boolean;
}

class RegistryPoolLifecycle implements OnApplicationShutdown {
  constructor(@Inject(REGISTRY_POOL) private readonly pool: Pick<Pool, 'end'>) {}

  async onApplicationShutdown(): Promise<void> {
    await this.pool.end().catch(() => undefined);
  }
}

const cacheLogger = new Logger('EntityRegistryCache');
/** Closed codes only, at debug level: never a key, a name, a digest or an identifier. */
const observeCache = (code: PersistentResolverObservation) => cacheLogger.debug(JSON.stringify({ msg: 'entity cache', code }));

@Global()
@Module({})
export class EntityMountModule {
  static register(runtime: ResolveRuntime): DynamicModule {
    if (!runtime.persistentRegistry) {
      return {
        module: EntityMountModule,
        providers: [
          { provide: PERSISTENT_ENTITY_RESOLVER, useValue: null },
          { provide: ENTITY_REGISTRY_STATUS, useValue: Object.freeze({ enabled: false, verified: false }) },
        ],
        exports: [PERSISTENT_ENTITY_RESOLVER, ENTITY_REGISTRY_STATUS],
      };
    }
    return {
      module: EntityMountModule,
      providers: [
        { provide: REGISTRY_POOL, useValue: runtime.pool },
        {
          provide: PERSISTENT_ENTITY_RESOLVER,
          useFactory: (redis: RedisService) =>
            new PersistentEntityResolver(
              new PgEntityRegistry(runtime.pool),
              new RedisEntityCacheStore(redis),
              runtime.entityCacheTtlSec,
              observeCache,
            ),
          inject: [RedisService],
        },
        { provide: ENTITY_REGISTRY_STATUS, useValue: Object.freeze({ enabled: true, verified: true }) },
        RegistryPoolLifecycle,
      ],
      exports: [PERSISTENT_ENTITY_RESOLVER, ENTITY_REGISTRY_STATUS],
    };
  }
}
