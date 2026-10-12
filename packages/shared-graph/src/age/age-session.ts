import { GraphClientError } from '../graph-errors';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';
import { classifyAgeFailure } from './age-failure';
import { AGE_STATEMENTS } from './age-statements';

/**
 * One graph operation = one transaction on one pooled connection:
 *   BEGIN [REPEATABLE READ, READ ONLY] -> transaction-local statement_timeout -> transaction-local tenant context
 *   (echo compared) -> the operation's wrapper calls -> COMMIT.
 * The tenant context is what the orq_graph wrappers derive the namespace from, and what the RLS policies compare.
 *
 * Two independent time bounds:
 *   - SERVER: statement_timeout, re-armed by the operation before every statement from the remaining budget
 *     (budget.armStatement), so each hop is cancelled by PostgreSQL itself. The wrappers run only ordinary,
 *     interruptible executor plans (no AGE variable-length traversal), so the cancellation actually stops the backend.
 *   - CLIENT: the whole operation is raced against timeout + DEADLINE_GRACE_MS; on expiry the socket is closed at once.
 * Any failure DESTROYS the connection (no reuse of session state after an error or a cancellation). Nothing is logged.
 */
export interface AgeQueryResult {
  readonly rows: readonly Record<string, unknown>[];
  readonly rowCount: number | null;
}
export interface AgePoolClient {
  query(text: string, values?: readonly unknown[]): Promise<AgeQueryResult>;
  release(destroy?: boolean | Error): void;
}
export interface AgePool {
  connect(): Promise<AgePoolClient>;
}

export const DEADLINE_GRACE_MS = 1000;

export type AgeQuery = (text: string, values?: readonly unknown[]) => Promise<AgeQueryResult>;

export interface AgeBudget {
  /** milliseconds left of the operation's server-side budget */
  remainingMs(): number;
  /** re-arms statement_timeout to the remaining budget; throws query_timeout when nothing is left */
  armStatement(): Promise<void>;
}

interface Lease {
  expired: boolean;
  kill: () => void;
}

export async function runAgeSession<T>(
  pool: AgePool,
  organizationId: TrustedOrganizationId,
  mode: 'read' | 'write',
  timeoutMs: number,
  body: (q: AgeQuery, budget: AgeBudget) => Promise<T>,
): Promise<T> {
  const org = assertTrustedOrganizationId(organizationId);
  let timer: ReturnType<typeof setTimeout> | undefined;
  const deadline = new Promise<never>((_resolve, reject) => {
    timer = setTimeout(() => reject(new GraphClientError('query_timeout')), timeoutMs + DEADLINE_GRACE_MS);
  });
  const lease: Lease = { expired: false, kill: () => undefined };
  const work = transaction(pool, org, mode, timeoutMs, body, lease);
  try {
    return await Promise.race([work, deadline]);
  } catch (error) {
    if (error instanceof GraphClientError && error.failure === 'query_timeout') {
      // Close the socket now: the pool must never wait on (or reuse) that connection.
      lease.expired = true;
      lease.kill();
    }
    throw error;
  } finally {
    clearTimeout(timer);
    work.catch(() => undefined);
  }
}

async function transaction<T>(
  pool: AgePool,
  org: TrustedOrganizationId,
  mode: 'read' | 'write',
  timeoutMs: number,
  body: (q: AgeQuery, budget: AgeBudget) => Promise<T>,
  lease: Lease,
): Promise<T> {
  let client: AgePoolClient;
  try {
    client = await pool.connect();
  } catch (error) {
    throw new GraphClientError('graph_unavailable', error);
  }
  let released = false;
  const release = (destroy: boolean) => {
    if (released) return;
    released = true;
    client.release(destroy ? true : undefined);
  };
  lease.kill = () => release(true);
  if (lease.expired) {
    release(true);
    throw new GraphClientError('query_timeout');
  }
  const q: AgeQuery = (text, values) => client.query(text, values);
  const started = Date.now();
  const budget: AgeBudget = {
    remainingMs: () => timeoutMs - (Date.now() - started),
    armStatement: async () => {
      const remaining = timeoutMs - (Date.now() - started);
      if (remaining < 1) throw new GraphClientError('query_timeout');
      await q(AGE_STATEMENTS.statementTimeout, [String(remaining)]);
    },
  };
  let failed = false;
  try {
    await q(AGE_STATEMENTS.begin[mode]);
    await q(AGE_STATEMENTS.statementTimeout, [String(timeoutMs)]);
    const context = await q(AGE_STATEMENTS.tenantContext, [org]);
    if (context.rows[0]?.['organization_id'] !== org) throw new GraphClientError('query_failed');
    const result = await body(q, budget);
    await q(AGE_STATEMENTS.commit);
    return result;
  } catch (error) {
    failed = true;
    try {
      await q(AGE_STATEMENTS.rollback);
    } catch {
      // already unusable
    }
    throw classifyAgeFailure(error);
  } finally {
    release(failed || lease.expired);
  }
}
