import 'reflect-metadata';
import { NestFactory } from '@nestjs/core';
import { Logger } from 'nestjs-pino';
import { AppModule } from './app.module';

async function bootstrap() {
  const app = await NestFactory.create(AppModule, { bufferLogs: true });

  app.useLogger(app.get(Logger));

  const port = Number(process.env.PORT ?? 3002);
  await app.listen(port);

  const logger = app.get(Logger);
  logger.log(`orqentra-validate listening on port ${port}`, 'Bootstrap');
}

bootstrap();
