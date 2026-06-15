import { Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { HealthModule } from './health/health.module';
import { StoreModule } from './store/store.module';
import { KafkaModule } from './kafka/kafka.module';

@Module({
  imports: [
    LoggerModule.forRoot({ pinoHttp: { level: process.env.LOG_LEVEL ?? 'info' } }),
    HealthModule,
    StoreModule,
    KafkaModule,
  ],
})
export class AppModule {}
