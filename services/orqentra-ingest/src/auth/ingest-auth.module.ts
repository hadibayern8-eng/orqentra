import { DynamicModule, Global, Inject, Module, OnApplicationShutdown } from '@nestjs/common';
import type { Pool } from 'pg';
import type { IngestConfig } from '../config/ingest-env';
import { ConnectorBinder } from './connector-binding';
import { PgConnectorBindingLookup } from './pg-connector-binding-lookup';
import { SERVICE_TOKEN_VERIFIER, ServiceTokenGuard } from './service-token.guard';
import { ServiceTokenVerifier } from './service-token-verifier';

/** DI token for the S3b binder composed over the validated pool. */
export const CONNECTOR_BINDER = Symbol('orqentra-ingest.connector-binder');

/** DI token for the binding pool, owned by this module for shutdown. */
export const BINDING_POOL = Symbol('orqentra-ingest.binding-pool');

/** Ends the binding pool when the application closes. */
class BindingPoolLifecycle implements OnApplicationShutdown {
  constructor(@Inject(BINDING_POOL) private readonly pool: Pick<Pool, 'end'>) {}

  async onApplicationShutdown(): Promise<void> {
    await this.pool.end().catch(() => undefined);
  }
}

/**
 * ITEM 12, S5a — S3a and S3b, MOUNTED.
 *
 * Composes the reviewed production classes and adds no security logic of its own: the one
 * {@link ServiceTokenVerifier} built from the validated key and issuer, the {@link ServiceTokenGuard} over it,
 * and one {@link ConnectorBinder} over {@link PgConnectorBindingLookup} over the validated pool. Global so the
 * route-local guard and the controller resolve them; applying the guard is still a per-route decision.
 */
@Global()
@Module({})
export class IngestAuthModule {
  static register(config: IngestConfig, pool: Pool): DynamicModule {
    return {
      module: IngestAuthModule,
      providers: [
        {
          provide: SERVICE_TOKEN_VERIFIER,
          useValue: new ServiceTokenVerifier({ publicKeyPem: config.jwtPublicKeyPem, issuer: config.jwtIssuer }),
        },
        ServiceTokenGuard,
        { provide: BINDING_POOL, useValue: pool },
        { provide: CONNECTOR_BINDER, useValue: new ConnectorBinder(new PgConnectorBindingLookup(pool)) },
        BindingPoolLifecycle,
      ],
      exports: [SERVICE_TOKEN_VERIFIER, ServiceTokenGuard, CONNECTOR_BINDER],
    };
  }
}
