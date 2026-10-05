import type {
  ConnectorSyncRun,
  ConnectorHistoryPageResult,
  ConnectorDiscoverySnapshot,
  ConnectorCapabilitiesResult,
} from '@/types/connectorRead';
import { apiFetch, ApiError, messageForStatus } from '@/auth/apiClient';

/**
 * GENERIC CONNECTOR READ CLIENT (Phase C+1-D).
 *
 * Every function here takes a connectorId and puts it in the PATH — the same rule
 * connectorExecutionApi.ts follows, and for the same reason: a route addressed by source system
 * (`/v1/connectors/odoo/sync-history`) cannot say WHICH Odoo connector it means once a tenant has
 * more than one, and it resolves that ambiguity silently.
 *
 * The route names are the backend's, verbatim — see ConnectorReadController:
 *   GET /v1/connectors/{connectorId}/sync-history
 *   GET /v1/connectors/{connectorId}/discovery
 *   GET /v1/connectors/{connectorId}/capabilities   (ConnectorsController, ConnectorRead)
 *
 * THIS MODULE IS SOURCE-AGNOSTIC AND STAYS THAT WAY. Odoo's discovery-detail route lives in
 * services/connectorsApi.ts with the rest of the Odoo-specific client, because putting an
 * `/odoo/` path in a module named "generic" is how a generic layer stops being generic.
 *
 * No function takes an organization id. The tenant comes from the token's `org` claim server-side,
 * and the connector is looked up by (connectorId, organization) TOGETHER — so a connector owned by
 * another tenant is a 404, indistinguishable from one that does not exist.
 */

/** Options for one page of history. Both are optional; omitting them accepts the server default. */
export interface ConnectorSyncHistoryOptions {
  /** Page size. Omit to accept the server's own default (20) rather than pinning it client-side. */
  limit?: number;
  /** Opaque cursor from a previous page's `cursor`. Never constructed or parsed by the client. */
  cursor?: string;
}

/**
 * One page of sync history for exactly this connector instance, newest first.
 *
 * Uses apiFetch rather than apiGet because this route's `pagination` envelope carries `has_more`
 * and the next cursor, and apiGet returns only `data` — discarding exactly the information that
 * makes truncation honest.
 *
 * Errors reuse the shared client's own ApiError and messageForStatus, so a failed read is
 * indistinguishable from one thrown by apiGet and the 403 copy exists in exactly one place.
 */
export async function getConnectorSyncHistory(
  connectorId: string,
  options?: ConnectorSyncHistoryOptions,
): Promise<ConnectorHistoryPageResult> {
  const params = new URLSearchParams();
  if (options?.limit !== undefined) params.set('limit', String(options.limit));
  if (options?.cursor !== undefined) params.set('cursor', options.cursor);

  // No trailing "?" when nothing was supplied — the default request is the bare route.
  const query = params.toString();
  const path = query
    ? `/v1/connectors/${connectorId}/sync-history?${query}`
    : `/v1/connectors/${connectorId}/sync-history`;

  const res = await apiFetch(path);
  if (!res.ok) throw new ApiError(messageForStatus(res.status), res.status);

  const json = (await res.json()) as {
    data?: ConnectorSyncRun[] | null;
    pagination?: { has_more?: boolean | null; cursor?: string | null } | null;
  };

  return {
    runs: json.data ?? [],
    hasMore: json.pagination?.has_more === true,
    cursor: json.pagination?.cursor ?? null,
  };
}

/**
 * The latest PERSISTED discovery snapshot for exactly this connector instance.
 *
 * Returns null when no snapshot has ever been persisted — the route answers 404 for that, and null
 * is the single representation of "absent" the UI already understands from the legacy helper this
 * replaces. Never runs discovery: that is POST on the same path, in connectorExecutionApi.ts.
 */
export async function getConnectorDiscovery(
  connectorId: string,
): Promise<ConnectorDiscoverySnapshot | null> {
  const res = await apiFetch(`/v1/connectors/${connectorId}/discovery`);
  if (res.status === 404) return null;
  if (!res.ok) throw new ApiError(messageForStatus(res.status), res.status);

  const json = (await res.json()) as { data: ConnectorDiscoverySnapshot };
  return json.data;
}

/**
 * What exactly this connector instance may currently be asked to do (AF-4).
 *
 * The backend is authoritative and this is a plain read: no fallback set is ever synthesised here. Any failure —
 * 403, 404, 409 UNSUPPORTED_CONNECTOR_SOURCE, a network error, or a payload whose `capabilities` is not a list of
 * strings — throws, so a caller cannot mistake "unknown" for "supports nothing" or for "supports everything".
 */
export async function getConnectorCapabilities(
  connectorId: string,
): Promise<ConnectorCapabilitiesResult> {
  const res = await apiFetch(`/v1/connectors/${connectorId}/capabilities`);
  if (!res.ok) throw new ApiError(messageForStatus(res.status), res.status);

  const json = (await res.json()) as { data?: ConnectorCapabilitiesResult | null };
  const data = json.data;
  if (!data || !Array.isArray(data.capabilities) || !data.capabilities.every(c => typeof c === 'string')) {
    throw new ApiError('The connector capabilities response was not usable.', res.status);
  }
  return data;
}
