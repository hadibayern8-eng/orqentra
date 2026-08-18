import { Module } from '@nestjs/common';
import { DatabaseModule } from '../database/database.module.js';
import { AuditService } from './audit.service.js';

@Module({
  // DatabaseModule provides TenantContext. The audit repository is no longer injected directly:
  // audit_log is under RLS, so every write must run inside a transaction that has declared its
  // tenant, which TenantContext owns. See AuditService.write.
  imports: [DatabaseModule],
  providers: [AuditService],
  exports: [AuditService],
})
export class AuditModule {}