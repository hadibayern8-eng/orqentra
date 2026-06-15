import { Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { KafkaModule } from './kafka/kafka.module';
import { HealthModule } from './health/health.module';
import { EventsModule } from './events/events.module';

@Module({
  imports: [
    LoggerModule.forRoot({
      pinoHttp: {
        level: process.env.LOG_LEVEL ?? 'info',
        // Redact authorization headers from HTTP access logs
        redact: ['req.headers.authorization'],
        serializers: {
          req(req) {
            return { method: req.method, url: req.url, id: req.id };
          },
        },
      },
    }),
    KafkaModule,
    HealthModule,
    EventsModule,
  ],
})
export class AppModule {}
