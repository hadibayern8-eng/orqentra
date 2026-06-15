import { Global, Module } from '@nestjs/common';
import { ConnectorContractService } from './connector-contract.service';

@Global()
@Module({
  providers: [ConnectorContractService],
  exports: [ConnectorContractService],
})
export class ConnectorModule {}
