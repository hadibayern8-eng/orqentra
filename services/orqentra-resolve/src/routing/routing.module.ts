import { Global, Module } from '@nestjs/common';
import { RoutingConfigService } from './routing-config.service';

@Global()
@Module({
  providers: [RoutingConfigService],
  exports: [RoutingConfigService],
})
export class RoutingModule {}
