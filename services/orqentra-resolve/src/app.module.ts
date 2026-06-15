import { Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { RedisModule } from './redis/redis.module';
import { EntityModule } from './entity/entity.module';
import { RoutingModule } from './routing/routing.module';
import { ResolutionModule } from './resolution/resolution.module';
import { KafkaModule } from './kafka/kafka.module';
import { HealthModule } from './health/health.module';

@Module({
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
    RoutingModule,
    ResolutionModule,
    // KafkaModule last: KafkaConsumerService depends on ResolutionService
    KafkaModule,
    HealthModule,
  ],
})
export class AppModule {}
