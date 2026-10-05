import { useCallback, useEffect, useRef, useState } from 'react';
import {
  Button, MessageBar, MessageBarBody, Spinner, Text, Tooltip,
} from '@fluentui/react-components';
import {
  ArrowSyncRegular, DatabaseSearchRegular, WifiWarningRegular,
} from '@fluentui/react-icons';
import { ApiError, messageForStatus } from '@/auth/apiClient';
import { useConnectorStyles } from '@/components/connectorStyles';
import { useConnectorPermissions } from '@/hooks/useConnectorPermissions';
import { getConnectorCapabilities } from '@/services/connectorReadApi';
import {
  runConnectorDiscovery, syncConnectorNow, testConnectorConnection,
} from '@/services/connectorExecutionApi';
import type { AdapterActionRowProps } from '@/connectors/adapterRegistry';
import type { ConnectorEventTypeCoverage } from '@/types/connectorExecution';

/**
 * THE GENERIC, CAPABILITY-DRIVEN ACTION ROW (AF-4).
 *
 * What a connector gets when its adapter has no registered action component of its own. It knows no source
 * system: everything it offers falls out of two independent answers, and an operation needs BOTH.
 *
 *   permission  — useConnectorPermissions (UX only; the API's ConnectorOperate policy is the boundary).
 *   capability  — GET /v1/connectors/{connectorId}/capabilities, the backend's per-connector truth.
 *
 * WHAT IT OFFERS, AND WHAT IT DELIBERATELY DOES NOT
 *   test_connection -> Test Connection     POST /v1/connectors/{id}/test-connection
 *   discovery       -> Run Discovery       POST /v1/connectors/{id}/discovery
 *   sync            -> Sync Now            POST /v1/connectors/{id}/sync   (no body; the server records Manual)
 *   incremental_sync   no button: it refines how Sync behaves, so it only changes the hint beneath the row.
 *   backfill           no button: the only backfill UI is Odoo's specialised drawer, and a generic one would be
 *                      new semantics. A connector that reports it simply gets no generic control for it.
 *   polling            no button and no scheduler control: scheduled execution is not a row action.
 *   anything else      ignored. An identifier this bundle does not know offers nothing.
 *
 * FAILS CLOSED. Until the capabilities answer arrives, and whenever it cannot be read, no operation is offered —
 * there is no fallback list, by source system or otherwise. Configure is not here: it stays on the connector row
 * behind canManage and never depends on this request.
 *
 * EXACT INSTANCE. Every request is addressed by `c.connector_id` from props. All state is local to this component,
 * and the page renders one per connector keyed by connector_id, so two same-source connectors never share a
 * capability answer, a pending operation or a result.
 *
 * NOTHING SENSITIVE. No operation takes a body or a credential; each uses what the server already holds for this
 * instance. Discovery's event-type coverage is reported, never repaired — declaring event types belongs to the
 * Add Connector verification step, not to a row button. No mutation is ever retried automatically.
 *
 * MESSAGES WRAP. The row lives in one table cell; every MessageBar here is `layout="multiline"` so its text, and the
 * Retry inside the capability alert, stay within the cell instead of running under the neighbouring columns (AF-5).
 *
 * NO AUTOMATIC LIST RELOAD AFTER AN OPERATION. The page's reload unmounts every row while it refetches, which
 * would erase the result the operator just asked for. A successful sync reports its completion through
 * onLatestSync instead, and the page's Reload refreshes health and counts on request. A 404 is the exception:
 * the connector is gone, so the list is reloaded and this row with it.
 */

const CAP_TEST = 'test_connection';
const CAP_DISCOVERY = 'discovery';
const CAP_SYNC = 'sync';
const CAP_INCREMENTAL = 'incremental_sync';

type CapabilityState =
  | { kind: 'loading' }
  | { kind: 'loaded'; capabilities: readonly string[] }
  | { kind: 'failed'; text: string; retryable: boolean };

type Operation = 'test' | 'discovery' | 'sync';

interface Feedback {
  intent: 'success' | 'warning' | 'error';
  text: string;
  details: string[];
}

const GONE_TEXT = 'This connector is no longer available. The connector list has been reloaded.';
const SESSION_TEXT = 'Your session could not be confirmed. Sign in again, then retry.';

/** Copy for a capabilities read that failed. Never names a policy, a tenant or another organization's data. */
function capabilityFailure(err: unknown): { text: string; retryable: boolean } {
  const status = err instanceof ApiError ? err.status : 0;
  if (status === 403) return { text: messageForStatus(403), retryable: false };
  if (status === 401) return { text: SESSION_TEXT, retryable: true };
  if (status === 409) {
    return { text: 'No operations are available: this connector’s source system is not supported here.', retryable: false };
  }
  return { text: 'Connector actions are unavailable: this connector’s capabilities could not be loaded.', retryable: true };
}

/** Copy for an operation the server refused or never answered. 404 is handled by the caller. */
function operationFailure(err: unknown, operation: string): Feedback {
  const status = err instanceof ApiError ? err.status : 0;
  if (status === 403) return { intent: 'error', text: messageForStatus(403), details: [] };
  if (status === 401) return { intent: 'error', text: SESSION_TEXT, details: [] };
  if (status === 409) {
    return {
      intent: 'error',
      text: `The ${operation} could not run in the connector’s current state. Review its configuration and try again.`,
      details: [],
    };
  }
  if (status >= 400 && status < 500 && status !== 408) {
    return { intent: 'error', text: `The ${operation} was refused.`, details: [] };
  }
  return {
    intent: 'warning',
    text: `The ${operation} result is unknown: the server did not give a usable answer. Use Reload to see the connector’s current state.`,
    details: [],
  };
}

function statusIntent(status: string): Feedback['intent'] {
  if (status === 'succeeded') return 'success';
  if (status === 'failed') return 'error';
  return 'warning';
}

export function GenericConnectorActionRow({ c, onRefresh, onLatestSync }: AdapterActionRowProps) {
  const styles = useConnectorStyles();
  const { canOperate } = useConnectorPermissions();
  const connectorId = c.connector_id;

  const [caps, setCaps] = useState<CapabilityState>({ kind: 'loading' });
  const [pending, setPending] = useState<Operation | null>(null);
  const [feedback, setFeedback] = useState<Feedback | null>(null);
  const [coverage, setCoverage] = useState<ConnectorEventTypeCoverage | null>(null);

  // Synchronous fence: a second activation in the same tick must not reach the network.
  const busy = useRef(false);
  // A response for an earlier load (or an unmounted row) must never land in this row's state.
  const loadGeneration = useRef(0);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  // The page passes a fresh closure on some renders; reading it through a ref keeps the capability effect keyed on
  // the connector alone, so a re-render can never become a request storm.
  const onRefreshRef = useRef(onRefresh);
  onRefreshRef.current = onRefresh;

  const loadCapabilities = useCallback(async () => {
    const generation = ++loadGeneration.current;
    const isStale = () => !mounted.current || generation !== loadGeneration.current;
    setCaps({ kind: 'loading' });
    try {
      const result = await getConnectorCapabilities(connectorId);
      if (isStale()) return;
      // An answer about some other connector is not an answer about this one.
      if (result.connector_id !== connectorId) {
        setCaps({ kind: 'failed', ...capabilityFailure(null) });
        return;
      }
      setCaps({ kind: 'loaded', capabilities: result.capabilities });
    } catch (err) {
      if (isStale()) return;
      if (err instanceof ApiError && err.status === 404) {
        setCaps({ kind: 'failed', text: GONE_TEXT, retryable: false });
        onRefreshRef.current();
        return;
      }
      setCaps({ kind: 'failed', ...capabilityFailure(err) });
    }
  }, [connectorId]);

  useEffect(() => {
    // Every generic action is a ConnectorOperate route. A role that can use none of them asks nothing.
    if (!canOperate) return;
    void loadCapabilities();
    return () => { loadGeneration.current += 1; };
  }, [canOperate, loadCapabilities]);

  if (!canOperate) return null;

  const supported = caps.kind === 'loaded' ? caps.capabilities : [];
  const canTest = supported.includes(CAP_TEST);
  const canDiscover = supported.includes(CAP_DISCOVERY);
  const canSync = supported.includes(CAP_SYNC);
  const incremental = canSync && supported.includes(CAP_INCREMENTAL);

  async function run(operation: Operation) {
    if (busy.current) return;
    busy.current = true;
    setPending(operation);
    setFeedback(null);
    setCoverage(null);
    try {
      if (operation === 'test') {
        const res = await testConnectorConnection(connectorId);
        if (!mounted.current) return;
        // Status decides the tone; verification itself is the configuration endpoint's to report.
        setFeedback({
          intent: statusIntent(res.status),
          text: res.status === 'failed' ? 'Connection test failed.'
            : res.status === 'succeeded' ? 'Connection test succeeded.'
              : `Connection test ${res.status.replace(/_/g, ' ')}.`,
          details: [res.message ?? '', ...(res.warnings ?? [])].filter(Boolean),
        });
      } else if (operation === 'discovery') {
        const res = await runConnectorDiscovery(connectorId);
        if (!mounted.current) return;
        if (res.status === 'failed') {
          setFeedback({ intent: 'error', text: 'Discovery failed.', details: [res.message ?? ''].filter(Boolean) });
        } else {
          setFeedback({
            intent: statusIntent(res.status),
            text: `Discovery completed: ${res.entities_discovered} discovered, ${res.entities_recommended_for_sync} recommended for sync.`,
            details: res.warnings ?? [],
          });
          setCoverage(res.event_type_coverage ?? null);
        }
      } else {
        const res = await syncConnectorNow(connectorId);
        if (!mounted.current) return;
        const skipped = res.duplicates_skipped > 0 ? `, ${res.duplicates_skipped} skipped` : '';
        const failed = res.failed_records > 0 ? `, ${res.failed_records} failed` : '';
        setFeedback({
          intent: statusIntent(res.status),
          text: `Sync ${res.status === 'succeeded' ? 'complete' : res.status.replace(/_/g, ' ')}: `
            + `${res.records_fetched} record(s) fetched, ${res.events_published} published${skipped}${failed}.`,
          details: [res.status === 'failed' ? res.message ?? '' : '', ...(res.warnings ?? [])].filter(Boolean),
        });
        if ((res.status === 'succeeded' || res.status === 'partially_succeeded') && res.completed_at) {
          onLatestSync(res.completed_at);
        }
      }
    } catch (err) {
      if (!mounted.current) return;
      if (err instanceof ApiError && err.status === 404) {
        setFeedback({ intent: 'error', text: GONE_TEXT, details: [] });
        onRefreshRef.current();
        return;
      }
      const label = operation === 'test' ? 'connection test' : operation;
      setFeedback(operationFailure(err, label));
    } finally {
      busy.current = false;
      if (mounted.current) setPending(null);
    }
  }

  const anyPending = pending !== null;

  return (
    <div data-testid={`generic-actions-${connectorId}`}>
      {caps.kind === 'loading' && (
        <div className={styles.actions} role="status" data-testid="generic-capabilities-loading">
          <Spinner size="tiny" />
          <Text className={styles.muted}>Loading available actions…</Text>
        </div>
      )}

      {caps.kind === 'failed' && (
        <MessageBar intent="warning" layout="multiline" className={styles.actionFeedback} role="alert" data-testid="generic-capabilities-error">
          <MessageBarBody style={{ fontSize: '12px' }}>
            {caps.text}
            {caps.retryable && (
              <>
                {' '}
                <Button
                  appearance="transparent"
                  size="small"
                  onClick={() => { void loadCapabilities(); }}
                  data-testid="generic-capabilities-retry"
                >
                  Retry
                </Button>
              </>
            )}
          </MessageBarBody>
        </MessageBar>
      )}

      {(canTest || canDiscover || canSync) && (
        <div className={styles.actions} data-testid="generic-operation-actions">
          {canTest && (
            <Tooltip content="Test connectivity with this connector’s stored configuration" relationship="description">
              <Button
                appearance="outline"
                size="small"
                icon={pending === 'test' ? <Spinner size="tiny" /> : <WifiWarningRegular />}
                onClick={() => { void run('test'); }}
                disabledFocusable={anyPending}
                aria-busy={pending === 'test'}
                data-testid="generic-test-btn"
              >
                {pending === 'test' ? 'Testing…' : 'Test Connection'}
              </Button>
            </Tooltip>
          )}

          {canDiscover && (
            <Tooltip content="Detect what this connector’s source exposes" relationship="description">
              <Button
                appearance="outline"
                size="small"
                icon={pending === 'discovery' ? <Spinner size="tiny" /> : <DatabaseSearchRegular />}
                onClick={() => { void run('discovery'); }}
                disabledFocusable={anyPending}
                aria-busy={pending === 'discovery'}
                data-testid="generic-discovery-btn"
              >
                {pending === 'discovery' ? 'Discovering…' : 'Run Discovery'}
              </Button>
            </Tooltip>
          )}

          {canSync && (
            <Tooltip content="Run a manual sync for this connector now" relationship="description">
              <Button
                appearance="outline"
                size="small"
                icon={pending === 'sync' ? <Spinner size="tiny" /> : <ArrowSyncRegular />}
                onClick={() => { void run('sync'); }}
                disabledFocusable={anyPending}
                aria-busy={pending === 'sync'}
                data-testid="generic-sync-btn"
              >
                {pending === 'sync' ? 'Syncing…' : 'Sync Now'}
              </Button>
            </Tooltip>
          )}
        </div>
      )}

      {canSync && (
        <Text className={styles.muted} block style={{ marginTop: '6px' }} data-testid="generic-action-hint">
          {incremental ? 'Sync Now fetches recent changes.' : 'Sync Now runs a manual sync.'}
        </Text>
      )}

      {/* One live region per row for operation outcomes, so a result is announced, not only coloured. */}
      <div role="status" aria-live="polite" data-testid="generic-operation-status">
        {pending && <span className={styles.muted}>{pending === 'test' ? 'Testing connection…' : pending === 'discovery' ? 'Running discovery…' : 'Sync in progress…'}</span>}
      </div>

      {feedback && (
        <MessageBar
          intent={feedback.intent}
          layout="multiline"
          className={styles.actionFeedback}
          role={feedback.intent === 'error' ? 'alert' : 'status'}
          data-testid="generic-feedback"
          data-intent={feedback.intent}
        >
          <MessageBarBody style={{ fontSize: '12px' }}>
            {feedback.text}
            {feedback.details.length > 0 && (
              <ul style={{ margin: '4px 0 0', paddingLeft: '16px' }} data-testid="generic-feedback-details">
                {feedback.details.map((d, i) => <li key={i}>{d}</li>)}
              </ul>
            )}
          </MessageBarBody>
        </MessageBar>
      )}

      {coverage && coverage.status === 'covered' && (
        <Text className={styles.muted} block data-testid="generic-coverage-covered">
          The declared event types cover the next sync.
        </Text>
      )}
      {coverage && coverage.status === 'incomplete' && coverage.missing_event_types.length > 0 && (
        <MessageBar intent="warning" layout="multiline" className={styles.actionFeedback} role="alert" data-testid="generic-coverage-missing">
          <MessageBarBody style={{ fontSize: '12px' }}>
            Discovery found event types this connector has not declared. The next sync is refused until they are declared:
            <ul style={{ margin: '4px 0 0', paddingLeft: '16px' }}>
              {coverage.missing_event_types.map(t => <li key={t}>{t}</li>)}
            </ul>
          </MessageBarBody>
        </MessageBar>
      )}
      {coverage && coverage.status !== 'covered'
        && !(coverage.status === 'incomplete' && coverage.missing_event_types.length > 0) && (
        <Text className={styles.muted} block data-testid="generic-coverage-unavailable">
          Event coverage could not be confirmed ({coverage.status.replace(/_/g, ' ')}).
        </Text>
      )}
    </div>
  );
}
