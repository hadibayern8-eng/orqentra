import { Controller, Get } from '@nestjs/common';
import { KafkaProducerService } from '../kafka/kafka.producer';

@Controller('health')
export class HealthController {
  constructor(private readonly producer: KafkaProducerService) {}

  /** LIVENESS - process is up and routing. No dependency checks. */
  @Get()
  check() {
    return {
      status: 'ok',
      service: 'orqentra-ingest',
      timestamp: new Date().toISOString(),
    };
  }

  /**
   * READINESS - consumed by the platform-health aggregator in orqentra-api.
   *
   * orqentra-ingest is an HTTP PRODUCER: it has no Kafka consumer group, so it
   * deliberately reports NO consumer_group, NO active_members and NO lag. Reporting
   * zeros there would be a fabrication; the aggregator renders them as not-applicable.
   */
  @Get('ready')
  ready() {
    const producerConnected = this.producer.isConnected();
    const lastAcceptedAt = this.producer.getLastAcceptedAt();
    return {
      status: producerConnected ? 'ok' : 'degraded',
      service: 'orqentra-ingest',
      ready: producerConnected,
      kafka_connected: producerConnected,
      // Last event accepted over HTTP and published. Null until the first one.
      last_processed_at: lastAcceptedAt ? lastAcceptedAt.toISOString() : null,
    };
  }
}
