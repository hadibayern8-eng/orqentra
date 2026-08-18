import { Module } from '@nestjs/common';
import { ConfigModule } from '@nestjs/config';
import { LoggerModule } from 'nestjs-pino';
import { DatabaseModule } from './database/database.module.js';
import { HealthModule } from './health/health.module.js';
import { OrganizationsModule } from './organizations/organizations.module.js';
import { UsersModule } from './users/users.module.js';
import { AuthModule } from './auth/auth.module.js';
import { AuditModule } from './audit/audit.module.js';
import { MfaModule } from './mfa/mfa.module.js';
import { RedisModule } from './redis/redis.module.js';

@Module({
  imports: [
    // ConfigModule makes process.env available via ConfigService across all modules.
    // Actual validation happens in main.ts via loadIamEnv() before this runs.
    ConfigModule.forRoot({ isGlobal: true, ignoreEnvFile: false }),

    // Structured JSON logging via pino. bufferLogs in main.ts ensures the
    // pino logger is ready before any log is emitted.
    LoggerModule.forRoot({
      pinoHttp: {
        level: process.env['LOG_LEVEL'] ?? 'info',
        base: { service: 'orqentra-iam' },
        redact: {
          paths: [
            'req.headers.authorization',
            'req.headers.cookie',
            '*.password',
            '*.refresh_token',
            '*.access_token',
            '*.credential',
            '*.secret',
          ],
          censor: '[REDACTED]',
        },
        formatters: {
          level(label: string) {
            return { level: label };
          },
        },
        serializers: {
          req(req: { method: string; url: string; headers: Record<string, unknown> }) {
            return { method: req.method, url: req.url };
          },
        },
      },
    }),

    DatabaseModule,

    // Global, and registered before the modules that depend on it. Authentication rate limiting
    // and the MFA login challenge both live in Redis and both fail closed without it.
    RedisModule,

    HealthModule,
    OrganizationsModule,
    UsersModule,
    MfaModule,
    AuthModule,
    AuditModule,
  ],
})
export class AppModule {}
