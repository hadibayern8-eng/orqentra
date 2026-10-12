import { GraphClientError } from '../graph-errors';

/**
 * Maps a driver / server error to the port's closed failure codes. Nothing is ever mapped to an empty result.
 *
 * `prepare` covers the statements before the operation's own Cypher (BEGIN, tenant context, LOAD, the namespace
 * lookup): a missing schema there means AGE itself is absent (misconfigured), whereas inside `execute` AGE reports a
 * missing graph with the same SQLSTATE 3F000 (namespace absent).
 */
export type AgeFailurePhase = 'prepare' | 'execute';

const UNAVAILABLE_NODE_CODES = new Set([
  'ECONNREFUSED',
  'ECONNRESET',
  'ETIMEDOUT',
  'EHOSTUNREACH',
  'ENETUNREACH',
  'ENOTFOUND',
  'EAI_AGAIN',
  'EPIPE',
]);
const UNAVAILABLE_SQLSTATES = new Set(['57P01', '57P02', '57P03', '53300']);
const MISCONFIGURED_SQLSTATES = new Set(['58P01', '42P01', '42883', '42704', '42501', '0A000']);
/** node-postgres raises these without a code when the socket dies or the pool cannot hand out a connection */
const UNAVAILABLE_DRIVER_TEXT = /Connection terminated|connection timeout|timeout exceeded when trying to connect|Client has encountered a connection error/i;

export function classifyAgeFailure(error: unknown, phase: AgeFailurePhase): GraphClientError {
  if (error instanceof GraphClientError) return error;
  const code = (error as { code?: unknown } | null | undefined)?.code;
  if (typeof code === 'string') {
    if (UNAVAILABLE_NODE_CODES.has(code)) return new GraphClientError('graph_unavailable', error);
    if (code === '57014') return new GraphClientError('query_timeout', error);
    if (code.startsWith('08') || UNAVAILABLE_SQLSTATES.has(code)) return new GraphClientError('graph_unavailable', error);
    if (code === '3F000') {
      return new GraphClientError(phase === 'prepare' ? 'graph_misconfigured' : 'namespace_absent', error);
    }
    if (MISCONFIGURED_SQLSTATES.has(code)) return new GraphClientError('graph_misconfigured', error);
    return new GraphClientError('query_failed', error);
  }
  const message = (error as { message?: unknown } | null | undefined)?.message;
  if (typeof message === 'string' && UNAVAILABLE_DRIVER_TEXT.test(message)) {
    return new GraphClientError('graph_unavailable', error);
  }
  return new GraphClientError('query_failed', error);
}
