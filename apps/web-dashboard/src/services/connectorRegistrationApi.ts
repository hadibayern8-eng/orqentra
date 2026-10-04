import { apiFetch } from '@/auth/apiClient';
import type { Connector } from '@/types/connector';
import type { RegisterConnectorRequest } from '@/types/connectorRegistration';

/**
 * AF-2 — connector registration: `POST /v1/connectors` (ConnectorManage). The FIRST and only persistent mutation of the
 * Add Connector workflow.
 *
 * ONE CALL, ONE REQUEST, NO RETRY. There is no idempotency key on this route, so a resend after an unclear outcome could
 * create a second connector. The only resend anywhere below is the shared transport's single retry after a 401, which
 * the server answered before reaching the handler — nothing was created by that first attempt.
 *
 * Three outcomes, kept distinct because the UI must say different things about each:
 *   resolved                       the server answered 201 with the new connector; it exists.
 *   ConnectorRegistrationRejected  the server answered 4xx: the request was refused and nothing was created.
 *   ConnectorRegistrationOutcomeUnknown  no answer (network failure, timeout), a server error, or a success response
 *                                  that could not be read: the connector MAY exist. Never "it was not created".
 */

/** One `errors[]` entry of the standard envelope. Only `message` is ever shown; nothing is echoed from the request. */
export interface RegistrationError {
  code: string;
  message: string;
  field?: string | null;
}

export class ConnectorRegistrationRejectedError extends Error {
  readonly status: number;
  readonly errors: RegistrationError[];

  constructor(status: number, errors: RegistrationError[]) {
    super(`Connector registration was refused (${status}).`);
    this.name = 'ConnectorRegistrationRejectedError';
    this.status = status;
    this.errors = errors;
  }
}

export class ConnectorRegistrationOutcomeUnknownError extends Error {
  constructor() {
    super('The outcome of the connector registration is unknown.');
    this.name = 'ConnectorRegistrationOutcomeUnknownError';
  }
}

async function errorsOf(response: Response): Promise<RegistrationError[]> {
  try {
    const body = (await response.json()) as { errors?: RegistrationError[] };
    return Array.isArray(body.errors) ? body.errors : [];
  } catch {
    return [];
  }
}

export async function registerConnector(request: RegisterConnectorRequest): Promise<Connector> {
  let response: Response;
  try {
    response = await apiFetch('/v1/connectors', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(request),
    });
  } catch {
    // The request may have reached the server before the connection failed.
    throw new ConnectorRegistrationOutcomeUnknownError();
  }

  if (response.ok) {
    try {
      const body = (await response.json()) as { data?: Connector };
      if (body.data && typeof body.data.connector_id === 'string' && body.data.connector_id.length > 0) {
        return body.data;
      }
    } catch {
      // fall through: the server said yes, but which connector it created cannot be read.
    }
    throw new ConnectorRegistrationOutcomeUnknownError();
  }

  // 408 is a gateway / proxy timeout, which says nothing about whether the API handled the request.
  if (response.status >= 400 && response.status < 500 && response.status !== 408) {
    throw new ConnectorRegistrationRejectedError(response.status, await errorsOf(response));
  }

  throw new ConnectorRegistrationOutcomeUnknownError();
}
