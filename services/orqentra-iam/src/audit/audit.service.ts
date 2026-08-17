import { Injectable, Logger } from '@nestjs/common';
import { InjectRepository } from '@nestjs/typeorm';
import { Repository } from 'typeorm';
import { AuditLogEntity } from './audit-log.entity.js';

export type AuditAction =
  | 'auth.register.org_admin'
  | 'auth.register.failure'
  | 'auth.login.success'
  | 'auth.login.failure'
  | 'auth.logout'
  | 'auth.token.refreshed'
  // Refresh rejected by a re-check of current authority: the account was deactivated, or the
  // organization membership was removed or deactivated, after the session was created.
  // Distinct from 'auth.login.failure' so revocation-driven denials are separable from
  // credential failures when reviewing the audit trail.
  | 'auth.token.refresh_denied'
  // A refresh token that was already consumed was presented again. The session family is
  // revoked as a result, including the legitimate descendant. This is a security event, not
  // an ordinary rejected request, and is kept separate so it is findable in the audit trail.
  | 'auth.token.replay_detected';

export interface WriteAuditInput {
  organizationId: string;
  action: AuditAction;
  resourceType: string;
  resourceId: string;
  actorUserId?: string | null;
  ipAddress?: string | null;
  changes?: Record<string, unknown> | null;
}

@Injectable()
export class AuditService {
  private readonly logger = new Logger(AuditService.name);

  constructor(
    @InjectRepository(AuditLogEntity)
    private readonly repo: Repository<AuditLogEntity>,
  ) {}

  /**
   * Writes an immutable audit log row.
   * Failures are logged and swallowed — audit writes must never break the auth flow.
   */
  write(input: WriteAuditInput): void {
    const row = this.repo.create({
      organizationId: input.organizationId,
      action: input.action,
      resourceType: input.resourceType,
      resourceId: input.resourceId,
      actorUserId: input.actorUserId ?? null,
      ipAddress: input.ipAddress ?? null,
      changes: input.changes ?? null,
    });

    this.repo.save(row).catch((err: unknown) => {
      this.logger.error(
        { action: input.action, organizationId: input.organizationId },
        `audit write failed: ${String(err)}`,
      );
    });
  }
}
