import 'reflect-metadata';
import { Test } from '@nestjs/testing';
import { KafkaModule } from './kafka.module';
import { KafkaConsumerService } from './kafka.consumer';
import { KafkaProducerService } from './kafka.producer';
import { GraphTraversalService } from '../enrich/graph/graph-traversal.service';
import { UesValidatorService } from '../enrich/ues/ues-validator.service';

// Regression guard for:
//   "Nest can't resolve dependencies of KafkaConsumerService (?)"
// Root cause: KafkaModule was not importing EnrichModule, so NestJS could
// not inject EnrichService into KafkaConsumerService.
// EnrichModule is intentionally NOT imported here — KafkaModule must bring
// it in transitively. If that import is removed from KafkaModule, compile() throws.
describe('KafkaModule — dependency injection wiring', () => {
  it('resolves KafkaConsumerService with EnrichService injected', async () => {
    const module = await Test.createTestingModule({
      imports: [
        KafkaModule, // must internally import EnrichModule for DI to resolve
      ],
    })
      .overrideProvider(KafkaProducerService)
      .useValue({ publish: jest.fn() })
      .overrideProvider(GraphTraversalService)
      .useValue({ getDownstreamEntities: jest.fn() })
      .overrideProvider(UesValidatorService)
      .useValue({ validate: jest.fn() })
      .compile();

    expect(module.get(KafkaConsumerService)).toBeDefined();
  });
});
