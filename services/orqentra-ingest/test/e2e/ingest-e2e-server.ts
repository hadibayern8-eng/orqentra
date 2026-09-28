/*
 * ITEM 12, S5a — THE DISPOSABLE END-TO-END INGEST SERVER. Test harness only; never deployed.
 *
 * Boots the REAL orqentra-ingest application through the PRODUCTION startup path: prepareIngestRuntime
 * (the zod configuration loader, the binding pool as a direct login of orqentra_ingest, and the PostgreSQL
 * posture check) and AppModule.forRoot with the real ServiceTokenGuard, S3a verifier and S3b binder, plus
 * configureIngestApp — the same global pipeline main.ts installs.
 *
 * ONE approved seam: the Kafka producer is a recorder that appends each publish to
 * INGEST_E2E_RECORD_FILE (JSON lines). No request can reach development Kafka.
 *
 * The only stdout line of its own is `E2E_INGEST_READY port=<n>`; everything else is the application's
 * own log output, which the harness scans for leaks.
 */
import 'reflect-metadata';
import { appendFileSync } from 'node:fs';
import { Test } from '@nestjs/testing';
import { AppModule } from '../../src/app.module';
import { configureIngestApp, prepareIngestRuntime } from '../../src/bootstrap';
import { KafkaProducerService, KafkaPublishOptions } from '../../src/kafka/kafka.producer';

async function main(): Promise<void> {
  const recordFile = process.env.INGEST_E2E_RECORD_FILE;
  if (!recordFile) throw new Error('missing INGEST_E2E_RECORD_FILE');

  const runtime = await prepareIngestRuntime(process.env);

  const recorder = {
    publish: async (options: KafkaPublishOptions) => {
      appendFileSync(recordFile, `${JSON.stringify(options)}\n`);
    },
    isConnected: () => true,
    getLastAcceptedAt: () => null,
    onModuleInit: async () => undefined,
    onModuleDestroy: async () => undefined,
  };

  const moduleRef = await Test.createTestingModule({ imports: [AppModule.forRoot(runtime)] })
    .overrideProvider(KafkaProducerService)
    .useValue(recorder)
    .compile();

  const app = moduleRef.createNestApplication();
  configureIngestApp(app);
  await app.listen(0, '127.0.0.1');
  const { port } = app.getHttpServer().address() as { port: number };
  process.stdout.write(`E2E_INGEST_READY port=${port}\n`);
}

main().catch((error: unknown) => {
  // Requirement-only messages from the startup path; never the exception object.
  const message = error instanceof Error && error.name === 'IngestStartupError' ? error.message : 'E2E_INGEST_FAILED';
  process.stderr.write(`${message}\n`);
  process.exit(1);
});
