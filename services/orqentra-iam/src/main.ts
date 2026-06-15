import 'reflect-metadata';
import { NestFactory } from '@nestjs/core';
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

  // Global route prefix — all IAM endpoints are under /v1.
  app.setGlobalPrefix('v1');

  await app.listen(env.PORT);
}

bootstrap().catch((err: unknown) => {
  // eslint-disable-next-line no-console
  console.error('Failed to start orqentra-iam', err);
  process.exit(1);
});
