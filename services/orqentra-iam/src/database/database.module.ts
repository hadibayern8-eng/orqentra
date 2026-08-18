import { Module } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { TypeOrmModule } from '@nestjs/typeorm';
import { OrganizationEntity } from '../organizations/entities/organization.entity.js';
import { UserEntity } from '../users/entities/user.entity.js';
import { UserSessionEntity } from '../auth/entities/user-session.entity.js';
import { SessionRefreshTokenEntity } from '../auth/entities/session-refresh-token.entity.js';
import { AuditLogEntity } from '../audit/audit-log.entity.js';
import { OrganizationMembershipEntity } from '../memberships/entities/organization-membership.entity.js';
import { UserMfaFactorEntity } from '../mfa/entities/user-mfa-factor.entity.js';
import { UserMfaRecoveryCodeEntity } from '../mfa/entities/user-mfa-recovery-code.entity.js';
import { TenantContext } from './tenant-context.js';

/**
 * TypeORM connection to PostgreSQL.
 *
 * - synchronize: false — Flyway owns schema; TypeORM never modifies tables.
 * - ssl: enabled in production; disabled in development/test.
 * - Entities are registered here so TypeORM resolves the connection for all
 *   modules that import TypeOrmModule.forFeature([...]).
 */
@Module({
  imports: [
    TypeOrmModule.forRootAsync({
      inject: [ConfigService],
      useFactory: (config: ConfigService) => {
        const nodeEnv = config.get<string>('NODE_ENV', 'development');
        const isProduction = nodeEnv === 'production';

        return {
          type: 'postgres',
          host: config.getOrThrow<string>('POSTGRES_HOST'),
          port: config.getOrThrow<number>('POSTGRES_PORT'),
          database: config.getOrThrow<string>('POSTGRES_DB'),
          username: config.getOrThrow<string>('POSTGRES_USER'),
          password: config.getOrThrow<string>('POSTGRES_PASSWORD'),
          // TypeORM resolves metadata from THIS list; forFeature() only wires injection. An
          // entity missing here fails at query time with "No metadata found", not at startup.
          //
          // The two MFA entities are registered even though their tables arrive with V034:
          // synchronize is false, so TypeORM never inspects or creates them at boot, and the
          // service starts normally against a database still at V033. Only a query that actually
          // touches MFA would fail there — which is the correct behaviour for an unmigrated
          // database, and is why V034 gates the feature rather than the process.
          entities: [
            OrganizationEntity,
            UserEntity,
            UserSessionEntity,
            AuditLogEntity,
            OrganizationMembershipEntity,
            SessionRefreshTokenEntity,
            UserMfaFactorEntity,
            UserMfaRecoveryCodeEntity,
          ],
          synchronize: false,
          logging: isProduction ? ['error'] : ['error', 'warn'],
          ssl: isProduction ? { rejectUnauthorized: true } : false,
        };
      },
    }),
  ],
  providers: [TenantContext],
  exports: [TypeOrmModule, TenantContext],
})
export class DatabaseModule {}
