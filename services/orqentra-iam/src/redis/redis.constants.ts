/**
 * The Redis connection's injection token.
 *
 * <p>
 * Lives in its own file rather than alongside the module that provides it, to keep the import
 * graph acyclic. RedisModule must import RateLimitService to register it as a provider, and
 * RateLimitService needs this token for its `@Inject`. If the token lived in redis.module.ts those
 * two would import each other, and under the CommonJS emit used here that is not merely untidy: a
 * decorator is evaluated while the class is being defined, so whichever file loaded second would
 * read the token as `undefined` from a half-initialised module and Nest would fail to resolve the
 * dependency — at startup, with a message pointing at the wrong place.
 * </p>
 */
export const REDIS_CLIENT = Symbol('REDIS_CLIENT');
