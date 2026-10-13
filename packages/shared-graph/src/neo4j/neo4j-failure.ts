import { GraphClientError } from '../graph-errors';

/**
 * BUILD ORDER STEP 12, S12-G4 — Neo4j driver / server errors → the port's closed failure codes. Never an empty result;
 * never the driver message, query text or parameters (GraphClientError carries the code only).
 */
const UNAVAILABLE = new Set(['ServiceUnavailable', 'SessionExpired', 'Neo.TransientError.General.DatabaseUnavailable',
  'Neo.TransientError.General.OutOfMemoryError', 'Neo.TransientError.Database.DatabaseUnavailable']);
const UNAUTHORIZED = new Set(['Neo.ClientError.Security.Unauthorized', 'Neo.ClientError.Security.Forbidden',
  'Neo.ClientError.Security.AuthenticationRateLimit', 'Neo.ClientError.Security.CredentialsExpired',
  'Neo.ClientError.Security.TokenExpired', 'Neo.ClientError.Security.AuthorizationExpired']);
const MISCONFIGURED = new Set(['Neo.ClientError.Database.DatabaseNotFound', 'Neo.ClientError.Procedure.ProcedureNotFound',
  'Neo.ClientError.Statement.UnsupportedAdministrationCommand']);

export function classifyNeo4jFailure(error: unknown): GraphClientError {
  if (error instanceof GraphClientError) return error;
  const code = (error as { code?: unknown } | null | undefined)?.code;
  if (typeof code === 'string') {
    if (code.startsWith('Neo.ClientError.Transaction.TransactionTimedOut')) return new GraphClientError('query_timeout');
    if (UNAVAILABLE.has(code)) return new GraphClientError('graph_unavailable');
    if (UNAUTHORIZED.has(code)) return new GraphClientError('graph_unauthorized');
    if (MISCONFIGURED.has(code)) return new GraphClientError('graph_misconfigured');
    return new GraphClientError('query_failed');
  }
  return new GraphClientError('query_failed');
}
