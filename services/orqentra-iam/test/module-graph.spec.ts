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
import { ServicePrincipalModule } from '../src/auth/service-principal/service-principal.module.js';
import { ServicePrincipalService } from '../src/auth/service-principal/service-principal.service.js';
import { ServiceTokenController } from '../src/auth/service-principal/service-token.controller.js';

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

  // ── Conditional registration of the service-token surface ─────────────────
  //
  // register() runs during MODULE EVALUATION — the hoisted require of app.module.js at the top of
  // main.ts, before bootstrap() calls loadIamEnv(). Three properties make that safe, and the first
  // two are asserted here because they are the ones a future change could silently break.
  describe('ServicePrincipalModule.register()', () => {
    const CLIENT_ID = 'orqentra-api-connector-dispatch';
    const HASH = '$argon2id$v=19$m=65536,t=3,p=1$c2FsdHNhbHQ$aGFzaGhhc2g';

    const enabledEnv = {
      SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID,
      SERVICE_PRINCIPAL_SECRET_HASH: HASH,
    } as NodeJS.ProcessEnv;

    it('contributes NO controller when the principal is unconfigured', () => {
      const dynamic = ServicePrincipalModule.register({} as NodeJS.ProcessEnv);

      // Not "an empty array of controllers that is later filtered" and not "a controller that
      // refuses at runtime": the class never enters module metadata, so Nest's router never maps
      // the path and the route answers an ordinary 404 with nothing to probe.
      expect(dynamic.controllers ?? []).toHaveLength(0);
      expect(dynamic.providers ?? []).toHaveLength(0);
      expect(dynamic.imports ?? []).toHaveLength(0);
    });

    it('contributes the controller and its service when fully configured', () => {
      const dynamic = ServicePrincipalModule.register(enabledEnv);

      expect(dynamic.controllers).toContain(ServiceTokenController);
      expect(dynamic.providers).toContain(ServicePrincipalService);
    });

    it.each([
      ['client id only', { SERVICE_PRINCIPAL_CLIENT_ID: CLIENT_ID }],
      ['hash only', { SERVICE_PRINCIPAL_SECRET_HASH: HASH }],
    ])('contributes nothing for a partial configuration — %s', (_label, env) => {
      // The process still refuses to boot: loadIamEnv() rejects a partial principal in
      // bootstrap(). This asserts the module never compensates by half-enabling the route.
      const dynamic = ServicePrincipalModule.register(env as NodeJS.ProcessEnv);
      expect(dynamic.controllers ?? []).toHaveLength(0);
    });

    it('is side-effect free and never throws on an empty environment', () => {
      // module-graph.spec.ts imports AppModule statically with NO environment set at all. A
      // throwing register() would break that and, worse, would make the module graph
      // un-inspectable without production secrets.
      expect(() => ServicePrincipalModule.register({} as NodeJS.ProcessEnv)).not.toThrow();
    });

    it('signs through AuthModule rather than registering a second JwtModule', () => {
      // One key custody. A second JwtModule registration would mean a second place holding
      // JWT_PRIVATE_KEY and a second issuer configuration to keep in step.
      const dynamic = ServicePrincipalModule.register(enabledEnv);
      expect(dynamic.imports).toContain(AuthModule);
    });

    it('is wired into AppModule', () => {
      // A DynamicModule appears in metadata as { module, ... }, not as the class itself.
      const imports = metadata<{ module?: unknown }>('imports', AppModule);
      expect(imports.some((i) => i?.module === ServicePrincipalModule)).toBe(true);
    });
  });
});
