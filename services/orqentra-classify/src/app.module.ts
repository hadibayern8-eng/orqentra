import { Module } from '@nestjs/common';
import { LoggerModule } from 'nestjs-pino';
import { ContractModule } from './contract/contract.module';
import { RulesModule } from './rules/rules.module';
import { ClassificationModule } from './classification/classification.module';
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
    ContractModule,
    RulesModule,
    ClassificationModule,
    // KafkaModule last: KafkaConsumerService depends on ClassificationService
    KafkaModule,
    HealthModule,
  ],
})
export class AppModule {}
