import { Module } from '@nestjs/common';
import { StoreService } from './store.service';
import { JoinService } from './join.service';
import { ClickHouseWriterService } from './clickhouse.writer';

@Module({
  providers: [StoreService, JoinService, ClickHouseWriterService],
  exports: [StoreService],
})
export class StoreModule {}
