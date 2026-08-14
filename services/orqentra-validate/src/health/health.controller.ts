import { Controller, Get } from '@nestjs/common';
import { KafkaConsumerService } from '../kafka/kafka.consumer';
import { RedisService } from '../redis/redis.service';

@Controller('health')
export class HealthController {
  constructor(
    private readonly kafkaConsumer: KafkaConsumerService,
    private readonly redis: RedisService,
  ) {}

  /**
   * LIVENESS - the process is up and routing. Deliberately performs no dependency
   * checks so an orchestrator never restarts a healthy service because Kafka or Redis
   * is temporarily unavailable.
   */
  @Get()
  check() {
    return {
      status: 'ok',
      service: 'orqentra-validate',
      timestamp: new Date().toISOString(),
    };
  }

  /**
   * READINESS - consumed by the platform-health aggregator in orqentra-api.
   *
   * Reports connection state this service already maintains in-process, so the endpoint
   * stays cheap and makes no dependency call per request. Exposes only safe operational
   * fields: no brokers, credentials, connection strings, or event payloads.
   */
  @Get('ready')
  ready() {
    const kafkaConnected = this.kafkaConsumer.isConnected();
    const redisConnected = this.redis.isConnected();
    const lastProcessedAt = this.kafkaConsumer.getLastProcessedAt();

    return {
      status: kafkaConnected && redisConnected ? 'ok' : 'degraded',
      service: 'orqentra-validate',
      ready: kafkaConnected && redisConnected,
      kafka_connected: kafkaConnected,
      redis_connected: redisConnected,
      // Null when nothing has been processed yet. An idle service is NOT unhealthy -
      // the aggregator treats a live consumer with no backlog as healthy/idle.
      last_processed_at: lastProcessedAt ? lastProcessedAt.toISOString() : null,
    };
  }
}
