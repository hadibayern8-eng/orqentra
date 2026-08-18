import { Module } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { TypeOrmModule } from '@nestjs/typeorm';
import { OrganizationEntity } from '../organizations/entities/organization.entity.js';
import { UserEntity } from '../users/entities/user.entity.js';
import { UserSessionEntity } from '../auth/entities/user-session.entity.js';
import { SessionRefreshTokenEntity } from '../auth/entities/session-refresh-token.entity.js';
import { AuditLogEntity } from '../audit/audit-log.entity.js';
import { OrganizationMembershipEntity } from '../memberships/entities/organization-membership.entity.js';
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
          entities: [OrganizationEntity, UserEntity, UserSessionEntity, AuditLogEntity, OrganizationMembershipEntity, SessionRefreshTokenEntity],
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
