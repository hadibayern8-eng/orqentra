import 'reflect-metadata';
import { NestFactory } from '@nestjs/core';
import { Logger } from 'nestjs-pino';
import { AppModule } from './app.module';
import { prepareValidateRuntime } from './bootstrap';
import { ValidateStartupError } from './config/validate-env';

async function bootstrap() {
  // E3: configuration and contract-database posture are verified BEFORE the application (and its consumer) exists.
  const runtime = await prepareValidateRuntime(process.env);

  const app = await NestFactory.create(AppModule.forRoot(runtime), { bufferLogs: true });

  app.useLogger(app.get(Logger));

  const port = Number(process.env.PORT ?? 3002);
  await app.listen(port);

  const logger = app.get(Logger);
  logger.log(`orqentra-validate listening on port ${port}`, 'Bootstrap');
}

bootstrap().catch((error: unknown) => {
  // Fail closed with a fixed or requirement-only message. Never the exception object: a database or driver error
  // can carry the server's own text.
  const message = error instanceof ValidateStartupError ? error.message : 'orqentra-validate failed to start.';
  process.stderr.write(`${message}\n`);
  process.exit(1);
});
