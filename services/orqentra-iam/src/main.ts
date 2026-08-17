import 'reflect-metadata';
import { NestFactory } from '@nestjs/core';
// cookie-parser is CommonJS (`module.exports = cookieParser`). A default import compiles to
// `cookie_parser_1.default(...)` here, which is undefined because this build does not emit the
// esModuleInterop helper — so it is required directly, matching the actual CJS emit.
// eslint-disable-next-line @typescript-eslint/no-require-imports
const cookieParser: () => import('express').RequestHandler = require('cookie-parser');
import { Logger } from 'nestjs-pino';
import { ValidationPipe } from '@nestjs/common';
import { AppModule } from './app.module.js';
import { loadIamEnv } from './config/iam.config.js';
import { HttpExceptionFilter } from './common/filters/http-exception.filter.js';

async function bootstrap(): Promise<void> {
  // Validate environment before creating the application. Throws and exits
  // immediately if any required variable is missing or malformed.
  const env = loadIamEnv();

  const app = await NestFactory.create(AppModule, { bufferLogs: true });

  // Replace NestJS default logger with structured pino output.
  app.useLogger(app.get(Logger));

  // Validate and strip all incoming request bodies against DTO decorators.
  app.useGlobalPipes(
    new ValidationPipe({ whitelist: true, forbidNonWhitelisted: true, transform: true }),
  );

  // Apply the standard ApiResponse error envelope globally.
  app.useGlobalFilters(new HttpExceptionFilter());

  // Required so the refresh token can be read from the HttpOnly cookie. It is never accepted
  // from a body or query parameter, which keeps it out of URLs, proxy logs and referrers.
  app.use(cookieParser());

  // Credentialed CORS, narrowly scoped.
  //
  // An explicit origin allowlist, never '*': a wildcard is rejected by browsers when
  // credentials are involved, and permitting arbitrary origins would expose the refresh cookie.
  // Production must supply CORS_ALLOWED_ORIGINS explicitly; the default covers only the local
  // Vite dev server.
  const allowedOrigins = env.CORS_ALLOWED_ORIGINS.split(',')
    .map((o) => o.trim())
    .filter((o) => o.length > 0);

  app.enableCors({
    origin: (origin, callback) => {
      // No Origin header: same-origin or a non-browser client (curl, server-to-server). These
      // are not subject to CORS and are not what this control protects against.
      if (!origin) return callback(null, true);
      if (allowedOrigins.includes(origin)) return callback(null, true);
      // Fail closed, and do not echo the rejected origin back.
      return callback(null, false);
    },
    credentials: true,
    methods: ['GET', 'POST', 'PATCH', 'DELETE', 'OPTIONS'],
    allowedHeaders: ['Content-Type', 'Authorization'],
  });

  // Global route prefix — all IAM endpoints are under /v1.
  app.setGlobalPrefix('v1');

  // Bind address is explicit. NestJS defaults to every interface, which would publish the
  // identity provider on the machine's routable IPs — unacceptable for local development and
  // not what the launcher documents. In a container the orchestrator supplies 0.0.0.0 via
  // BIND_ADDRESS; locally it stays on loopback.
  await app.listen(env.PORT, process.env.BIND_ADDRESS ?? '127.0.0.1');
}

bootstrap().catch((err: unknown) => {
  // eslint-disable-next-line no-console
  console.error('Failed to start orqentra-iam', err);
  process.exit(1);
});
