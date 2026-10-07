import { Controller, Get, Inject, Optional } from '@nestjs/common';
import { KafkaConsumerService } from '../kafka/kafka.consumer';
import { RedisService } from '../redis/redis.service';
import { PERSISTENT_ENTITY_RESOLVER } from '../entity-mount/entity-mount.module';
import type { PersistentEntityResolver } from '../entity-mount/persistent-entity-resolver';

@Controller('health')
export class HealthController {
  constructor(
    private readonly kafkaConsumer: KafkaConsumerService,
    private readonly redis: RedisService,
    // S13-4: null when the persistent entity registry is disabled (the default) — readiness is then unchanged.
    @Optional() @Inject(PERSISTENT_ENTITY_RESOLVER)
    private readonly persistentResolver: PersistentEntityResolver | null = null,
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
      service: 'orqentra-resolve',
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

    if (this.persistentResolver === null) {
      return {
        status: kafkaConnected && redisConnected ? 'ok' : 'degraded',
        service: 'orqentra-resolve',
        ready: kafkaConnected && redisConnected,
        kafka_connected: kafkaConnected,
        redis_connected: redisConnected,
        // Null when nothing has been processed yet. An idle service is NOT unhealthy -
        // the aggregator treats a live consumer with no backlog as healthy/idle.
        last_processed_at: lastProcessedAt ? lastProcessedAt.toISOString() : null,
      };
    }

    // ENABLED: the registry database was posture-verified at startup (or the service would not exist); this reports
    // the in-process outcome of its latest operation. A boolean only — never a host, user or connection string.
    const registryHealthy = this.persistentResolver.isDatabaseHealthy();
    const ready = kafkaConnected && redisConnected && registryHealthy;
    return {
      status: ready ? 'ok' : 'degraded',
      service: 'orqentra-resolve',
      ready,
      kafka_connected: kafkaConnected,
      redis_connected: redisConnected,
      entity_registry_persistent: true,
      entity_registry_database_healthy: registryHealthy,
      last_processed_at: lastProcessedAt ? lastProcessedAt.toISOString() : null,
    };
  }
}
