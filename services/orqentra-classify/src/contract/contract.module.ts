import { Global, Module } from '@nestjs/common';
import { EventTypeContractService } from './event-type-contract.service';

@Global()
@Module({
  providers: [EventTypeContractService],
  exports: [EventTypeContractService],
})
export class ContractModule {}
