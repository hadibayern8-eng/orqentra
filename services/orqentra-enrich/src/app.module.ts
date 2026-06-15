import { Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { EnrichModule } from './enrich/enrich.module';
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
    EnrichModule,
    // KafkaModule last: KafkaConsumerService depends on EnrichService
    KafkaModule,
    HealthModule,
  ],
})
export class AppModule {}
