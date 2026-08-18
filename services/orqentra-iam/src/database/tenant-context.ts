import { Injectable } from '@nestjs/common';
import { InjectDataSource } from '@nestjs/typeorm';
import { DataSource, EntityManager } from 'typeorm';

/**
 * Establishes the PostgreSQL row-level-security tenant context for a unit of work.
 *
 * <p>
 * Every tenant table in the schema carries a FORCED policy of the form
 * {@code organization_id = current_setting('app.current_organization_id')}. Until this batch IAM
 * ran as a SUPERUSER/BYPASSRLS role, so none of it applied and the isolation rested entirely on
 * the {@code WHERE organization_id = ...} clauses in the repositories. Now that IAM runs as
 * {@code orqentra_iam} the database enforces it too, and the context has to be set before any
 * tenant SQL runs.
 * </p>
 *
 * <p>
 * Two details matter and are easy to get wrong:
 * </p>
 *
 * <ul>
 *   <li>
 *     The setting must be on the SAME physical connection as the query. TypeORM hands out pooled
 *     connections per query, so setting it and then calling a repository is not enough — the
 *     second call can land on a different connection. Everything here therefore runs inside one
 *     explicit transaction and callers must use the {@link EntityManager} they are given.
 *   </li>
 *   <li>
 *     {@code set_config(..., true)} makes the value transaction-local, so it disappears on commit
 *     or rollback. That is what stops one request's tenant leaking into whichever request borrows
 *     the connection next — a session-level SET would survive the pool handback.
 *   </li>
 * </ul>
 *
 * <p>
 * Setting the context from a client-supplied organization is safe, and is not the same thing as
 * trusting it. RLS context only ever NARROWS what is visible: it can hide rows, never reveal
 * them. Naming someone else's organization means the caller's own user and membership rows become
 * invisible and authentication fails. Authority still comes from the password and the active
 * membership, both of which must be found inside the organization that was named.
 * </p>
 */
@Injectable()
export class TenantContext {
  constructor(@InjectDataSource() private readonly dataSource: DataSource) {}

  /**
   * Runs `work` in a transaction whose RLS tenant context is `organizationId`.
   *
   * The callback receives the transaction's EntityManager; anything executed through a different
   * manager or repository will run on another connection without the context and silently see
   * nothing.
   */
  async runInOrganization<T>(
    organizationId: string,
    work: (manager: EntityManager) => Promise<T>,
  ): Promise<T> {
    return this.dataSource.transaction(async (manager) => {
      await TenantContext.applyTo(manager, organizationId);
      return work(manager);
    });
  }

  /**
   * Sets the tenant context on an EXISTING transaction.
   *
   * Used where the caller already owns a transaction — the session-family rotation, for one,
   * which must keep its `SELECT ... FOR UPDATE` and everything after it in a single transaction.
   */
  static async applyTo(manager: EntityManager, organizationId: string): Promise<void> {
    // Parameterised, never interpolated: this value originates from a request.
    await manager.query(`SELECT set_config('app.current_organization_id', $1, true)`, [
      organizationId,
    ]);
  }

  /**
   * Resolves which organization's RLS context a refresh-token selector needs.
   *
   * <p>
   * This is the one lookup that cannot itself be tenant-scoped, because the tenant is what it is
   * trying to discover. It reads {@code refresh_token_tenant_index} — a routing table holding
   * only selector and organization — through a SECURITY DEFINER function, so IAM never holds
   * SELECT on that table and cannot enumerate it as a cross-tenant session directory.
   * </p>
   *
   * <p>
   * A hit authorizes nothing. It says where to look; the real row, the Argon2id verification, the
   * family checks and the membership re-check all still have to pass. A miss returns null and the
   * caller answers with the same generic failure it gives for a wrong secret, so this cannot be
   * used to probe which organization a selector belongs to.
   * </p>
   */
  async resolveSelectorOrganization(
    selector: string,
    manager?: EntityManager,
  ): Promise<string | null> {
    const runner = manager ?? this.dataSource.manager;
    const rows: Array<{ organization_id: string | null }> = await runner.query(
      `SELECT public.resolve_refresh_selector_organization($1) AS organization_id`,
      [selector],
    );
    return rows[0]?.organization_id ?? null;
  }
}
