import type {
  ConnectorTestConnectionResult,
  ConnectorDiscoveryResult,
  ConnectorSyncExecutionResult,
  ConnectorBackfillRequest,
  ConnectorBackfillResult,
} from '@/types/connectorExecution';
import { apiFetch, apiSend } from '@/auth/apiClient';

/**
 * GENERIC CONNECTOR EXECUTION CLIENT.
 *
 * Every function here takes a connectorId and puts it in the PATH. That is the entire reason this
 * module exists: it replaces helpers that addressed operations by source system
 * (`/v1/connectors/odoo/test-connection`), which cannot name WHICH Odoo connector to run when a
 * tenant has more than one.
 *
 * The route names are the backend's, verbatim — see ConnectorExecutionController:
 *   POST /v1/connectors/{connectorId}/test-connection
 *   POST /v1/connectors/{connectorId}/discovery
 *   POST /v1/connectors/{connectorId}/sync
 *   POST /v1/connectors/{connectorId}/backfill
 *
 * Note `discovery`, not `discovery/run`, and `sync`, not `sync-now`: the generic controller names
 * these differently from the retired Odoo ones, and guessing would produce a 404 that looks like a
 * missing connector.
 *
 * No function takes an organization id. The tenant comes from the token's `org` claim server-side,
 * and the connector is looked up by (connectorId, organization) TOGETHER — so a connector owned by
 * another tenant is a 404, indistinguishable from one that does not exist.
 *
 * None of these accepts credentials. Each operation uses whatever that instance already has
 * stored, which is what keeps two Odoo connectors from ever testing each other's credential.
 */

/** Validates stored credentials and reachability. Produces no events. */
export async function testConnectorConnection(
  connectorId: string,
): Promise<ConnectorTestConnectionResult> {
  return apiSend<ConnectorTestConnectionResult>(
    `/v1/connectors/${connectorId}/test-connection`, 'POST',
  );
}

/**
 * Enumerates what exists on this instance's source system and persists the result against THIS
 * connector. The generic response carries the entity summary; the richer persisted snapshot
 * (modules, sync plan, timezone) is still read separately, because no generic read route for it
 * exists yet.
 */
export async function runConnectorDiscovery(
  connectorId: string,
): Promise<ConnectorDiscoveryResult> {
  return apiSend<ConnectorDiscoveryResult>(`/v1/connectors/${connectorId}/discovery`, 'POST');
}

/**
 * Runs a sync for this instance. Takes no body — the generic contract's only field is the trigger,
 * and an API-invoked sync is Manual by definition. "Scheduled" belongs to the background poller
 * and must not be something a client can claim, since sync history uses it to tell automated runs
 * from user-initiated ones.
 */
export async function syncConnectorNow(
  connectorId: string,
): Promise<ConnectorSyncExecutionResult> {
  return apiSend<ConnectorSyncExecutionResult>(`/v1/connectors/${connectorId}/sync`, 'POST');
}

/**
 * Re-derives or repairs previously ingested history for this instance.
 *
 * ConnectorManage, not Operate — force_republish republishes every record regardless of dedup
 * state and reset_sync_state clears the dedup tables, both unbounded and downstream-visible.
 *
 * Surfaces the server's own error message when present, because it names which units failed
 * rather than a bare status code.
 */
export async function backfillConnector(
  connectorId: string,
  request: ConnectorBackfillRequest,
): Promise<ConnectorBackfillResult> {
  const res = await apiFetch(`/v1/connectors/${connectorId}/backfill`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
  });
  if (!res.ok) {
    const errJson = (await res.json().catch(() => null)) as
      | { errors?: Array<{ message: string }> }
      | null;
    throw new Error(errJson?.errors?.[0]?.message ?? `Backfill failed: ${res.status}`);
  }
  const json = (await res.json()) as { data: ConnectorBackfillResult };
  return json.data;
}
