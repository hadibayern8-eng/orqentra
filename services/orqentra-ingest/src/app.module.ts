import { DynamicModule, Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import type { Pool } from 'pg';
import { KafkaModule } from './kafka/kafka.module';
import { HealthModule } from './health/health.module';
import { EventsModule } from './events/events.module';
import { IngestAuthModule } from './auth/ingest-auth.module';
import type { IngestConfig } from './config/ingest-env';
import { pinoHttpOptions } from './logging/pino-http-options';

/** The validated configuration and the posture-checked binding pool — see bootstrap.ts. */
export interface IngestRuntime {
  readonly config: IngestConfig;
  readonly pool: Pool;
}

/**
 * The application. Item 12 S5a made it require its authentication and binding runtime: it can only be
 * composed through {@link AppModule.forRoot}, from configuration that has already been validated and a pool
 * whose PostgreSQL posture has already been verified. There is no unauthenticated composition.
 */
@Module({})
export class AppModule {
  static forRoot(runtime: IngestRuntime): DynamicModule {
    return {
      module: AppModule,
      imports: [
        LoggerModule.forRoot({ pinoHttp: pinoHttpOptions() }),
        KafkaModule,
        HealthModule,
        IngestAuthModule.register(runtime.config, runtime.pool),
        EventsModule,
      ],
    };
  }
}
