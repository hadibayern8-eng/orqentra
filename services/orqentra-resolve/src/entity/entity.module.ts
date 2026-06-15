import { Global, Module } from '@nestjs/common';
import { EntityRegistryService } from './entity-registry.service';

@Global()
@Module({
  providers: [EntityRegistryService],
  exports: [EntityRegistryService],
})
export class EntityModule {}
