import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Badge, Button, Checkbox, Dialog, DialogActions, DialogBody, DialogContent, DialogSurface, DialogTitle,
  DialogTrigger, MessageBar, MessageBarBody, Radio, RadioGroup, Spinner, Text, makeStyles, tokens,
} from '@fluentui/react-components';
import { AddRegular } from '@fluentui/react-icons';
import { ApiError, messageForStatus } from '@/auth/apiClient';
import { fetchConnectorTypes } from '@/services/connectorTypesApi';
import {
  ConnectorRegistrationRejectedError, registerConnector,
} from '@/services/connectorRegistrationApi';
import { buildRegistrationRequest, planRegistration } from '@/connectors/connectorRegistration';
import { ConnectorConfigurationPanel } from '@/components/ConnectorConfigurationPanel';
import { ConnectorVerificationDialog, type VerificationSummary } from '@/components/ConnectorVerificationDialog';
import type { ConnectorType } from '@/types/connectorType';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', alignItems: 'flex-end', gap: '8px', maxWidth: '100%' },
  notice: { maxWidth: 'min(520px, calc(100vw - 32px))' },
  surface: { maxWidth: 'min(560px, calc(100vw - 32px))' },
  content: { display: 'flex', flexDirection: 'column', gap: '12px', maxHeight: '60vh', overflowY: 'auto' },
  option: { display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap', overflowWrap: 'anywhere' },
  muted: { color: tokens.colorNeutralForeground3 },
  section: { display: 'flex', flexDirection: 'column', gap: '4px', margin: 0, padding: 0, border: 'none' },
  sectionTitle: { fontWeight: tokens.fontWeightSemibold },
  facts: { display: 'grid', gridTemplateColumns: 'max-content 1fr', columnGap: '12px', rowGap: '4px', margin: 0 },
  factValue: { margin: 0, overflowWrap: 'anywhere' },
  details: { margin: '4px 0 0', paddingLeft: '20px' },
});

type CatalogState =
  | { kind: 'loading' }
  | { kind: 'ready'; types: ConnectorType[] }
  | { kind: 'error'; message: string; retryable: boolean };

type Step = 'type' | 'review' | 'uncertain';

interface CreateError {
  message: string;
  details: string[];
}

interface Props {
  /** Re-reads the connector list through the page's existing loader. */
  onConnectorsChanged?: () => void;
}

const UNCERTAIN_MESSAGE =
  'We could not confirm whether the connector was created: the server did not give a usable answer, so the ' +
  'connector may or may not exist. The connector list has been refreshed. Check it before adding another ' +
  'connector, so you do not create a duplicate.';

/**
 * ADD CONNECTOR — AF-1 TYPE CHOICE + AF-2 REGISTRATION AND CONFIGURATION.
 *
 * TYPE → REVIEW → CREATE → CONFIGURE, and nothing after it: Test Connection, Discovery and declaration repair are AF-3.
 *
 * THE CATALOG IS THE ONLY TYPE LIST AND THE ONLY REGISTRATION SOURCE. Every entry `GET /v1/connector-types` returns is
 * offered in the server's order. The review shows what the selected entry says and lets the user choose only among the
 * values it offers; the POST body is built from that entry alone (see connectors/connectorRegistration). `source_system`
 * is the TYPE's identity — never a module path, and never used to find a connector INSTANCE.
 *
 * CREATE IS THE FIRST PERSISTENT MUTATION. Until then, closing changes nothing. One activation sends one POST; nothing
 * retries it. After a 201 the connector EXISTS — there is no client-side undo and no delete — so the workflow refreshes
 * the list (the connector is visible and recoverable from its row), then opens the existing generic configuration editor
 * for the returned `connector_id`, as a separate dialog after this one closes. When the server's answer is unusable the
 * outcome is reported as UNKNOWN, the list is refreshed, and this dialog offers no further Create.
 *
 * Nothing is kept outside component memory: recovery after a reload is the connector list and its row's Configure.
 * The caller renders this only for `canManage`; the API (`ConnectorManage`) remains the authorization boundary.
 */
export function AddConnectorDialog({ onConnectorsChanged }: Props) {
  const styles = useStyles();
  const [open, setOpen] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [catalog, setCatalog] = useState<CatalogState>({ kind: 'loading' });
  const [selected, setSelected] = useState<string>('');
  const [step, setStep] = useState<Step>('type');

  const [authMethod, setAuthMethod] = useState('');
  const [transportMode, setTransportMode] = useState('');
  const [optionalEventTypes, setOptionalEventTypes] = useState<ReadonlySet<string>>(new Set());

  const [creating, setCreating] = useState(false);
  // Synchronous guard: a second click or Enter in the same tick must not reach registerConnector.
  const inFlight = useRef(false);
  const [createError, setCreateError] = useState<CreateError | null>(null);
  const [createRefused, setCreateRefused] = useState(false);

  // After a 201: the connector this workflow created, by the id the SERVER returned.
  const [createdId, setCreatedId] = useState<string | null>(null);
  // The catalog ENTRY the connector was registered from: AF-3's only source of capabilities and event definitions.
  const [createdType, setCreatedType] = useState<ConnectorType | null>(null);
  const [configureOpen, setConfigureOpen] = useState(false);
  // Where the editor was opened from: right after Create (closing unsaved ends the flow) or from VERIFY (it returns).
  const configureOrigin = useRef<'create' | 'verify'>('create');
  const [verifyOpen, setVerifyOpen] = useState(false);
  // Each opening of VERIFY is a fresh instance: no verified flag survives a configuration edit.
  const [verifyKey, setVerifyKey] = useState(0);
  const [notice, setNotice] = useState<{ intent: 'info' | 'warning' | 'success'; text: string } | null>(null);
  // The next dialog opens only once the current one's surface has UNMOUNTED — never two modals at once — and one task
  // later, so the focus manager (Tabster, which tracks modal surfaces through DOM mutations) has processed the removed
  // modal before the next one takes focus; otherwise it can treat focus in the new dialog as focus outside the active
  // modal and pull it back to the page. A navigation deferral, not a retry: it can never re-send anything.
  const nextDialog = useRef<'configure' | 'verify' | null>(null);
  const openTimer = useRef<number | undefined>(undefined);
  const openNextWhenUnmounted = useCallback((surface: HTMLDivElement | null) => {
    if (surface !== null || nextDialog.current === null) return;
    const next = nextDialog.current;
    nextDialog.current = null;
    openTimer.current = window.setTimeout(() => {
      if (next === 'configure') setConfigureOpen(true);
      else { setVerifyKey(k => k + 1); setVerifyOpen(true); }
    }, 0);
  }, []);
  useEffect(() => () => window.clearTimeout(openTimer.current), []);

  useEffect(() => {
    if (!open) return;
    // Ignore a response that arrives after the dialog closed or a newer attempt started.
    let current = true;
    setCatalog({ kind: 'loading' });
    fetchConnectorTypes()
      .then(types => { if (current) setCatalog({ kind: 'ready', types }); })
      .catch((err: unknown) => {
        if (!current) return;
        const status = err instanceof ApiError ? err.status : 0;
        setCatalog(status === 403
          ? { kind: 'error', message: messageForStatus(403), retryable: false }
          : { kind: 'error', message: 'Connector types could not be loaded. Try again.', retryable: true });
      });
    return () => { current = false; };
  }, [open, attempt]);

  // The chosen catalog ENTRY (a type), looked up in the catalog response only.
  const selectedType = catalog.kind === 'ready'
    ? catalog.types.find(t => t.source_system === selected) ?? null
    : null;
  const plan = useMemo(() => (selectedType ? planRegistration(selectedType) : null), [selectedType]);
  const draft = selectedType && plan
    ? buildRegistrationRequest(selectedType, plan, { authMethod, transportMode, optionalEventTypes })
    : null;

  function resetWorkflow() {
    setSelected('');
    setCatalog({ kind: 'loading' });
    setStep('type');
    setAuthMethod('');
    setTransportMode('');
    setOptionalEventTypes(new Set());
    setCreateError(null);
    setCreateRefused(false);
  }

  function closeAddDialog() {
    setOpen(false);
    resetWorkflow();
  }

  function goToReview() {
    if (!selectedType) return;
    // One offered value is the server's decision and is shown read-only; several require an explicit choice.
    setAuthMethod(selectedType.auth_methods.length === 1 ? selectedType.auth_methods[0] : '');
    setTransportMode(selectedType.transport_modes.length === 1 ? selectedType.transport_modes[0] : '');
    setOptionalEventTypes(new Set());
    setCreateError(null);
    setCreateRefused(false);
    setStep('review');
  }

  function toggleOptional(eventType: string, checked: boolean) {
    setOptionalEventTypes(prev => new Set(
      checked ? [...prev, eventType] : [...prev].filter(e => e !== eventType),
    ));
  }

  async function create() {
    if (inFlight.current || !draft || !draft.ok || createRefused) return;
    inFlight.current = true;
    setCreating(true);
    setCreateError(null);
    try {
      const created = await registerConnector(draft.request);
      // The connector now EXISTS. Everything below is navigation; nothing here can undo the POST.
      onConnectorsChanged?.();
      setCreatedId(created.connector_id);
      setCreatedType(selectedType);
      setNotice(null);
      configureOrigin.current = 'create';
      nextDialog.current = 'configure';
      closeAddDialog();
    } catch (err) {
      if (err instanceof ConnectorRegistrationRejectedError) {
        if (err.status === 403) {
          setCreateError({ message: messageForStatus(403), details: [] });
          setCreateRefused(true);
        } else if (err.status === 401) {
          setCreateError({
            message: 'Your session could not be confirmed, so the connector was not created. Sign in again, then retry.',
            details: [],
          });
        } else if (err.status === 400 || err.status === 422) {
          setCreateError({
            message: 'The connector was not created. The server did not accept this registration:',
            details: err.errors.map(e => e.message).filter(m => typeof m === 'string' && m.length > 0),
          });
        } else if (err.status === 409) {
          setCreateError({
            message: 'The connector was not created because the request conflicts with the current state. Review it and try again.',
            details: [],
          });
        } else {
          setCreateError({ message: 'The connector was not created. Try again.', details: [] });
        }
      } else {
        // Unknown outcome: never claim it was not created, never resend. Show the persisted truth instead.
        onConnectorsChanged?.();
        setStep('uncertain');
      }
    } finally {
      inFlight.current = false;
      setCreating(false);
    }
  }

  /** The editor was closed WITHOUT a save in this opening. */
  function closeConfiguration() {
    if (configureOrigin.current === 'verify') {
      // Back to VERIFY, which re-reads the server's state.
      nextDialog.current = 'verify';
      setConfigureOpen(false);
      return;
    }
    setConfigureOpen(false);
    setNotice({ intent: 'info', text: 'The connector was created. You can finish configuration from its connector row.' });
  }

  /** A configuration save succeeded: the editor closes and VERIFY opens — never a test on the user's behalf. */
  function configurationSaved() {
    onConnectorsChanged?.();
    nextDialog.current = 'verify';
    setConfigureOpen(false);
  }

  function editConfigurationFromVerify() {
    configureOrigin.current = 'verify';
    nextDialog.current = 'configure';
    setVerifyOpen(false);
  }

  function finishVerification(summary: VerificationSummary) {
    setVerifyOpen(false);
    if (!summary.verified) {
      setNotice({ intent: 'info', text: 'The connector was created and configured. Its connection is not verified yet.' });
      return;
    }
    const parts = ['Connection verified.'];
    if (!summary.discoveryCompleted) parts.push('Discovery was not run.');
    else if (summary.undeclaredMissing) {
      parts.push('Discovery reported event types that are not declared yet; syncs are refused until they are declared.');
    } else parts.push('Discovery completed.');
    if (summary.declarationsAdded.length > 0) parts.push('Declarations updated.');
    setNotice({ intent: summary.undeclaredMissing ? 'warning' : 'success', text: parts.join(' ') });
  }

  function connectorGone() {
    nextDialog.current = null;
    setVerifyOpen(false);
    setConfigureOpen(false);
    onConnectorsChanged?.();
    setNotice({ intent: 'warning', text: 'This connector is no longer available.' });
  }

  const reviewBlocked = !draft || !draft.ok || createRefused;
  const description = step === 'type'
    ? 'Choose the system you want to connect.'
    : step === 'review' && selectedType
      ? `Review how the new ${selectedType.display_name} connector will be registered. Nothing is created until you select Create.`
      : 'The result of the last Create is not known.';

  return (
    <div className={styles.root}>
      <Dialog
        open={open}
        onOpenChange={(_, d) => {
          // While the one POST is in flight the dialog stays open: its outcome must be shown, not lost.
          if (!d.open && inFlight.current) return;
          if (d.open) {
            setNotice(null);
            setOpen(true);
          } else {
            if (step === 'uncertain') {
              setNotice({ intent: 'warning', text: 'Check the connector list before adding another connector.' });
            }
            closeAddDialog();
          }
        }}
      >
        <DialogTrigger disableButtonEnhancement>
          <Button appearance="primary" icon={<AddRegular />} data-testid="add-connector">
            Add Connector
          </Button>
        </DialogTrigger>
        <DialogSurface ref={openNextWhenUnmounted} className={styles.surface} aria-describedby="add-connector-description">
          <DialogBody>
            <DialogTitle>Add Connector</DialogTitle>
            <DialogContent className={styles.content}>
              <Text id="add-connector-description">{description}</Text>

              {step === 'type' && (
                <>
                  {catalog.kind === 'loading' && (
                    <div role="status" data-testid="connector-types-loading">
                      <Spinner size="small" label="Loading connector types…" />
                    </div>
                  )}

                  {catalog.kind === 'error' && (
                    <MessageBar intent="error" role="alert" data-testid="connector-types-error">
                      <MessageBarBody>{catalog.message}</MessageBarBody>
                    </MessageBar>
                  )}

                  {catalog.kind === 'ready' && catalog.types.length === 0 && (
                    <Text role="status" className={styles.muted} data-testid="connector-types-empty">
                      No connector types are currently available.
                    </Text>
                  )}

                  {catalog.kind === 'ready' && catalog.types.length > 0 && (
                    <RadioGroup
                      aria-label="Connector type"
                      value={selected}
                      onChange={(_, d) => setSelected(d.value)}
                      data-testid="connector-type-options"
                    >
                      {catalog.types.map(t => (
                        <Radio
                          key={t.source_system}
                          value={t.source_system}
                          data-testid={`connector-type-option-${t.source_system}`}
                          label={
                            <span className={styles.option}>
                              <span>{t.display_name}</span>
                              <Badge appearance="ghost" color="brand" style={{ textTransform: 'uppercase' }}>
                                {t.connector_type.replace(/_/g, ' ')}
                              </Badge>
                            </span>
                          }
                        />
                      ))}
                    </RadioGroup>
                  )}
                </>
              )}

              {step === 'review' && selectedType && plan && (
                <section aria-labelledby="add-connector-review-heading" data-testid="registration-review"
                         className={styles.content} style={{ maxHeight: 'none', overflowY: 'visible' }}>
                  <Text as="h3" id="add-connector-review-heading" className={styles.sectionTitle}>
                    Registration review
                  </Text>

                  <dl className={styles.facts} data-testid="registration-facts">
                    <dt>Connector type</dt>
                    <dd className={styles.factValue}>
                      {selectedType.display_name}{' '}
                      <Badge appearance="ghost" color="brand" style={{ textTransform: 'uppercase' }}>
                        {selectedType.connector_type.replace(/_/g, ' ')}
                      </Badge>
                    </dd>
                    {selectedType.auth_methods.length === 1 && (
                      <>
                        <dt>Authentication</dt>
                        <dd className={styles.factValue} data-testid="registration-auth-fixed">
                          {selectedType.auth_methods[0]} (set by the platform)
                        </dd>
                      </>
                    )}
                    {selectedType.transport_modes.length === 1 && (
                      <>
                        <dt>Transport</dt>
                        <dd className={styles.factValue} data-testid="registration-transport-fixed">
                          {selectedType.transport_modes[0]} (set by the platform)
                        </dd>
                      </>
                    )}
                    {transportMode === 'polling' && selectedType.default_polling_interval_sec != null && (
                      <>
                        <dt>Polling interval</dt>
                        <dd className={styles.factValue} data-testid="registration-polling-interval">
                          {selectedType.default_polling_interval_sec} seconds (platform default)
                        </dd>
                      </>
                    )}
                    <dt>Version</dt>
                    <dd className={styles.factValue}>{selectedType.registration_defaults.version}</dd>
                    <dt>Backfill</dt>
                    <dd className={styles.factValue}>
                      {selectedType.registration_defaults.backfill_supported ? 'Supported' : 'Not supported'}
                    </dd>
                    <dt>Incremental sync</dt>
                    <dd className={styles.factValue}>
                      {selectedType.registration_defaults.incremental_sync_supported ? 'Supported' : 'Not supported'}
                    </dd>
                    <dt>Retry and rate limits</dt>
                    <dd className={styles.factValue}>Platform defaults</dd>
                  </dl>

                  {selectedType.auth_methods.length > 1 && (
                    <RadioGroup
                      aria-label="Authentication method"
                      value={authMethod}
                      onChange={(_, d) => setAuthMethod(d.value)}
                      data-testid="registration-auth-options"
                    >
                      {selectedType.auth_methods.map(a => <Radio key={a} value={a} label={a} />)}
                    </RadioGroup>
                  )}

                  {selectedType.transport_modes.length > 1 && (
                    <RadioGroup
                      aria-label="Transport mode"
                      value={transportMode}
                      onChange={(_, d) => setTransportMode(d.value)}
                      data-testid="registration-transport-options"
                    >
                      {selectedType.transport_modes.map(t => <Radio key={t} value={t} label={t} />)}
                    </RadioGroup>
                  )}

                  {plan.eventTypes.length > 0 && (
                    <fieldset className={styles.section} data-testid="registration-event-types">
                      <legend className={styles.sectionTitle}>Event types</legend>
                      <Text size={200} className={styles.muted} id="registration-event-types-hint">
                        Required and default event types are always included. You can add other supported types.
                      </Text>
                      {plan.eventTypes.map(o => {
                        const locked = o.inclusion !== 'optional';
                        const suffix = o.inclusion === 'required' ? ' (required)'
                          : o.inclusion === 'initial' ? ' (included by default)' : '';
                        return (
                          <Checkbox
                            key={o.definition.event_type}
                            data-testid={`registration-event-${o.definition.event_type}`}
                            label={`${o.definition.event_type}${suffix}`}
                            checked={locked || optionalEventTypes.has(o.definition.event_type)}
                            disabled={locked || creating}
                            aria-describedby="registration-event-types-hint"
                            onChange={(_, d) => { if (!locked) toggleOptional(o.definition.event_type, d.checked === true); }}
                          />
                        );
                      })}
                    </fieldset>
                  )}

                  {draft && !draft.ok && (
                    <MessageBar intent="warning" role="alert" data-testid="registration-problem">
                      <MessageBarBody>{draft.problem}</MessageBarBody>
                    </MessageBar>
                  )}

                  {createError && (
                    <MessageBar intent="error" role="alert" data-testid="registration-error">
                      <MessageBarBody>
                        {createError.message}
                        {createError.details.length > 0 && (
                          <ul className={styles.details}>
                            {createError.details.map((m, i) => <li key={i}>{m}</li>)}
                          </ul>
                        )}
                      </MessageBarBody>
                    </MessageBar>
                  )}

                  {creating && (
                    <div role="status" data-testid="registration-creating">
                      <Spinner size="tiny" label="Creating connector…" />
                    </div>
                  )}
                </section>
              )}

              {step === 'uncertain' && (
                <MessageBar intent="warning" role="alert" data-testid="registration-uncertain">
                  <MessageBarBody>{UNCERTAIN_MESSAGE}</MessageBarBody>
                </MessageBar>
              )}
            </DialogContent>
            <DialogActions>
              {step === 'type' && catalog.kind === 'error' && catalog.retryable && (
                <Button appearance="secondary" onClick={() => setAttempt(a => a + 1)} data-testid="connector-types-retry">
                  Retry
                </Button>
              )}
              {step === 'review' && (
                <Button appearance="secondary" disabled={creating} onClick={() => setStep('type')}
                        data-testid="registration-back">
                  Back
                </Button>
              )}
              <DialogTrigger disableButtonEnhancement>
                <Button appearance="secondary" disabled={creating} data-testid="add-connector-close">Close</Button>
              </DialogTrigger>
              {step === 'type' && (
                <Button appearance="primary" disabled={!selectedType} onClick={goToReview}
                        data-testid="add-connector-next">
                  Next
                </Button>
              )}
              {step === 'review' && (
                <Button
                  appearance="primary"
                  disabled={reviewBlocked && !creating}
                  disabledFocusable={creating}
                  onClick={() => { void create(); }}
                  data-testid="registration-create"
                >
                  {creating ? 'Creating…' : 'Create'}
                </Button>
              )}
            </DialogActions>
          </DialogBody>
        </DialogSurface>
      </Dialog>

      {/* AF-2 → existing generic configuration, for the connector this workflow created. A SIBLING dialog, opened after
          the Add dialog closed — never nested. Keyed by connector_id so a second creation starts a fresh editor. */}
      {createdId && (
        <ConnectorConfigurationPanel
          key={createdId}
          connectorId={createdId}
          open={configureOpen}
          hideTrigger
          intro="The connector was created. Enter its configuration now, or close and finish later from its connector row."
          surfaceRef={openNextWhenUnmounted}
          onOpenChange={o => { if (!o) closeConfiguration(); }}
          onSaved={configurationSaved}
        />
      )}

      {/* AF-3 → VERIFY → optional DISCOVERY → explicit DECLARATION REPAIR, for the same returned connector_id. */}
      {createdId && createdType && (
        <ConnectorVerificationDialog
          key={`${createdId}:${verifyKey}`}
          connectorId={createdId}
          connectorType={createdType}
          open={verifyOpen}
          surfaceRef={openNextWhenUnmounted}
          onFinish={finishVerification}
          onEditConfiguration={editConfigurationFromVerify}
          onGone={connectorGone}
          onConnectorsChanged={onConnectorsChanged}
        />
      )}

      {notice && (
        <MessageBar intent={notice.intent} className={styles.notice} role="status" data-testid="add-connector-notice">
          <MessageBarBody>{notice.text}</MessageBarBody>
        </MessageBar>
      )}
    </div>
  );
}
