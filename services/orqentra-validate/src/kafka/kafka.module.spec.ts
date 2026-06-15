import 'reflect-metadata';
import { Test } from '@nestjs/testing';
import { KafkaModule } from './kafka.module';
import { RedisModule } from '../redis/redis.module';
import { ConnectorModule } from '../connector/connector.module';
import { KafkaConsumerService } from './kafka.consumer';
import { KafkaProducerService } from './kafka.producer';
import { RedisService } from '../redis/redis.service';
import { ConnectorContractService } from '../connector/connector-contract.service';

// Regression guard for:
//   "Nest can't resolve dependencies of KafkaConsumerService (?)"
// Root cause: KafkaModule was not importing ValidationModule, so NestJS could
// not inject ValidationService into KafkaConsumerService.
// ValidationModule is intentionally NOT imported here — KafkaModule must bring
// it in transitively. If that import is removed from KafkaModule, compile() throws.
describe('KafkaModule — dependency injection wiring', () => {
  it('resolves KafkaConsumerService with ValidationService injected', async () => {
    const module = await Test.createTestingModule({
      imports: [
        KafkaModule,     // must internally import ValidationModule for DI to resolve
        RedisModule,     // provides RedisService consumed by ValidationService
        ConnectorModule, // provides ConnectorContractService consumed by ValidationService
      ],
    })
      .overrideProvider(KafkaProducerService)
      .useValue({ publish: jest.fn() })
      .overrideProvider(RedisService)
      .useValue({ setNxEx: jest.fn() })
      .overrideProvider(ConnectorContractService)
      .useValue({ lookup: jest.fn() })
      .compile();

    expect(module.get(KafkaConsumerService)).toBeDefined();
  });
});
