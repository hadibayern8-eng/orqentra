import 'reflect-metadata';
import { NestFactory } from '@nestjs/core';
import { Logger } from 'nestjs-pino';
import { AppModule } from './app.module';
import { configureIngestApp, prepareIngestRuntime } from './bootstrap';
import { IngestStartupError } from './config/ingest-env';

async function bootstrap() {
  // Item 12 S5a: configuration and database posture are verified BEFORE the application is created.
  const runtime = await prepareIngestRuntime(process.env);

  const app = await NestFactory.create(AppModule.forRoot(runtime), { bufferLogs: true });

  app.useLogger(app.get(Logger));
  configureIngestApp(app);

  const port = Number(process.env.PORT ?? 3001);
  await app.listen(port);

  const logger = app.get(Logger);
  logger.log(
    `orqentra-ingest listening on port ${port}`,
    'Bootstrap',
  );
}

bootstrap().catch((error: unknown) => {
  // Fail closed with a fixed or requirement-only message. Never the exception object: a database or
  // driver error can carry the server's own text.
  const message = error instanceof IngestStartupError ? error.message : 'orqentra-ingest failed to start.';
  process.stderr.write(`${message}\n`);
  process.exit(1);
});
