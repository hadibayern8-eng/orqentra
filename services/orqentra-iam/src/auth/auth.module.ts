import { Module } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { JwtModule } from '@nestjs/jwt';
import { PassportModule } from '@nestjs/passport';
import { TypeOrmModule } from '@nestjs/typeorm';
import { AuthService } from './auth.service.js';
import { AuthController } from './auth.controller.js';
import { MfaAuthService } from './mfa-auth.service.js';
import { MfaController } from './mfa.controller.js';
import { JwtStrategy } from './jwt/jwt.strategy.js';
import { JwtAuthGuard } from './guards/jwt-auth.guard.js';
import { RbacGuard } from './guards/rbac.guard.js';
import { UserSessionEntity } from './entities/user-session.entity.js';
import { SessionFamilyRepository } from './repositories/session-family.repository.js';
import { SessionRefreshTokenEntity } from './entities/session-refresh-token.entity.js';
import { UsersModule } from '../users/users.module.js';
import { OrganizationsModule } from '../organizations/organizations.module.js';
import { MembershipsModule } from '../memberships/memberships.module.js';
import { AuditModule } from '../audit/audit.module.js';
import { DatabaseModule } from '../database/database.module.js';
import { MfaModule } from '../mfa/mfa.module.js';
import { RedisModule } from '../redis/redis.module.js';

@Module({
  imports: [
    PassportModule.register({ defaultStrategy: 'jwt' }),

    JwtModule.registerAsync({
      inject: [ConfigService],
      useFactory: (config: ConfigService) => ({
        privateKey: config.getOrThrow<string>('JWT_PRIVATE_KEY').replace(/\\n/g, '\n'),
        publicKey: config.getOrThrow<string>('JWT_PUBLIC_KEY').replace(/\\n/g, '\n'),
        signOptions: {
          algorithm: 'RS256',
          expiresIn: config.get<number>('JWT_EXPIRES_IN', 900),
          // Emitted so orqentra-api can validate the issuer. getOrThrow, not get: an unset
          // issuer must stop the service rather than silently produce tokens the API rejects.
          issuer: config.getOrThrow<string>('JWT_ISSUER'),
        },
      }),
    }),

    TypeOrmModule.forFeature([UserSessionEntity, SessionRefreshTokenEntity]),

    DatabaseModule,
    UsersModule,
    OrganizationsModule,
    MembershipsModule,
    AuditModule,

    // The MFA primitives. This edge runs one way only — MfaModule knows nothing about
    // authentication — which is what keeps the graph acyclic without a forwardRef.
    MfaModule,

    // Redis is @Global, so REDIS_CLIENT and RateLimitService would resolve anyway. Imported
    // explicitly because authentication FAILS CLOSED without it: the dependency is real and
    // should be visible in this module's declaration rather than inherited invisibly.
    RedisModule,
  ],
  controllers: [AuthController, MfaController],
  providers: [
    AuthService,
    MfaAuthService,
    JwtStrategy,
    JwtAuthGuard,
    RbacGuard,
    SessionFamilyRepository,
  ],
  exports: [AuthService, JwtAuthGuard, RbacGuard, JwtModule],
})
export class AuthModule {}
