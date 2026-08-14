import { Controller, Get } from '@nestjs/common';
import { NormalizedConsumer } from '../kafka/normalized.consumer';

@Controller('health')
export class HealthController {
  constructor(private readonly normalized: NormalizedConsumer) {}

  /** LIVENESS - process is up and routing. No dependency checks. */
  @Get()
  check() {
    return { status: 'ok', service: 'orqentra-store' };
  }

  /**
   * READINESS - consumed by the platform-health aggregator in orqentra-api.
   * Reports in-process Kafka consumer state and processing progress only: no brokers,
   * credentials, connection strings or event payloads.
   */
  @Get('ready')
  ready() {
    const kafkaConnected = this.normalized.isConnected();
    const lastProcessedAt = this.normalized.getLastProcessedAt();
    return {
      status: kafkaConnected ? 'ok' : 'degraded',
      service: 'orqentra-store',
      ready: kafkaConnected,
      kafka_connected: kafkaConnected,
      // Null until the first normalized event is written. Idle is NOT unhealthy.
      last_processed_at: lastProcessedAt ? lastProcessedAt.toISOString() : null,
    };
  }
}
