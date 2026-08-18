import 'reflect-metadata';
import { AppModule } from '../src/app.module.js';
import { AuthModule } from '../src/auth/auth.module.js';
import { MfaModule } from '../src/mfa/mfa.module.js';
import { RedisModule } from '../src/redis/redis.module.js';
import { AuthController } from '../src/auth/auth.controller.js';
import { MfaController } from '../src/auth/mfa.controller.js';
import { AuthService } from '../src/auth/auth.service.js';
import { MfaAuthService } from '../src/auth/mfa-auth.service.js';
import { MfaService } from '../src/mfa/mfa.service.js';
import { MfaChallengeService } from '../src/mfa/mfa-challenge.service.js';
import { MfaSecretService } from '../src/mfa/mfa-secret.service.js';
import { RecoveryCodeService } from '../src/mfa/recovery-code.service.js';
import { RateLimitService } from '../src/redis/rate-limit.service.js';
import { REDIS_CLIENT } from '../src/redis/redis.constants.js';

/**
 * Static checks on the module graph.
 *
 * <p>
 * These do NOT boot the application — that needs PostgreSQL at V034, Redis and Vault, none of
 * which this session has. What they do prove is the class of failure that is invisible to
 * `tsc` and easy to introduce here: evaluating these modules requires every decorator on every
 * imported class to run, so a circular import that leaves an injection token undefined at
 * decoration time surfaces as a failure to load rather than as a startup error in production.
 * </p>
 *
 * <p>
 * Runtime dependency resolution — that Nest can actually satisfy every constructor against live
 * providers — remains unproven until the service boots.
 * </p>
 */

const metadata = <T>(key: string, target: object): T[] =>
  (Reflect.getMetadata(key, target) as T[] | undefined) ?? [];

describe('module graph', () => {
  it('the injection token survives module evaluation', () => {
    // The failure this guards: RedisModule imports RateLimitService to register it, and
    // RateLimitService needs REDIS_CLIENT for its @Inject. With the token defined in
    // redis.module.ts those two form a cycle, and the decorator would capture undefined.
    expect(typeof REDIS_CLIENT).toBe('symbol');
    expect(REDIS_CLIENT.toString()).toBe('Symbol(REDIS_CLIENT)');
  });

  it('AppModule registers Redis and MFA alongside the existing modules', () => {
    const imports = metadata<object>('imports', AppModule);
    expect(imports).toContain(RedisModule);
    expect(imports).toContain(MfaModule);
    expect(imports).toContain(AuthModule);
  });

  it('AuthModule owns both controllers and the MFA orchestration service', () => {
    expect(metadata<object>('controllers', AuthModule)).toEqual(
      expect.arrayContaining([AuthController, MfaController]),
    );
    expect(metadata<object>('providers', AuthModule)).toEqual(
      expect.arrayContaining([AuthService, MfaAuthService]),
    );
  });

  it('AuthModule imports the MFA primitives it now depends on', () => {
    const imports = metadata<object>('imports', AuthModule);
    expect(imports).toContain(MfaModule);
    expect(imports).toContain(RedisModule);
  });

  it('MfaModule exports every primitive and declares no controller', () => {
    expect(metadata<object>('exports', MfaModule)).toEqual(
      expect.arrayContaining([
        MfaService,
        MfaSecretService,
        MfaChallengeService,
        RecoveryCodeService,
      ]),
    );
    // The direction of the dependency is the point: MfaModule must not reach back into auth, or
    // the graph needs a forwardRef and the cycle becomes load-order-sensitive.
    expect(metadata<object>('controllers', MfaModule)).toHaveLength(0);
    expect(metadata<object>('imports', MfaModule)).not.toContain(AuthModule);
  });

  it('RedisModule provides the rate limiter globally', () => {
    expect(metadata<object>('exports', RedisModule)).toEqual(
      expect.arrayContaining([REDIS_CLIENT, RateLimitService]),
    );
  });
});
