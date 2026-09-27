import { Module } from '@nestjs/common';
import { ConfigModule } from '@nestjs/config';
import { LoggerModule } from 'nestjs-pino';
import { DatabaseModule } from './database/database.module.js';
import { HealthModule } from './health/health.module.js';
import { OrganizationsModule } from './organizations/organizations.module.js';
import { UsersModule } from './users/users.module.js';
import { AuthModule } from './auth/auth.module.js';
import { ServicePrincipalModule } from './auth/service-principal/service-principal.module.js';
import { AuditModule } from './audit/audit.module.js';
import { MfaModule } from './mfa/mfa.module.js';
import { RedisModule } from './redis/redis.module.js';
import { buildIamPinoHttpOptions } from './logging/pino-http-options.js';

@Module({
  imports: [
    // ConfigModule makes process.env available via ConfigService across all modules.
    // Actual validation happens in main.ts via loadIamEnv() before this runs.
    ConfigModule.forRoot({ isGlobal: true, ignoreEnvFile: false }),

    // Structured JSON logging via pino. bufferLogs in main.ts ensures the
    // pino logger is ready before any log is emitted.
    //
    // The actual redact/serializer shape lives in buildIamPinoHttpOptions() (logging/pino-http-
    // options.ts), not inline here, specifically so test/http-log-redaction.spec.ts exercises the
    // REAL object this application runs rather than a hand-reimplemented copy that could drift.
    LoggerModule.forRoot({
      pinoHttp: buildIamPinoHttpOptions(),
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

    // The service-token surface, registered ONLY when a service principal is configured. When it
    // is not, register() contributes no controller and the route is never mapped — a 404, not a
    // disabled endpoint. See service-principal.module.ts for why the decision is safe this early
    // in the boot sequence.
    ServicePrincipalModule.register(),
  ],
})
export class AppModule {}
