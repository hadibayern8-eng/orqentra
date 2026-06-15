import { Module } from '@nestjs/common';
import { EnrichService } from './enrich.service';
import { GraphTraversalService } from './graph/graph-traversal.service';
import { UesValidatorService } from './ues/ues-validator.service';

@Module({
  providers: [EnrichService, GraphTraversalService, UesValidatorService],
  exports: [EnrichService],
})
export class EnrichModule {}
