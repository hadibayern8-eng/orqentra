import 'reflect-metadata';
import { NestFactory } from '@nestjs/core';
import { Logger } from 'nestjs-pino';
import { AppModule } from './app.module';
import { prepareResolveRuntime } from './bootstrap';
import { ResolveStartupError } from './config/resolve-env';

async function bootstrap() {
  // S13-4 + S12-G3: the entity-registry gate and the ALWAYS-required database posture (graph routing reads the
  // per-organization route) are settled BEFORE the application and its consumer exist.
  const runtime = await prepareResolveRuntime(process.env);

  const app = await NestFactory.create(AppModule.forRoot(runtime), { bufferLogs: true });

  app.useLogger(app.get(Logger));
  // Every runtime owns the orqentra_resolve pool (graph routing), which must end gracefully.
  app.enableShutdownHooks();

  const port = Number(process.env.PORT ?? 3003);
  await app.listen(port);

  const logger = app.get(Logger);
  logger.log(`orqentra-resolve listening on port ${port}`, 'Bootstrap');
  logger.log(JSON.stringify({ msg: 'entity registry mode', persistent_registry_enabled: runtime.persistentRegistry }), 'Bootstrap');
}

bootstrap().catch((error: unknown) => {
  // Fail closed with a fixed or requirement-only message. Never the exception object: a database or driver error
  // can carry the server's own text.
  const message = error instanceof ResolveStartupError ? error.message : 'orqentra-resolve failed to start.';
  process.stderr.write(`${message}\n`);
  process.exit(1);
});
