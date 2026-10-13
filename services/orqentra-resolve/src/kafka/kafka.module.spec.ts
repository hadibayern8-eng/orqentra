import 'reflect-metadata';
import { Test } from '@nestjs/testing';
import type { Pool } from 'pg';
import { KafkaModule } from './kafka.module';
import { EntityModule } from '../entity/entity.module';
import { RoutingModule } from '../routing/routing.module';
import { KafkaConsumerService } from './kafka.consumer';
import { KafkaProducerService } from './kafka.producer';
import { EntityRegistryService } from '../entity/entity-registry.service';
import { RoutingConfigService } from '../routing/routing-config.service';

// Regression guard for:
//   "Nest can't resolve dependencies of KafkaConsumerService (?)"
// Root cause: KafkaModule was not importing ResolutionModule, so NestJS could
// not inject ResolutionService into KafkaConsumerService.
// ResolutionModule is intentionally NOT imported here — KafkaModule must bring
// it in transitively. If that import is removed from KafkaModule, compile() throws.
describe('KafkaModule — dependency injection wiring', () => {
  it('resolves KafkaConsumerService with ResolutionService injected', async () => {
    const module = await Test.createTestingModule({
      imports: [
        KafkaModule,    // must internally import ResolutionModule for DI to resolve
        EntityModule,   // global: provides EntityRegistryService consumed by ResolutionService
        // global: provides RoutingConfigService consumed by ResolutionService (S12-G3: over the resolver pool)
        RoutingModule.register({ connect: jest.fn(), end: jest.fn() } as unknown as Pool),
      ],
    })
      .overrideProvider(KafkaProducerService)
      .useValue({ publish: jest.fn() })
      .overrideProvider(EntityRegistryService)
      .useValue({ lookup: jest.fn() })
      .overrideProvider(RoutingConfigService)
      .useValue({ getConfig: jest.fn() })
      .compile();

    expect(module.get(KafkaConsumerService)).toBeDefined();
  });
});
