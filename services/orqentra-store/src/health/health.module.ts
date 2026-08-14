import { Module } from '@nestjs/common';
import { HealthController } from './health.controller';
import { KafkaModule } from '../kafka/kafka.module';

/**
 * Unlike the other pipeline services, orqentra-store's KafkaModule is NOT @Global,
 * so exporting NormalizedConsumer is not sufficient - HealthModule must import the
 * module explicitly for /health/ready to resolve the consumer's connection state.
 */
@Module({
  imports: [KafkaModule],
  controllers: [HealthController],
})
export class HealthModule {}
