import type { Session, Transaction } from 'neo4j-driver';
import { DEADLINE_GRACE_MS } from '../age/age-session';
import { GraphClientError } from '../graph-errors';
import type { TrustedOrganizationId } from '../organization-identity';
import { NEO4J_DATABASE, type Neo4jGraphConnection } from './neo4j-connection';
import { classifyNeo4jFailure } from './neo4j-failure';
import { assertNeo4jStatement, NEO4J_STATEMENTS, type Neo4jStatement } from './neo4j-statements';

/**
 * BUILD ORDER STEP 12, S12-G4 — ONE TRANSACTION PER GRAPH OPERATION, BOUND TO ITS TENANT. NOT MOUNTED.
 *
 *   session (database `neo4j`, READ or WRITE access mode)
 *   → explicit transaction with a SERVER-SIDE timeout (`timeout` transaction config: the server terminates the
 *     transaction itself — no runtime role needs, or holds, a kill privilege)
 *   → the tenant binding check (NEO4J_STATEMENTS.binding) BEFORE any graph work: no binding → namespace_absent;
 *     a binding for another organization → tenant_binding_mismatch. The endpoint is never the tenant authority.
 *   → the operation's minted statements only (parameters only)
 *   → COMMIT (a read transaction is rolled back: it never has anything to commit).
 *
 * A client deadline (timeout + DEADLINE_GRACE_MS) bounds the caller even if the server is unresponsive. Any failure
 * rolls back without waiting on it, closes the session, and surfaces only a closed failure code.
 */
export type Neo4jRows = ReadonlyArray<Record<string, unknown>>;
export type Neo4jQuery = (statement: Neo4jStatement, parameters?: Record<string, unknown>) => Promise<Neo4jRows>;

export interface Neo4jWorkOptions {
  readonly mode: 'read' | 'write';
  readonly timeoutMs: number;
  /** false only for provisioning's own pre-binding steps and for health; every runtime operation checks the binding */
  readonly checkBinding: boolean;
  /** closed: the graph database, or `system` for the operator's authority / posture commands */
  readonly database?: 'neo4j' | 'system';
}

export async function runNeo4jWork<T>(
  connection: Neo4jGraphConnection,
  organizationId: TrustedOrganizationId | null,
  options: Neo4jWorkOptions,
  work: (q: Neo4jQuery) => Promise<T>,
): Promise<T> {
  let session: Session | null = null;
  let tx: Transaction | null = null;
  let timer: NodeJS.Timeout | undefined;
  let expired = false;
  const deadline = new Promise<never>((_, reject) => {
    timer = setTimeout(() => {
      expired = true;
      reject(new GraphClientError('query_timeout'));
    }, options.timeoutMs + DEADLINE_GRACE_MS);
  });

  const body = async (): Promise<T> => {
    const database = options.database === 'system' ? 'system' : NEO4J_DATABASE;
    if (database === 'system' && options.checkBinding) throw new GraphClientError('invalid_request');
    session = connection.driver.session({ database, defaultAccessMode: options.mode === 'read' ? 'READ' : 'WRITE' });
    tx = session.beginTransaction({ timeout: options.timeoutMs });
    const open = tx;
    const q: Neo4jQuery = async (statement, parameters = {}) => {
      if (expired) throw new GraphClientError('query_timeout');
      const s = assertNeo4jStatement(statement);
      const result = await open.run(s.text, parameters);
      return result.records.map((r) => r.toObject());
    };
    if (options.checkBinding) {
      const rows = await q(NEO4J_STATEMENTS.binding);
      if (rows.length === 0) throw new GraphClientError('namespace_absent');
      if (rows.length !== 1 || rows[0]?.['organization_id'] !== organizationId) throw new GraphClientError('tenant_binding_mismatch');
    }
    const result = await work(q);
    if (options.mode === 'write') await open.commit();
    else await open.rollback();
    return result;
  };

  try {
    const running = body();
    running.catch(() => undefined); // a late failure after the deadline won is already answered
    return await Promise.race([running, deadline]);
  } catch (error) {
    const pending = tx as Transaction | null;
    // Roll back and wait for it (bounded): the connection goes back to the pool only once the transaction is over. After
    // the client deadline the rollback is not awaited — the server-side timeout ends that transaction.
    if (pending !== null && pending.isOpen()) {
      const rollback = pending.rollback().catch(() => undefined);
      if (!expired) await bounded(rollback);
    }
    throw classifyNeo4jFailure(error);
  } finally {
    clearTimeout(timer);
    const open = session as Session | null;
    if (open !== null) {
      const closing = open.close().catch(() => undefined);
      if (!expired) await bounded(closing);
    }
  }
}

/** waits at most DEADLINE_GRACE_MS for a cleanup step; never throws */
async function bounded(step: Promise<unknown>): Promise<void> {
  let timer: NodeJS.Timeout | undefined;
  await Promise.race([step, new Promise((resolve) => { timer = setTimeout(resolve, DEADLINE_GRACE_MS); })]);
  clearTimeout(timer);
}
