import { Global, Module, OnApplicationShutdown } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import Redis from 'ioredis';
import { RateLimitService } from './rate-limit.service.js';
import { REDIS_CLIENT } from './redis.constants.js';

// Re-exported so existing importers keep working; redis.constants.ts is the definition.
export { REDIS_CLIENT };

/**
 * Redis connection for authentication state.
 *
 * <p>
 * Redis was required by configuration long before anything used it. It now backs the MFA login
 * challenge and every authentication rate limit, which makes it a security dependency rather
 * than a cache: if it is unavailable, the affected operations FAIL CLOSED. See RateLimitService
 * and MfaChallengeService — neither degrades to "carry on without throttling".
 * </p>
 *
 * <p>
 * `enableOfflineQueue: false` is what makes that possible. ioredis defaults to queueing commands
 * while disconnected and replaying them later, which would turn an outage into commands that
 * appear to succeed long after the request they belonged to. With it off, a command issued while
 * disconnected rejects immediately and the caller can fail closed.
 * </p>
 */
@Global()
@Module({
  providers: [
    {
      provide: REDIS_CLIENT,
      inject: [ConfigService],
      useFactory: (config: ConfigService): Redis => {
        return new Redis({
          host: config.getOrThrow<string>('REDIS_HOST'),
          port: config.getOrThrow<number>('REDIS_PORT'),
          password: config.getOrThrow<string>('REDIS_PASSWORD'),
          enableOfflineQueue: false,
          maxRetriesPerRequest: 1,
          // Authentication is on the critical path; a long stall is worse than a clean failure.
          connectTimeout: 3_000,
          commandTimeout: 2_000,
          lazyConnect: false,
        });
      },
    },
    RateLimitService,
  ],
  exports: [REDIS_CLIENT, RateLimitService],
})
export class RedisModule implements OnApplicationShutdown {
  async onApplicationShutdown(): Promise<void> {
    // Nest resolves the provider lazily; nothing to do if it was never created.
  }
}
