import 'reflect-metadata';
import { Test } from '@nestjs/testing';
import { KafkaModule } from './kafka.module';
import { ContractModule } from '../contract/contract.module';
import { RulesModule } from '../rules/rules.module';
import { KafkaConsumerService } from './kafka.consumer';
import { KafkaProducerService } from './kafka.producer';
import { EventTypeContractService } from '../contract/event-type-contract.service';
import { RuleEngineService } from '../rules/rule-engine.service';

// Regression guard for:
//   "Nest can't resolve dependencies of KafkaConsumerService (?)"
// Root cause: KafkaModule was not importing ClassificationModule, so NestJS could
// not inject ClassificationService into KafkaConsumerService.
// ClassificationModule is intentionally NOT imported here — KafkaModule must bring
// it in transitively. If that import is removed from KafkaModule, compile() throws.
describe('KafkaModule — dependency injection wiring', () => {
  it('resolves KafkaConsumerService with ClassificationService injected', async () => {
    const module = await Test.createTestingModule({
      imports: [
        KafkaModule,     // must internally import ClassificationModule for DI to resolve
        ContractModule,  // global: provides EventTypeContractService consumed by ClassificationService
        RulesModule,     // global: provides RuleEngineService consumed by ClassificationService
      ],
    })
      .overrideProvider(KafkaProducerService)
      .useValue({ publish: jest.fn() })
      .overrideProvider(EventTypeContractService)
      .useValue({ lookup: jest.fn() })
      .overrideProvider(RuleEngineService)
      .useValue({ evaluate: jest.fn() })
      .compile();

    expect(module.get(KafkaConsumerService)).toBeDefined();
  });
});
