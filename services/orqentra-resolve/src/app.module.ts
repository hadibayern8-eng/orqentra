import { DynamicModule, Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { RedisModule } from './redis/redis.module';
import { EntityModule } from './entity/entity.module';
import { EntityMountModule, ResolveRuntime } from './entity-mount/entity-mount.module';
import { RoutingModule } from './routing/routing.module';
import { ResolutionModule } from './resolution/resolution.module';
import { KafkaModule } from './kafka/kafka.module';
import { HealthModule } from './health/health.module';

/**
 * The application, composed only through {@link AppModule.forRoot} from a runtime bootstrap.ts prepared (S13-4): the
 * persistent entity registry is mounted only when that runtime enabled and verified it; otherwise its provider is
 * `null` and the legacy entity path runs. Graph routing (S12-G3) always reads the per-organization route through the
 * runtime's posture-checked pool.
 */
@Module({})
export class AppModule {
  static forRoot(runtime: ResolveRuntime): DynamicModule {
    return {
      module: AppModule,
      imports: [
        LoggerModule.forRoot({
          pinoHttp: {
            level: process.env.LOG_LEVEL ?? 'info',
            redact: ['req.headers.authorization'],
            serializers: {
              req(req) {
                return { method: req.method, url: req.url, id: req.id };
              },
            },
          },
        }),
        RedisModule,
        EntityModule,
        EntityMountModule.register(runtime),
        RoutingModule.register(runtime.pool),
        ResolutionModule,
        // KafkaModule last: KafkaConsumerService depends on ResolutionService
        KafkaModule,
        HealthModule,
      ],
    };
  }
}
