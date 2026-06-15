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

  async onModuleDestroy(): Promise<void> {
    await this.client.quit();
  }

  /**
   * Attempt to set key with NX (only if not exists) and EX ttlSec.
   * Returns true  → key was newly set (event is new, proceed).
   * Returns false → key already existed (event is a duplicate, skip).
   */
  async setNxEx(key: string, ttlSec: number): Promise<boolean> {
    const result = await this.client.set(key, '1', 'EX', ttlSec, 'NX');
    return result === 'OK';
  }
}
