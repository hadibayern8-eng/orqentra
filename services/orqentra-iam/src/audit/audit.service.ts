import { Injectable, Logger } from '@nestjs/common';
import type { EntityManager } from 'typeorm';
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

/**
 * The INSERT the audit trail is written with.
 *
 * <p>
 * Hand-written and parameterised, NOT `repository.save()`, and the reason is a defect that
 * reached production behaviour and hid for an entire batch.
 * </p>
 *
 * <p>
 * `AuditLogEntity` carries {@code @PrimaryGeneratedColumn('uuid')} and {@code @CreateDateColumn},
 * so TypeORM's `save()` emits {@code INSERT ... RETURNING "id", "created_at"} in order to hydrate
 * the entity it returns. In PostgreSQL a RETURNING clause requires SELECT privilege on the
 * columns it names — and `orqentra_iam` deliberately holds INSERT and nothing else on
 * `audit_log`, because the service must never be able to read the trail it writes. So every
 * audit write failed with "permission denied for table audit_log" from the moment the
 * least-privilege runtime role went live, and the failure was swallowed by a catch().
 * </p>
 *
 * <p>
 * No RETURNING appears below, and none is wanted: nothing needs the generated id back. The
 * database fills `id` and `created_at` from its own defaults, which is where that responsibility
 * belongs for an append-only trail.
 * </p>
 *
 * <p>
 * `$7::jsonb` is an explicit cast over a JSON string rather than a bare parameter. It keeps the
 * jsonb typing that made `save()` attractive in the first place, without depending on the
 * driver's inference for an arbitrary record.
 * </p>
 */
const INSERT_AUDIT_ROW = `
  INSERT INTO audit_log
    (organization_id, actor_user_id, action, resource_type, resource_id, ip_address, changes)
  VALUES ($1, $2, $3, $4, $5, $6, $7::jsonb)
`;

@Injectable()
export class AuditService {
  private readonly logger = new Logger(AuditService.name);

  /**
   * Count of audit writes that FAILED to persist.
   *
   * <p>
   * Exists because the previous failure mode was not merely a bug but an invisible one. A
   * swallowed exception left the service believing it had an audit trail while writing nothing,
   * and only a database inspection during smoke testing revealed it. A counter makes the
   * condition observable to a test, a health surface, or an operator, rather than depending on
   * someone happening to read a log line.
   * </p>
   */
  private failedWrites = 0;

  constructor(private readonly tenantContext: TenantContext) {}

  /** How many audit writes have failed to persist since start-up. Never resets on its own. */
  get failedWriteCount(): number {
    return this.failedWrites;
  }

  /** The parameter row for one audit INSERT. */
  private static params(input: WriteAuditInput): unknown[] {
    return [
      input.organizationId,
      input.actorUserId ?? null,
      input.action,
      input.resourceType,
      input.resourceId,
      input.ipAddress ?? null,
      // Serialised here so the ::jsonb cast has a string to work on. `null` stays null rather
      // than becoming the JSON literal "null".
      input.changes ? JSON.stringify(input.changes) : null,
    ];
  }

  /**
   * MANDATORY audit write that joins the CALLER'S transaction.
   *
   * <p>
   * Used for successful security-state changes, where the approved policy is fail-closed: the
   * evidence and the state change commit together or neither does. If this INSERT fails the
   * caller's transaction rolls back, so there is no authenticated session, no advanced replay
   * counter and no consumed recovery code left behind without a record of why.
   * </p>
   *
   * <p>
   * The caller's transaction must already have entered the organization's RLS context — every
   * such call site is inside {@code runInOrganization}, which does exactly that.
   * </p>
   *
   * <p>
   * This is deliberately NOT how failure events are written. A denial that has already happened
   * must stay denied even if its audit row cannot be stored; enlisting those in a transaction
   * would let an audit outage roll back a rejection into a success. See {@link write}.
   * </p>
   */
  async writeInTransaction(manager: EntityManager, input: WriteAuditInput): Promise<void> {
    await manager.query(INSERT_AUDIT_ROW, AuditService.params(input));
  }

  /**
   * Writes an immutable audit log row in its OWN transaction, awaiting the result.
   *
   * <p>
   * Independent of the caller's transaction on purpose: most audit events are written on a path
   * that is about to throw, and enlisting there would roll the evidence back along with the
   * failed operation. A login refused for a missing membership must still leave a record that it
   * was attempted.
   * </p>
   *
   * <p>
   * Throws on failure. {@link write} is the fire-and-forget wrapper.
   * </p>
   */
  async writeAndWait(input: WriteAuditInput): Promise<void> {
    await this.tenantContext.runInOrganization(input.organizationId, async (manager) => {
      await this.writeInTransaction(manager, input);
    });
  }

  /**
   * Fire-and-forget audit write.
   *
   * <p>
   * A failure does not break the security action it describes — by the time this runs, the
   * denial or revocation has already happened, and throwing here would turn a completed logout
   * into an error response. But it is no longer SILENT: the failure is counted and logged at
   * error level with a fixed, greppable marker so the condition is discoverable without reading
   * the database.
   * </p>
   *
   * <p>
   * The log line carries the action name, the organization and the error TYPE only. Never the
   * changes payload, never a resource identifier that might be an email, and never the error's
   * message text, which for a database error can echo statement content.
   * </p>
   */
  write(input: WriteAuditInput): void {
    this.writeAndWait(input).catch((err: unknown) => {
      this.failedWrites += 1;
      this.logger.error(
        `AUDIT_WRITE_FAILED action=${input.action} organization=${input.organizationId} ` +
          `error=${(err as Error)?.name ?? 'Error'} totalFailures=${this.failedWrites}`,
      );
    });
  }
}
