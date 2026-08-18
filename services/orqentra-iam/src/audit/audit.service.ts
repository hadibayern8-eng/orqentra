import { Injectable, Logger } from '@nestjs/common';
import { AuditLogEntity } from './audit-log.entity.js';
import { TenantContext } from '../database/tenant-context.js';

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
  | 'auth.token.replay_detected'
  // ── MFA ───────────────────────────────────────────────────────────────────────────────────
  //
  // Enrollment lifecycle. 'started' records that a seed was generated and a pending factor
  // created; it is NOT evidence that MFA is on. Only 'confirmed' means that.
  | 'auth.mfa.enroll.started'
  | 'auth.mfa.enroll.confirmed'
  | 'auth.mfa.enroll.cancelled'
  // Login second leg. 'issued' means the password succeeded and a challenge exists — note that
  // no session, token or cookie exists at that point, so an 'issued' with no later 'succeeded'
  // is an abandoned or failed login rather than a live session.
  | 'auth.mfa.challenge.issued'
  | 'auth.mfa.challenge.succeeded'
  | 'auth.mfa.challenge.failed'
  // The per-challenge attempt budget was spent. Separate from 'failed' because a run of
  // failures ending in a lock is the shape of a guessing attack, and must be findable as such.
  | 'auth.mfa.challenge.locked'
  | 'auth.mfa.recovery_code.used'
  | 'auth.mfa.recovery_codes.regenerated'
  | 'auth.mfa.disabled'
  // Every refresh family for the user was revoked because their MFA state changed. Recorded
  // separately from the change itself so the blast radius of an enroll/disable is auditable.
  | 'auth.mfa.sessions_revoked';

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

  constructor(private readonly tenantContext: TenantContext) {}

  /**
   * Writes an immutable audit log row.
   *
   * <p>
   * Deliberately runs in its OWN transaction rather than joining the caller's. `audit_log` is
   * under row-level security, so the write needs a tenant context — but most audit events are
   * written on a path that is about to throw, and enlisting in the caller's transaction would
   * roll the evidence back along with the failed operation. A login refused for a missing
   * membership must still leave a record that it was attempted.
   * </p>
   *
   * <p>
   * Failures are logged and swallowed: an audit write must never break — nor silently pass — the
   * security action it describes. By the time this runs, the denial or revocation has already
   * happened.
   * </p>
   */
  write(input: WriteAuditInput): void {
    this.tenantContext
      .runInOrganization(input.organizationId, async (manager) => {
        const repo = manager.getRepository(AuditLogEntity);
        // create() then save(), not insert(): the jsonb `changes` column is typed as an arbitrary
        // record, which insert()'s QueryDeepPartialEntity does not accept.
        await repo.save(
          repo.create({
            organizationId: input.organizationId,
            action: input.action,
            resourceType: input.resourceType,
            resourceId: input.resourceId,
            actorUserId: input.actorUserId ?? null,
            ipAddress: input.ipAddress ?? null,
            changes: input.changes ?? null,
          }),
        );
      })
      .catch((err: unknown) => {
        this.logger.error(
          { action: input.action, organizationId: input.organizationId },
          `audit write failed: ${String(err)}`,
        );
      });
  }
}
