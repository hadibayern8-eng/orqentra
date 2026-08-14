import { Module } from '@nestjs/common';
import { StoreModule } from '../store/store.module';
import { NormalizedConsumer } from './normalized.consumer';
import { AnomaliesConsumer } from './anomalies.consumer';
import { CorrelationsConsumer } from './correlations.consumer';
import { ForecastsConsumer } from './forecasts.consumer';

@Module({
  imports: [StoreModule],
  providers: [NormalizedConsumer, AnomaliesConsumer, CorrelationsConsumer, ForecastsConsumer],
  exports: [NormalizedConsumer],
})
export class KafkaModule {}
