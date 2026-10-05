import { useCallback, useEffect, useLayoutEffect, useRef, useState, type Ref } from 'react';
import {
  Button, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle,
  MessageBar, MessageBarBody, Spinner, Text, makeStyles, tokens,
} from '@fluentui/react-components';
import { ApiError, messageForStatus } from '@/auth/apiClient';
import { fetchConfiguration } from '@/services/connectorConfigurationApi';
import { runConnectorDiscovery, testConnectorConnection } from '@/services/connectorExecutionApi';
import {
  DeclarationUpdateRejectedError, readConnectorEventTypeDefinitions, replaceConnectorEventTypeDefinitions,
} from '@/services/connectorDeclarationApi';
import { mergeAdditiveDeclaration, resolveMissingEventTypes } from '@/connectors/connectorDeclarationRepair';
import { configurationUiState } from '@/auth/connectorConfigurationState';
import type { ConfigurationResponse } from '@/types/connectorConfiguration';
import type { ConnectorDiscoveryResult, ConnectorTestConnectionResult } from '@/types/connectorExecution';
import type { ConnectorType } from '@/types/connectorType';

const useStyles = makeStyles({
  surface: { maxWidth: 'min(600px, calc(100vw - 32px))' },
  content: { display: 'flex', flexDirection: 'column', gap: '12px', maxHeight: '65vh', overflowY: 'auto' },
  section: { display: 'flex', flexDirection: 'column', gap: '8px' },
  heading: { fontWeight: tokens.fontWeightSemibold, margin: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
  list: { margin: '4px 0 0', paddingLeft: '20px', overflowWrap: 'anywhere' },
  row: { display: 'flex', gap: '8px', flexWrap: 'wrap' },
});

/** What the workflow can truthfully say when it ends — reported to the caller for its closing notice. */
export interface VerificationSummary {
  verified: boolean;
  discoveryCompleted: boolean;
  /** Missing event types Discovery reported that are still undeclared at the end. */
  undeclaredMissing: boolean;
  declarationsAdded: string[];
}

interface Props {
  connectorId: string;
  /** The catalog entry the connector was registered from — the only source of capabilities and event definitions. */
  connectorType: ConnectorType;
  open: boolean;
  onFinish: (summary: VerificationSummary) => void;
  onEditConfiguration: () => void;
  /** The connector is gone (404): the flow ends. */
  onGone: () => void;
  onConnectorsChanged?: () => void;
  surfaceRef?: Ref<HTMLDivElement>;
}

type Feedback = { intent: 'success' | 'warning' | 'error'; text: string; details?: string[] } | null;

type Coverage =
  | { kind: 'none' }
  | { kind: 'covered' }
  | { kind: 'missing'; missing: string[]; resolution: ReturnType<typeof resolveMissingEventTypes> }
  | { kind: 'unavailable'; status: string };

/**
 * AF-3 — ADD CONNECTOR: VERIFY → optional DISCOVERY → optional, EXPLICIT DECLARATION REPAIR.
 *
 * Every operation is one explicit activation → one request, fenced while pending, never retried and never chained:
 * Test Connection does not start Discovery, Discovery does not change the declaration, and a repair does not re-run
 * Discovery. Nothing here runs a sync or a backfill.
 *
 * THE SERVER IS THE AUTHORITY ON VERIFICATION. The configuration's `configuration_verified` (verified revision ==
 * current revision, nothing pending) is re-read after every test and decides whether Discovery is offered; a test's HTTP
 * success alone never does. This dialog keeps no verified flag across openings: each opening reads the current state.
 *
 * Operations address the connector by `connector_id` only and carry no body: Test and Discovery use the configuration
 * and secrets the server already holds. Offered operations come from the registered type's server-owned capabilities.
 */
export function ConnectorVerificationDialog({
  connectorId, connectorType, open, onFinish, onEditConfiguration, onGone, onConnectorsChanged, surfaceRef,
}: Props) {
  const styles = useStyles();
  const busy = useRef(false);
  const [pending, setPending] = useState<null | 'loading' | 'testing' | 'discovering' | 'declaring'>('loading');
  const [configuration, setConfiguration] = useState<ConfigurationResponse | null>(null);
  const [stateError, setStateError] = useState<string | null>(null);
  const [testFeedback, setTestFeedback] = useState<Feedback>(null);
  const [testRan, setTestRan] = useState(false);
  const [discoveryFeedback, setDiscoveryFeedback] = useState<Feedback>(null);
  const [discoveryRan, setDiscoveryRan] = useState(false);
  const [coverage, setCoverage] = useState<Coverage>({ kind: 'none' });
  const [declarationFeedback, setDeclarationFeedback] = useState<Feedback>(null);
  const [declarationLocked, setDeclarationLocked] = useState(false);
  const [declarationsAdded, setDeclarationsAdded] = useState<string[]>([]);
  // Declare is removed once the declaration is settled (locked). If it held focus, focus would fall out of the dialog;
  // Finish, the next action, receives it instead.
  const finishButton = useRef<HTMLButtonElement>(null);
  useLayoutEffect(() => {
    if (declarationLocked && !document.activeElement?.closest('[role="dialog"]')) finishButton.current?.focus();
  }, [declarationLocked]);

  const supportsTest = connectorType.capabilities.includes('test_connection');
  const supportsDiscovery = connectorType.capabilities.includes('discovery');
  const verified = configuration?.configuration_verified === true;
  const uiState = configuration ? configurationUiState(configuration) : null;

  /** Re-reads the authoritative configuration state. A failed read means "not known to be verified". */
  const refreshState = useCallback(async (): Promise<boolean> => {
    try {
      const { configuration: current } = await fetchConfiguration(connectorId);
      setConfiguration(current);
      setStateError(null);
      return current.configuration_verified === true;
    } catch (err) {
      if (err instanceof ApiError && err.status === 404) { onGone(); return false; }
      setConfiguration(null);
      setStateError('The connector’s current verification state could not be read.');
      return false;
    }
  }, [connectorId, onGone]);

  useEffect(() => {
    if (!open) return;
    let current = true;
    busy.current = true;
    setPending('loading');
    void refreshState().finally(() => { if (current) { busy.current = false; setPending(null); } });
    return () => { current = false; };
  }, [open, refreshState]);

  /** Shared HTTP-failure copy (404 is handled by each caller: it ends the flow). Nothing is ever retried here. */
  function failureFeedback(err: unknown, operation: string): Feedback {
    const status = err instanceof ApiError ? err.status : 0;
    if (status === 403) return { intent: 'error', text: messageForStatus(403) };
    if (status === 401) return { intent: 'error', text: 'Your session could not be confirmed. Sign in again, then retry.' };
    if (status === 409) {
      return { intent: 'error', text: `The ${operation} could not run in the connector’s current state. Review its configuration and try again.` };
    }
    if (status >= 400 && status < 500 && status !== 408) return { intent: 'error', text: `The ${operation} was refused.` };
    return {
      intent: 'warning',
      text: `The ${operation} result is unknown: the server did not give a usable answer. The connector’s current state has been reloaded.`,
    };
  }

  async function testConnection() {
    if (busy.current || !supportsTest) return;
    busy.current = true;
    setPending('testing');
    setTestFeedback(null);
    setDiscoveryFeedback(null);
    setCoverage({ kind: 'none' });
    try {
      let result: ConnectorTestConnectionResult | null = null;
      let failure: Feedback = null;
      try {
        result = await testConnectorConnection(connectorId);
      } catch (err) {
        if (err instanceof ApiError && err.status === 404) { onGone(); return; }
        failure = failureFeedback(err, 'connection test');
      }
      setTestRan(true);
      onConnectorsChanged?.();
      // Whatever the HTTP outcome, the server's state decides what is verified now.
      const nowVerified = await refreshState();
      if (failure || !result) { setTestFeedback(failure); return; }
      if (result.status === 'failed') {
        setTestFeedback({ intent: 'error', text: 'Connection test failed.', details: [result.message ?? ''].filter(Boolean) });
      } else if (nowVerified) {
        setTestFeedback({ intent: 'success', text: 'Connection verified.', details: result.warnings });
      } else {
        setTestFeedback({
          intent: 'warning',
          text: 'The source answered, but the current configuration is not verified. Test again.',
          details: [result.message ?? '', ...result.warnings].filter(Boolean),
        });
      }
    } finally {
      busy.current = false;
      setPending(null);
    }
  }

  async function runDiscovery() {
    if (busy.current || !supportsDiscovery || !verified) return;
    busy.current = true;
    setPending('discovering');
    setDiscoveryFeedback(null);
    setDeclarationFeedback(null);
    setCoverage({ kind: 'none' });
    try {
      let result: ConnectorDiscoveryResult;
      try {
        result = await runConnectorDiscovery(connectorId);
      } catch (err) {
        if (err instanceof ApiError && err.status === 404) { onGone(); return; }
        setDiscoveryFeedback(failureFeedback(err, 'discovery'));
        onConnectorsChanged?.();
        await refreshState();
        return;
      }
      setDiscoveryRan(true);
      onConnectorsChanged?.();
      if (result.status === 'failed') {
        setDiscoveryFeedback({ intent: 'error', text: 'Discovery failed.', details: [result.message ?? ''].filter(Boolean) });
        return;
      }
      setDiscoveryFeedback({
        intent: result.status === 'succeeded' ? 'success' : 'warning',
        text: `Discovery completed: ${result.entities_discovered} discovered, ${result.entities_recommended_for_sync} recommended for sync.`,
        details: result.warnings,
      });
      const report = result.event_type_coverage;
      if (!report) setCoverage({ kind: 'none' });
      else if (report.status === 'covered') setCoverage({ kind: 'covered' });
      else if (report.status === 'incomplete' && report.missing_event_types.length > 0) {
        setDeclarationLocked(false);
        setCoverage({
          kind: 'missing',
          missing: report.missing_event_types,
          resolution: resolveMissingEventTypes(report.missing_event_types, connectorType.declarable_event_types),
        });
      } else setCoverage({ kind: 'unavailable', status: report.status });
    } finally {
      busy.current = false;
      setPending(null);
    }
  }

  async function declareMissing() {
    if (busy.current || declarationLocked || coverage.kind !== 'missing' || !coverage.resolution.ok) return;
    const missingDefinitions = coverage.resolution.definitions;
    busy.current = true;
    setPending('declaring');
    setDeclarationFeedback(null);
    try {
      // The CURRENT declaration, read now from the server — never the wizard's registration-time copy.
      let current;
      try {
        current = await readConnectorEventTypeDefinitions(connectorId);
      } catch (err) {
        if (err instanceof ApiError && err.status === 404) { onGone(); return; }
        setDeclarationFeedback({ intent: 'error', text: 'The connector’s current declaration could not be read, so nothing was changed.' });
        return;
      }
      const merged = mergeAdditiveDeclaration(current, missingDefinitions);
      if (merged.added.length === 0) {
        setDeclarationFeedback({ intent: 'success', text: 'These event types are already declared. Nothing was changed.' });
        setDeclarationLocked(true);
        return;
      }
      try {
        await replaceConnectorEventTypeDefinitions(connectorId, merged.definitions);
      } catch (err) {
        onConnectorsChanged?.();
        if (err instanceof DeclarationUpdateRejectedError) {
          if (err.status === 404) { onGone(); return; }
          if (err.status === 403) setDeclarationFeedback({ intent: 'error', text: messageForStatus(403) });
          else if (err.status === 422 || err.status === 400) {
            setDeclarationFeedback({
              intent: 'error', text: 'The declaration was not changed. The server did not accept it:',
              details: err.errors.map(e => e.message).filter(m => typeof m === 'string' && m.length > 0),
            });
          } else if (err.status === 409) {
            setDeclarationFeedback({
              intent: 'error',
              text: 'The declaration was not changed: the connector changed at the same time. Run Discovery again to check coverage.',
            });
            setDeclarationLocked(true);
          } else setDeclarationFeedback({ intent: 'error', text: 'The declaration was not changed.' });
        } else {
          // Unknown outcome: never re-send. Discovery again is how the user learns the current coverage.
          setDeclarationFeedback({
            intent: 'warning',
            text: 'We could not confirm whether the declaration was updated. Run Discovery again to check coverage before declaring again.',
          });
          setDeclarationLocked(true);
        }
        return;
      }
      onConnectorsChanged?.();
      setDeclarationsAdded(prev => [...prev, ...merged.added]);
      setDeclarationLocked(true);
      setDeclarationFeedback({ intent: 'success', text: 'Declarations updated. Added:', details: merged.added });
    } finally {
      busy.current = false;
      setPending(null);
    }
  }

  function finish() {
    if (busy.current) return;
    onFinish({
      verified,
      discoveryCompleted: discoveryRan,
      undeclaredMissing: coverage.kind === 'missing' && !(declarationLocked && declarationFeedback?.intent === 'success'),
      declarationsAdded,
    });
  }

  function renderFeedback(feedback: Feedback, testId: string) {
    if (!feedback) return null;
    return (
      <MessageBar intent={feedback.intent} role={feedback.intent === 'success' ? 'status' : 'alert'} data-testid={testId}>
        <MessageBarBody>
          {feedback.text}
          {feedback.details && feedback.details.length > 0 && (
            <ul className={styles.list}>{feedback.details.map((d, i) => <li key={i}>{d}</li>)}</ul>
          )}
        </MessageBarBody>
      </MessageBar>
    );
  }

  const isBusy = pending !== null;
  // PENDING KEEPS FOCUS. Busy actions are `disabledFocusable`, not `disabled`: a natively disabled button drops the
  // keyboard focus it was activated with, and the modal's focus restorer then moved it OUT of this dialog (real-browser
  // finding, AF-5). Activation is still refused while busy, by Fluent and by the `busy` guard in every handler.
  const statusText = !configuration
    ? null
    : verified ? 'Connection verified.'
      : testRan ? 'Connection not verified.' : 'Configured, not yet tested.';

  return (
    <Dialog open={open} onOpenChange={(_, d) => { if (!d.open) finish(); }}>
      <DialogSurface ref={surfaceRef} className={styles.surface} aria-describedby="verify-connector-description">
        <DialogBody>
          <DialogTitle>Verify connector</DialogTitle>
          <DialogContent className={styles.content}>
            <Text id="verify-connector-description">
              Test the saved configuration, then optionally run Discovery. Nothing here syncs data.
            </Text>

            {pending === 'loading' && (
              <div role="status" data-testid="verify-loading"><Spinner size="tiny" label="Reading the connector’s state…" /></div>
            )}
            {stateError && (
              <MessageBar intent="error" role="alert" data-testid="verify-state-error"><MessageBarBody>{stateError}</MessageBarBody></MessageBar>
            )}

            <section aria-labelledby="verify-heading" className={styles.section} data-testid="verify-section">
              <Text as="h3" id="verify-heading" className={styles.heading}>Connection</Text>
              {statusText && <Text role="status" data-testid="verify-status">{statusText}</Text>}
              {uiState && !uiState.testable && (
                <MessageBar intent="warning" data-testid="verify-not-testable">
                  <MessageBarBody>{uiState.headline}{uiState.detail ? ` — ${uiState.detail}` : ''}</MessageBarBody>
                </MessageBar>
              )}
              {!supportsTest && (
                <Text className={styles.muted} data-testid="verify-unsupported">
                  This connector type does not offer Test Connection, so it cannot be verified here.
                </Text>
              )}
              {pending === 'testing' && (
                <div role="status" data-testid="verify-testing"><Spinner size="tiny" label="Testing connection…" /></div>
              )}
              {renderFeedback(testFeedback, 'verify-test-result')}
            </section>

            {verified && supportsDiscovery && (
              <section aria-labelledby="discovery-heading" className={styles.section} data-testid="discovery-section">
                <Text as="h3" id="discovery-heading" className={styles.heading}>Discovery (optional)</Text>
                <Text className={styles.muted}>
                  Discover what this source offers and check that the connector declares every event type its next run can emit.
                </Text>
                {pending === 'discovering' && (
                  <div role="status" data-testid="discovery-running"><Spinner size="tiny" label="Running discovery…" /></div>
                )}
                {renderFeedback(discoveryFeedback, 'discovery-result')}
                {coverage.kind === 'covered' && (
                  <Text role="status" data-testid="coverage-covered">The declared event types cover the next run.</Text>
                )}
                {coverage.kind === 'unavailable' && (
                  <MessageBar intent="warning" role="alert" data-testid="coverage-unavailable">
                    <MessageBarBody>Event coverage could not be confirmed ({coverage.status.replace(/_/g, ' ')}).</MessageBarBody>
                  </MessageBar>
                )}
                {coverage.kind === 'missing' && (
                  <section aria-labelledby="missing-heading" className={styles.section} data-testid="coverage-missing">
                    <Text as="h4" id="missing-heading" className={styles.heading}>Event types not yet declared</Text>
                    <Text className={styles.muted}>
                      The next sync will be refused until these are declared. Nothing is declared unless you choose to.
                    </Text>
                    <ul aria-labelledby="missing-heading" className={styles.list} data-testid="missing-event-types">
                      {coverage.missing.map(t => <li key={t}>{t}</li>)}
                    </ul>
                    {!coverage.resolution.ok && (
                      <MessageBar intent="error" role="alert" data-testid="coverage-unknown-types">
                        <MessageBarBody>
                          Discovery reported event types this connector type does not describe, so they cannot be declared here:
                          <ul className={styles.list}>{coverage.resolution.unknown.map(t => <li key={t}>{t}</li>)}</ul>
                        </MessageBarBody>
                      </MessageBar>
                    )}
                    {pending === 'declaring' && (
                      <div role="status" data-testid="declaration-pending"><Spinner size="tiny" label="Updating declarations…" /></div>
                    )}
                    {renderFeedback(declarationFeedback, 'declaration-result')}
                  </section>
                )}
              </section>
            )}
          </DialogContent>
          <DialogActions className={styles.row}>
            <Button appearance="secondary" disabledFocusable={isBusy} onClick={() => { if (!busy.current) onEditConfiguration(); }}
                    data-testid="verify-edit-configuration">
              Edit configuration
            </Button>
            {supportsTest && (
              <Button appearance={verified ? 'secondary' : 'primary'} disabled={uiState ? !uiState.testable : true} disabledFocusable={isBusy}
                      onClick={() => { void testConnection(); }} data-testid="verify-test-connection">
                {testRan && !verified ? 'Retry Test Connection' : 'Test Connection'}
              </Button>
            )}
            {verified && supportsDiscovery && (
              <Button appearance="secondary" disabledFocusable={isBusy} onClick={() => { void runDiscovery(); }} data-testid="discovery-run">
                {discoveryRan ? 'Run Discovery again' : 'Run Discovery'}
              </Button>
            )}
            {verified && coverage.kind === 'missing' && coverage.resolution.ok && !declarationLocked && (
              <Button appearance="primary" disabledFocusable={isBusy} onClick={() => { void declareMissing(); }} data-testid="declare-missing">
                Declare missing event types
              </Button>
            )}
            <Button ref={finishButton} appearance={verified ? 'primary' : 'secondary'} disabledFocusable={isBusy} onClick={finish}
                    data-testid="verify-finish">
              Finish
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}
