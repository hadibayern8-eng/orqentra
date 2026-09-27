import { DynamicModule, Module } from '@nestjs/common';
import { AuthModule } from '../auth.module.js';
import { RedisModule } from '../../redis/redis.module.js';
import { isServicePrincipalConfigured } from '../../config/iam.config.js';
import { ServicePrincipalService } from './service-principal.service.js';
import { ServiceTokenController } from './service-token.controller.js';

/**
 * Registers the service-token surface ONLY when a service principal is configured.
 *
 * <h3>Why a DynamicModule and not a guard or a flag</h3>
 * <p>
 * When disabled, the controller class never enters module metadata, so Nest's router never maps
 * the path and an unconfigured deployment answers the ordinary 404 for an unknown route —
 * indistinguishable from any other path that does not exist. A mapped-but-disabled route would
 * still be a probeable surface that confirms the feature exists, and a runtime 503 would confirm
 * it is merely switched off. Neither is acceptable for an endpoint whose whole purpose is minting
 * platform-wide tenant tokens.
 * </p>
 *
 * <h3>Boot order — when this decision actually runs</h3>
 * <p>
 * register() is evaluated while app.module.ts is being loaded, which in this CommonJS build is the
 * hoisted require at the top of main.ts — BEFORE bootstrap() calls loadIamEnv(). That is safe, and
 * the reasons are structural rather than incidental:
 * </p>
 * <ul>
 *   <li>NO .env FILE EXISTS in this repository, so ConfigModule (ignoreEnvFile: false) has nothing
 *       to load and never mutates process.env. What register() reads is what loadIamEnv() reads.</li>
 *   <li>loadIamEnv() itself parses raw process.env before NestFactory.create, and IAM already
 *       cannot start unless JWT_PRIVATE_KEY, JWT_ISSUER, POSTGRES_* and the Vault variables are
 *       real environment variables set by the launcher before node starts. The same environment is
 *       therefore fully populated at module-evaluation time.</li>
 *   <li>Both this decision and the boot validator call ONE predicate,
 *       {@link isServicePrincipalConfigured}, so they cannot drift into disagreeing.</li>
 * </ul>
 *
 * <p>
 * A PARTIAL configuration never reaches a served route whatever this decides: loadIamEnv() rejects
 * it in bootstrap(), and the process exits before it listens.
 * </p>
 *
 * <p>
 * This function must stay SIDE-EFFECT FREE and must never throw. module-graph.spec.ts imports
 * AppModule statically with no environment set at all; a throwing register() would break that
 * proof and, worse, would make the module graph un-inspectable without full production secrets.
 * </p>
 */
@Module({})
export class ServicePrincipalModule {
  static register(env: NodeJS.ProcessEnv = process.env): DynamicModule {
    if (!isServicePrincipalConfigured(env)) {
      return { module: ServicePrincipalModule };
    }

    return {
      module: ServicePrincipalModule,
      // AuthModule exports JwtModule, so the token is signed by the SAME JwtService, the same
      // private key and the same issuer as every human token. One key custody, not two.
      imports: [AuthModule, RedisModule],
      controllers: [ServiceTokenController],
      providers: [ServicePrincipalService],
    };
  }
}
