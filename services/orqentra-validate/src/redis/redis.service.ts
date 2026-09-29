import { Injectable, Logger, OnModuleDestroy, OnModuleInit } from '@nestjs/common';
import Redis from 'ioredis';

@Injectable()
export class RedisService implements OnModuleInit, OnModuleDestroy {
  private readonly logger = new Logger(RedisService.name);
  private client: Redis;

  onModuleInit(): void {
    this.client = new Redis({
      host: process.env.REDIS_HOST ?? 'localhost',
      port: parseInt(process.env.REDIS_PORT ?? '6379', 10),
      password: process.env.REDIS_PASSWORD || undefined,
      lazyConnect: false,
    });

    this.client.on('error', (err) => {
      this.logger.error(JSON.stringify({ msg: 'Redis client error', error: err.message }));
    });
  }

  /**
   * Real connection state from the ioredis client. 'ready' means the connection is
   * established and authenticated - anything else is reported as not connected, so an
   * unprobed or failed Redis is never presented as healthy.
   */
  isConnected(): boolean {
    return this.client?.status === 'ready';
  }

  async onModuleDestroy(): Promise<void> {
    await this.client.quit();
  }

  /**
   * True when the dedup key is present, i.e. an event with this idempotency key has
   * ALREADY been handed off downstream. A Redis failure rejects; it is never read as
   * "absent", so an outage stalls the partition instead of publishing blind.
   */
  async exists(key: string): Promise<boolean> {
    return (await this.client.exists(key)) === 1;
  }

  /**
   * Records a COMPLETED downstream handoff: a plain `SET key 1 EX ttl`, deliberately
   * without NX. It is called only after the Kafka publish has succeeded, so the key never
   * exists for an event that did not reach its next durable destination - claiming it
   * before the publish is what used to turn a failed publish into a silently skipped
   * "duplicate" on redelivery.
   */
  async markProcessed(key: string, ttlSec: number): Promise<void> {
    await this.client.set(key, '1', 'EX', ttlSec);
  }
}
