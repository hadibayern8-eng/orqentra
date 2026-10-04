import { apiGet } from '@/auth/apiClient';
import type { ConnectorType } from '@/types/connectorType';

/**
 * AC-0 — the connector registration catalog: `GET /v1/connector-types` (ConnectorManage).
 *
 * THE ONLY SOURCE OF ADDABLE CONNECTOR TYPES. The dashboard keeps no list of its own: what may be added, in what order,
 * with which choices and defaults, is whatever the server's adapter registry says. Read only — it creates nothing.
 * Errors surface as the shared `ApiError` (status preserved), after the client's usual single-flight token refresh.
 */
export async function fetchConnectorTypes(): Promise<ConnectorType[]> {
  return (await apiGet<ConnectorType[]>('/v1/connector-types')) ?? [];
}
