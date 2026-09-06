import { apiFetch, ApiError } from '@/auth/apiClient';
import type {
  ConfigurationResponse,
  ConfigurationSchemaResponse,
  ConfigurationWithETag,
  ConfigurationWriteRequest,
  ConfigurationFieldError,
} from '@/types/connectorConfiguration';

/**
 * The generic connector configuration API.
 *
 * THREE ROUTES, ADDRESSED BY CONNECTOR ID. The retired `/v1/connectors/odoo/configure` and
 * `/v1/connectors/odoo/config` are 410 tombstones and are not called from anywhere in the
 * dashboard — a stale bundle may still hit them, which is exactly why the server answers rather
 * than relying on the UI having been updated.
 *
 * THE ETAG IS A CONCURRENCY TOKEN, NOT A CACHE HINT. The server emits `"cfg-1:<revision>"` on a
 * successful read and requires it back as a strong `If-Match` on write. It is echoed VERBATIM: a
 * reconstructed tag would be the client asserting a revision it never actually read.
 */

const configurationRoute = (connectorId: string) =>
  `/v1/connectors/${encodeURIComponent(connectorId)}/configuration`;

/** Raised when the connector moved underneath us. The caller must reload, never blind-retry. */
export class ConfigurationConflictError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ConfigurationConflictError';
  }
}

/** Raised for field-level validation the server refused. Carries per-field messages. */
export class ConfigurationValidationError extends Error {
  readonly errors: ConfigurationFieldError[];

  constructor(errors: ConfigurationFieldError[]) {
    super(errors[0]?.message ?? 'The configuration was rejected.');
    this.name = 'ConfigurationValidationError';
    this.errors = errors;
  }
}

/** Raised when the connector's OWNERSHIP STATE forbids the write (legacy, or frozen candidate). */
export class ConfigurationOwnershipError extends Error {
  readonly code: string;

  constructor(code: string, message: string) {
    super(message);
    this.name = 'ConfigurationOwnershipError';
    this.code = code;
  }
}

async function errorsOf(response: Response): Promise<ConfigurationFieldError[]> {
  try {
    const body = (await response.json()) as { errors?: ConfigurationFieldError[] };
    return body.errors ?? [];
  } catch {
    return [];
  }
}

/**
 * The connector's configuration CONTRACT: fields, types, constraints, and its ownership state.
 *
 * ConnectorRead — every tenant role may see what a connector needs, because the schema describes a
 * type and discloses no tenant data.
 */
export async function fetchConfigurationSchema(
  connectorId: string,
): Promise<ConfigurationSchemaResponse> {
  const response = await apiFetch(`${configurationRoute(connectorId)}/schema`);
  if (!response.ok) {
    throw new ApiError(`Configuration schema unavailable (${response.status})`, response.status);
  }
  const body = (await response.json()) as { data: ConfigurationSchemaResponse };
  return body.data;
}

/**
 * The connector's stored values, ownership state and secret STATE — plus the ETag needed to write.
 *
 * ConnectorManage: configuration values are operational detail (hosts, databases, accounts), so the
 * set of people who may see them is the set who may change them.
 */
export async function fetchConfiguration(connectorId: string): Promise<ConfigurationWithETag> {
  const response = await apiFetch(configurationRoute(connectorId));
  if (!response.ok) {
    throw new ApiError(`Configuration unavailable (${response.status})`, response.status);
  }
  const body = (await response.json()) as { data: ConfigurationResponse };
  return { configuration: body.data, etag: response.headers.get('ETag') };
}

/**
 * Full replacement of the non-secret document plus explicit secret intent.
 *
 * `ifMatch` is mandatory and is the tag from the read this edit was based on. The server answers
 * 428 when it is missing and 412 when it is stale — neither is retried here, because "apply this to
 * whatever is current" is precisely the behaviour the precondition exists to prevent.
 */
export async function saveConfiguration(
  connectorId: string,
  ifMatch: string,
  request: ConfigurationWriteRequest,
): Promise<ConfigurationWithETag> {
  const response = await apiFetch(configurationRoute(connectorId), {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json', 'If-Match': ifMatch },
    body: JSON.stringify(request),
  });

  if (response.status === 412 || response.status === 428) {
    throw new ConfigurationConflictError(
      'This connector changed while you were editing it. Its current configuration has been ' +
        'reloaded — review the values and save again.',
    );
  }

  if (response.status === 422) {
    throw new ConfigurationValidationError(await errorsOf(response));
  }

  if (response.status === 409) {
    const [first] = await errorsOf(response);
    throw new ConfigurationOwnershipError(
      first?.code ?? 'CONFIGURATION_CONFLICT',
      first?.message ?? 'This connector cannot be edited in its current state.',
    );
  }

  if (!response.ok) {
    throw new ApiError(`Configuration could not be saved (${response.status})`, response.status);
  }

  const body = (await response.json()) as { data: ConfigurationResponse };
  return { configuration: body.data, etag: response.headers.get('ETag') };
}
