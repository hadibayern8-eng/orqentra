import { DynamicModule, Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { KafkaModule } from './kafka/kafka.module';
import { RedisModule } from './redis/redis.module';
import { ContractDatabaseModule, ValidateRuntime } from './database/contract-database.module';
import { HealthModule } from './health/health.module';
import { ValidationModule } from './validation/validation.module';

/**
 * The application. Runtime event-type enforcement (E3) made it require its contract database: it can only be
 * composed through {@link AppModule.forRoot}, from a runtime whose configuration was validated and whose PostgreSQL
 * posture was verified (bootstrap.ts). There is no composition without the contract lookup.
 */
@Module({})
export class AppModule {
  static forRoot(runtime: ValidateRuntime): DynamicModule {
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
        ContractDatabaseModule.register(runtime),
        ValidationModule,
        KafkaModule,
        HealthModule,
      ],
    };
  }
}
