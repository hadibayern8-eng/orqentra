import { GraphClientError } from '../graph-errors';

/**
 * Maps a driver / server error to the port's closed failure codes. Nothing is ever mapped to an empty result.
 *
 * The orq_graph wrappers raise custom SQLSTATEs (infra/docker/postgres/graph/orqentra_graph_runtime.sql):
 *   OG001 namespace absent · OG002 label not registered · OG003 invalid tenant context / key / property / bound.
 * A missing schema / function (3F000 / 42883 / 42P01) means the wrapper schema or AGE itself is absent: misconfigured.
 * 42501 is an authorization failure — the identity is not allowed to do this — and stays distinct.
 */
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
const MISCONFIGURED_SQLSTATES = new Set(['OG002', '3F000', '58P01', '42P01', '42883', '42704', '0A000']);
/** node-postgres raises these without a code when the socket dies or the pool cannot hand out a connection */
const UNAVAILABLE_DRIVER_TEXT = /Connection terminated|connection timeout|timeout exceeded when trying to connect|Client has encountered a connection error/i;

export function classifyAgeFailure(error: unknown): GraphClientError {
  if (error instanceof GraphClientError) return error;
  const code = (error as { code?: unknown } | null | undefined)?.code;
  if (typeof code === 'string') {
    if (UNAVAILABLE_NODE_CODES.has(code)) return new GraphClientError('graph_unavailable', error);
    if (code === '57014') return new GraphClientError('query_timeout', error);
    if (code.startsWith('08') || UNAVAILABLE_SQLSTATES.has(code)) return new GraphClientError('graph_unavailable', error);
    if (code === 'OG001') return new GraphClientError('namespace_absent', error);
    if (code === 'OG003') return new GraphClientError('invalid_request', error);
    if (code === '42501') return new GraphClientError('graph_unauthorized', error);
    if (MISCONFIGURED_SQLSTATES.has(code)) return new GraphClientError('graph_misconfigured', error);
    return new GraphClientError('query_failed', error);
  }
  const message = (error as { message?: unknown } | null | undefined)?.message;
  if (typeof message === 'string' && UNAVAILABLE_DRIVER_TEXT.test(message)) {
    return new GraphClientError('graph_unavailable', error);
  }
  return new GraphClientError('query_failed', error);
}
