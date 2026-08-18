import { Module } from '@nestjs/common';
import { TypeOrmModule } from '@nestjs/typeorm';
import { DatabaseModule } from '../database/database.module.js';
import { UserMfaFactorEntity } from './entities/user-mfa-factor.entity.js';
import { UserMfaRecoveryCodeEntity } from './entities/user-mfa-recovery-code.entity.js';
import { MfaService } from './mfa.service.js';
import { MfaSecretService } from './mfa-secret.service.js';
import { MfaChallengeService } from './mfa-challenge.service.js';
import { RecoveryCodeService } from './recovery-code.service.js';

/**
 * The MFA PRIMITIVES: factor lifecycle, seed custody, recovery codes and the login challenge.
 *
 * <p>
 * Deliberately contains no controller and no dependency on AuthModule. The HTTP surface and the
 * login orchestration live in AuthModule, which imports this one — so the dependency runs in a
 * single direction and no forwardRef is needed. Putting the controller here would invert half of
 * that edge (MfaController needs AuthService to mint sessions) and create a cycle.
 * </p>
 *
 * <p>
 * Redis-backed pieces resolve REDIS_CLIENT from the global RedisModule rather than importing it,
 * so there is exactly one connection for the process.
 * </p>
 */
@Module({
  imports: [
    TypeOrmModule.forFeature([UserMfaFactorEntity, UserMfaRecoveryCodeEntity]),
    DatabaseModule,
  ],
  providers: [MfaService, MfaSecretService, MfaChallengeService, RecoveryCodeService],
  exports: [MfaService, MfaSecretService, MfaChallengeService, RecoveryCodeService],
})
export class MfaModule {}
