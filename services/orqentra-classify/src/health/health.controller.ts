import { Controller, Get } from '@nestjs/common';
import { KafkaConsumerService } from '../kafka/kafka.consumer';

@Controller('health')
export class HealthController {
  constructor(private readonly kafkaConsumer: KafkaConsumerService) {}

  /**
   * LIVENESS - the process is up and routing. No dependency checks, so an
   * orchestrator never restarts a healthy service because Kafka is briefly down.
   */
  @Get()
  check() {
    return { status: 'ok', service: 'orqentra-classify', timestamp: new Date().toISOString() };
  }

  /**
   * READINESS - consumed by the platform-health aggregator in orqentra-api.
   * Reports in-process connection state only: no brokers, credentials, connection
   * strings or event payloads.
   */
  @Get('ready')
  ready() {
    const kafkaConnected = this.kafkaConsumer.isConnected();
    const lastProcessedAt = this.kafkaConsumer.getLastProcessedAt();
    return {
      status: kafkaConnected ? 'ok' : 'degraded',
      service: 'orqentra-classify',
      ready: kafkaConnected,
      kafka_connected: kafkaConnected,
      // Null until something is processed. Idle is NOT unhealthy.
      last_processed_at: lastProcessedAt ? lastProcessedAt.toISOString() : null,
    };
  }
}
