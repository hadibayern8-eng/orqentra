import 'reflect-metadata';
import type { Pool } from 'pg';
import { Test } from '@nestjs/testing';
import { KafkaModule } from './kafka.module';
import { RedisModule } from '../redis/redis.module';
import { ContractDatabaseModule, CONNECTOR_CONTRACT_LOOKUP } from '../database/contract-database.module';
import { PgConnectorContractLookup } from '../contract/pg-connector-contract-lookup';
import { KafkaConsumerService } from './kafka.consumer';
import { KafkaProducerService } from './kafka.producer';
import { RedisService } from '../redis/redis.service';

// Regression guard for:
//   "Nest can't resolve dependencies of KafkaConsumerService (?)"
// Root cause: KafkaModule was not importing ValidationModule, so NestJS could
// not inject ValidationService into KafkaConsumerService.
// ValidationModule is intentionally NOT imported here — KafkaModule must bring
// it in transitively. If that import is removed from KafkaModule, compile() throws.
describe('KafkaModule — dependency injection wiring', () => {
  it('resolves KafkaConsumerService with ValidationService injected, over the REAL contract lookup provider', async () => {
    // An inert pool: compile() only constructs providers, it never checks out a connection.
    const pool = { connect: jest.fn(), end: jest.fn().mockResolvedValue(undefined) } as unknown as Pool;
    const module = await Test.createTestingModule({
      imports: [
        KafkaModule,     // must internally import ValidationModule for DI to resolve
        RedisModule,     // provides RedisService consumed by ValidationService
        ContractDatabaseModule.register({ pool, status: { verified: true } }), // provides the E3 contract lookup
      ],
    })
      .overrideProvider(KafkaProducerService)
      .useValue({ publish: jest.fn() })
      .overrideProvider(RedisService)
      .useValue({ setNxEx: jest.fn() })
      .compile();

    expect(module.get(KafkaConsumerService)).toBeDefined();
    expect(module.get(CONNECTOR_CONTRACT_LOOKUP)).toBeInstanceOf(PgConnectorContractLookup);
    expect(pool.connect).not.toHaveBeenCalled();
  });
});
