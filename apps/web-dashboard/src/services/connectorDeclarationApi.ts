import { apiFetch, ApiError, messageForStatus } from '@/auth/apiClient';
import type { ConnectorTypeEventDefinition } from '@/types/connectorType';

/**
 * AF-3 — the connector's EVENT DECLARATION, read and replaced through the existing connector routes.
 *
 *   GET /v1/connectors/{connectorId}   (ConnectorRead)   — the authoritative current `event_type_definitions`
 *   PUT /v1/connectors/{connectorId}   (ConnectorManage) — a PARTIAL update: only supplied fields are applied
 *
 * The PUT body carries `event_type_definitions` and nothing else, so every other connector field stays exactly as the
 * server has it. A supplied declaration REPLACES the stored set; the server validates it (catalog, required types),
 * checks it still covers the current plan, guards the replacement against lost updates, audits it and maintains the
 * event-type fence itself. This client never reads, chooses or sends a fence generation.
 *
 * ONE CALL, ONE REQUEST, NO RETRY — the same rule as registration. Outcomes: replaced (2xx), refused (4xx except 408:
 * nothing changed), UNKNOWN (no answer, 5xx, 408): the declaration MAY have changed, so the caller re-reads state.
 */

export interface DeclarationError {
  code: string;
  message: string;
  field?: string | null;
}

export class DeclarationUpdateRejectedError extends Error {
  readonly status: number;
  readonly errors: DeclarationError[];

  constructor(status: number, errors: DeclarationError[]) {
    super(`The declaration update was refused (${status}).`);
    this.name = 'DeclarationUpdateRejectedError';
    this.status = status;
    this.errors = errors;
  }
}

export class DeclarationUpdateOutcomeUnknownError extends Error {
  constructor() {
    super('The outcome of the declaration update is unknown.');
    this.name = 'DeclarationUpdateOutcomeUnknownError';
  }
}

const connectorRoute = (connectorId: string) => `/v1/connectors/${encodeURIComponent(connectorId)}`;

/** The connector's CURRENT declaration, as the server holds it. Errors surface as ApiError (status preserved). */
export async function readConnectorEventTypeDefinitions(connectorId: string): Promise<ConnectorTypeEventDefinition[]> {
  const res = await apiFetch(connectorRoute(connectorId));
  if (!res.ok) throw new ApiError(messageForStatus(res.status), res.status);
  const json = (await res.json()) as { data?: { event_type_definitions?: ConnectorTypeEventDefinition[] } };
  const definitions = json.data?.event_type_definitions;
  if (!Array.isArray(definitions)) throw new ApiError('The connector declaration could not be read.', 0);
  return definitions;
}

async function errorsOf(response: Response): Promise<DeclarationError[]> {
  try {
    const body = (await response.json()) as { errors?: DeclarationError[] };
    return Array.isArray(body.errors) ? body.errors : [];
  } catch {
    return [];
  }
}

/** Replaces the declaration with exactly `definitions` — the caller builds the additive set. */
export async function replaceConnectorEventTypeDefinitions(
  connectorId: string, definitions: ConnectorTypeEventDefinition[],
): Promise<void> {
  let response: Response;
  try {
    response = await apiFetch(connectorRoute(connectorId), {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ event_type_definitions: definitions }),
    });
  } catch {
    throw new DeclarationUpdateOutcomeUnknownError();
  }
  if (response.ok) return;
  if (response.status >= 400 && response.status < 500 && response.status !== 408) {
    throw new DeclarationUpdateRejectedError(response.status, await errorsOf(response));
  }
  throw new DeclarationUpdateOutcomeUnknownError();
}
