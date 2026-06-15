import { Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { KafkaModule } from './kafka/kafka.module';
import { RedisModule } from './redis/redis.module';
import { ConnectorModule } from './connector/connector.module';
import { HealthModule } from './health/health.module';
import { ValidationModule } from './validation/validation.module';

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
    ConnectorModule,
    ValidationModule,
    KafkaModule,
    HealthModule,
  ],
})
export class AppModule {}
