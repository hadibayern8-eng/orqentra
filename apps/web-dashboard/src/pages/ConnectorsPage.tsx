import { useState, useCallback, useEffect } from 'react';
import {
  makeStyles, tokens,
  Table, TableHeader, TableHeaderCell, TableBody, TableRow, TableCell, TableCellLayout,
  Text, Badge, Button, Spinner, Tooltip, MessageBar, MessageBarBody,
  Radio, RadioGroup, Checkbox, Input, Label,
} from '@fluentui/react-components';
import {
  AddRegular, ArrowClockwiseRegular,
  PlugConnectedRegular, ArrowSyncRegular, WifiWarningRegular,
  HistoryRegular, ChevronRightRegular, DatabaseSearchRegular, SettingsRegular,
  ArrowRepeatAllRegular,
} from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { EmptyState } from '@/components/EmptyState';
import { DetailDrawer } from '@/components/DetailDrawer';
import { ConnectorConfigurationPanel } from '@/components/ConnectorConfigurationPanel';
import { OdooDiscoveryPanel } from '@/components/OdooDiscoveryPanel';
import { useConnectors } from '@/hooks/useConnectors';
import { useConnectorPermissions } from '@/hooks/useConnectorPermissions';
import { useOrganization } from '@/context/OrganizationContext';
import {
  getSyncHistoryOdoo, getOdooDiscovery,
} from '@/services/connectorsApi';
import {
  testConnectorConnection, runConnectorDiscovery, syncConnectorNow, backfillConnector,
} from '@/services/connectorExecutionApi';
import type {
  Connector, OdooConnectorState, OdooSyncRun, OdooDiscoverySnapshot,
} from '@/types/connector';
import type {
  ConnectorBackfillMode, ConnectorBackfillResult,
} from '@/types/connectorExecution';

const useStyles = makeStyles({
  toolbar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '16px',
  },
  sectionTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
  },
  errorBanner: {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    padding: '10px 14px',
    background: 'rgba(220, 38, 38, 0.08)',
    border: '1px solid rgba(220, 38, 38, 0.3)',
    borderRadius: '4px',
    marginBottom: '20px',
    color: '#991B1B',
    fontSize: '13px',
  },
  loadingContainer: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    padding: '60px 0',
    gap: '12px',
  },
  muted: {
    color: tokens.colorNeutralForeground3,
    fontSize: '12px',
  },
  idCell: {
    fontFamily: 'monospace',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
  },
  tableRow: {
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
  },
  credCheck: {
    display: 'flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: '12px',
  },
  actions: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    flexWrap: 'wrap',
  },
  actionFeedback: {
    marginTop: '12px',
    marginBottom: '4px',
  },
  // ── History summary cue + drawer ─────────────────────────────────────────
  historyCue: {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground2,
    padding: '5px 8px',
    marginTop: '8px',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: '4px',
    cursor: 'pointer',
    background: tokens.colorNeutralBackground2,
    userSelect: 'none',
    ':hover': { background: tokens.colorNeutralBackground1Hover },
  },
  historyCueSep: {
    color: tokens.colorNeutralForeground4,
  },
  runDetailInline: {
    marginTop: '12px',
    paddingTop: '12px',
    borderTop: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  historyRow: {
    display: 'grid',
    gridTemplateColumns: '80px 130px 65px 50px 60px 70px 60px 55px',
    alignItems: 'center',
    gap: '8px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    padding: '5px 10px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    cursor: 'pointer',
    ':hover': { background: tokens.colorNeutralBackground1Hover },
    ':last-child': { borderBottom: 'none' },
  },
  historyRowSelected: {
    background: tokens.colorBrandBackground2,
    ':hover': { background: tokens.colorBrandBackground2Hover },
  },
  historyHeaderRow: {
    display: 'grid',
    gridTemplateColumns: '80px 130px 65px 50px 60px 70px 60px 55px',
    gap: '8px',
    fontSize: '10px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    padding: '4px 10px',
    background: tokens.colorNeutralBackground3,
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
  },
  // ── Detail drawer fields ─────────────────────────────────────────────────
  detailGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '16px',
  },
  detailField: { marginBottom: '4px' },
  detailLabel: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginBottom: '2px',
  },
  detailValue: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground1,
    wordBreak: 'break-all',
  },
  detailValueMono: {
    fontSize: '11px',
    fontFamily: 'monospace',
    color: tokens.colorNeutralForeground2,
    wordBreak: 'break-all',
  },
  sectionHeading: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground2,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
    marginTop: '20px',
    marginBottom: '10px',
    paddingBottom: '5px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
  summaryBanner: {
    padding: '10px 12px',
    borderRadius: '4px',
    fontSize: '12px',
    marginBottom: '16px',
  },
  backfillSection: {
    marginBottom: '16px',
  },
  backfillLabel: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginBottom: '6px',
  },
  backfillResultRow: {
    display: 'grid',
    gridTemplateColumns: '140px 60px 60px 60px 60px 60px',
    gap: '8px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    padding: '4px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    ':last-child': { borderBottom: 'none' },
  },
  backfillResultHeader: {
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    fontSize: '10px',
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    paddingBottom: '4px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
});

// ── Helpers ──────────────────────────────────────────────────────────────────

function toHealthBadge(status: string) {
  switch (status) {
    case 'healthy':  return <Badge color="success"  appearance="tint">Healthy</Badge>;
    case 'degraded': return <Badge color="warning"  appearance="tint">Degraded</Badge>;
    case 'failed':   return <Badge color="danger"   appearance="tint">Failed</Badge>;
    case 'disabled': return <Badge color="informative" appearance="tint">Disabled</Badge>;
    default:         return <Badge color="subtle"   appearance="tint">{status}</Badge>;
  }
}

function toSyncStatusBadge(status: string) {
  switch (status) {
    case 'success':         return <Badge color="success"     appearance="tint">Success</Badge>;
    case 'partial_success': return <Badge color="warning"     appearance="tint">Partial</Badge>;
    case 'failed':          return <Badge color="danger"      appearance="tint">Failed</Badge>;
    case 'running':         return <Badge color="informative" appearance="tint">Running</Badge>;
    default:                return <Badge color="subtle"      appearance="tint">{status}</Badge>;
  }
}

function toTriggerBadge(trigger: string) {
  return trigger === 'scheduled'
    ? <Badge color="brand" appearance="ghost" data-testid="trigger-scheduled">Auto</Badge>
    : <Badge color="subtle" appearance="ghost" data-testid="trigger-manual">Manual</Badge>;
}

function toTypeBadge(connectorType: string) {
  return (
    <Badge color="brand" appearance="ghost" style={{ textTransform: 'capitalize' }}>
      {connectorType.replace(/_/g, ' ')}
    </Badge>
  );
}

function formatSourceSystem(s: string) {
  return s.replace(/-/g, ' ').replace(/\b\w/g, c => c.toUpperCase());
}

function formatLastSync(dt: string | null) {
  if (!dt) return <span style={{ color: 'var(--colorNeutralForeground3)' }}>Never</span>;
  try {
    return new Date(dt).toLocaleString(undefined, {
      month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit',
    });
  } catch { return dt; }
}

function formatShortTime(dt: string | null | undefined) {
  if (!dt) return '—';
  try {
    return new Date(dt).toLocaleString(undefined, {
      month: 'short', day: 'numeric',
      hour: '2-digit', minute: '2-digit', second: '2-digit',
    });
  } catch { return dt; }
}

function durationSeconds(start: string, end: string | null | undefined): string {
  if (!end) return '—';
  const ms = new Date(end).getTime() - new Date(start).getTime();
  if (isNaN(ms) || ms < 0) return '—';
  if (ms < 1000) return `${ms}ms`;
  return `${(ms / 1000).toFixed(1)}s`;
}

function syncRunSummary(run: OdooSyncRun): string {
  if (run.status === 'failed') {
    return run.error_message
      ? `Failed: ${run.error_message}`
      : 'Sync run failed with no error details.';
  }
  const parts: string[] = [];
  if (run.events_dispatched > 0)
    parts.push(`${run.events_dispatched} event(s) dispatched`);
  if (run.duplicates_skipped > 0)
    parts.push(`${run.duplicates_skipped} duplicate(s) skipped`);
  if (run.failed_records > 0)
    parts.push(`${run.failed_records} record(s) failed`);
  if (parts.length === 0) {
    if (run.records_fetched === 0) return 'No records found in source.';
    return 'All records were already up to date — no new events dispatched.';
  }
  return parts.join(', ') + '.';
}

// ── Detail field ──────────────────────────────────────────────────────────────

function DetailField({
  label, value, mono = false,
}: { label: string; value: string | number | null | undefined; mono?: boolean }) {
  const styles = useStyles();
  if (value == null || value === '') return null;
  return (
    <div className={styles.detailField}>
      <div className={styles.detailLabel}>{label}</div>
      <div className={mono ? styles.detailValueMono : styles.detailValue}>{String(value)}</div>
    </div>
  );
}

// ── Sync history drawer (full history list + inline run detail) ───────────────

function SyncHistoryDrawer({
  runs, open, onClose,
}: {
  runs: OdooSyncRun[];
  open: boolean;
  onClose: () => void;
}) {
  const styles = useStyles();
  const [selectedRun, setSelectedRun] = useState<OdooSyncRun | null>(null);

  useEffect(() => {
    if (!open) setSelectedRun(null);
  }, [open]);

  function handleRowClick(run: OdooSyncRun) {
    setSelectedRun(prev => prev?.sync_run_id === run.sync_run_id ? null : run);
  }

  const isFailed = selectedRun?.status === 'failed';
  const hasPartial = selectedRun?.status === 'partial_success';
  const summaryColor = isFailed
    ? 'rgba(220,38,38,0.08)'
    : hasPartial ? 'rgba(234,179,8,0.08)' : 'rgba(22,163,74,0.08)';
  const summaryBorderColor = isFailed
    ? 'rgba(220,38,38,0.3)'
    : hasPartial ? 'rgba(234,179,8,0.3)' : 'rgba(22,163,74,0.3)';
  const summaryTextColor = isFailed ? '#991B1B' : hasPartial ? '#854D0E' : '#166534';

  return (
    <DetailDrawer
      open={open}
      onClose={onClose}
      title="Sync History"
      subtitle={`Last ${runs.length} run${runs.length !== 1 ? 's' : ''}`}
    >
      <div data-testid="sync-history-panel">
        <div className={styles.historyHeaderRow}>
          <span>Status</span>
          <span>Time</span>
          <span>Trigger</span>
          <span>Mode</span>
          <span>Fetched</span>
          <span>Dispatched</span>
          <span>Skipped</span>
          <span>Failed</span>
        </div>
        {runs.map((run) => (
          <div
            key={run.sync_run_id}
            className={`${styles.historyRow}${run.sync_run_id === selectedRun?.sync_run_id ? ` ${styles.historyRowSelected}` : ''}`}
            data-testid="sync-history-row"
            data-selected={run.sync_run_id === selectedRun?.sync_run_id ? 'true' : undefined}
            role="button"
            tabIndex={0}
            onClick={() => handleRowClick(run)}
            onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') handleRowClick(run); }}
            aria-label={`Sync run ${run.sync_run_id.slice(0, 8)}, status ${run.status}`}
          >
            <span>{toSyncStatusBadge(run.status)}</span>
            <span>{formatShortTime(run.started_at)}</span>
            <span>{toTriggerBadge(run.trigger)}</span>
            <span>{run.mode}</span>
            <span>{run.records_fetched}</span>
            <span>{run.events_dispatched}</span>
            <span data-testid={run.duplicates_skipped > 0 ? 'history-skipped' : undefined}>
              {run.duplicates_skipped > 0 ? run.duplicates_skipped : '—'}
            </span>
            <span style={run.failed_records > 0 ? { color: tokens.colorStatusDangerForeground1 } : undefined}>
              {run.failed_records > 0 ? run.failed_records : '—'}
            </span>
          </div>
        ))}
      </div>

      {selectedRun && (
        <div className={styles.runDetailInline}>
          <div
            className={styles.summaryBanner}
            style={{
              background: summaryColor,
              border: `1px solid ${summaryBorderColor}`,
              color: summaryTextColor,
            }}
            data-testid="sync-run-summary"
          >
            {syncRunSummary(selectedRun)}
          </div>
          <div className={styles.detailGrid}>
            <DetailField label="Run ID"             value={selectedRun.sync_run_id}   mono />
            <DetailField label="Trigger"            value={selectedRun.trigger} />
            <DetailField label="Mode"               value={selectedRun.mode} />
            <DetailField label="Status"             value={selectedRun.status} />
            <DetailField label="Duration"           value={durationSeconds(selectedRun.started_at, selectedRun.finished_at)} />
            <DetailField label="Started"            value={formatShortTime(selectedRun.started_at)} />
            <DetailField label="Finished"           value={formatShortTime(selectedRun.finished_at)} />
            <DetailField label="Records Fetched"    value={selectedRun.records_fetched} />
            <DetailField label="Events Dispatched"  value={selectedRun.events_dispatched} />
            <DetailField label="Duplicates Skipped" value={selectedRun.duplicates_skipped} />
            <DetailField label="Failed Records"     value={selectedRun.failed_records} />
          </div>
          {selectedRun.error_message && (
            <DetailField label="Error" value={selectedRun.error_message} />
          )}
        </div>
      )}
    </DetailDrawer>
  );
}

// ── History summary cue (single row in connector card) ────────────────────────

function HistorySummaryCue({
  runs, onOpen,
}: {
  runs: OdooSyncRun[];
  onOpen: () => void;
}) {
  const styles = useStyles();
  if (runs.length === 0) return null;
  const latest = runs[0];
  return (
    <div
      className={styles.historyCue}
      role="button"
      tabIndex={0}
      onClick={onOpen}
      onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') onOpen(); }}
      data-testid="history-cue"
      aria-label="Open sync history"
    >
      <HistoryRegular style={{ fontSize: 13 }} />
      <span>{runs.length} sync run{runs.length !== 1 ? 's' : ''}</span>
      <span className={styles.historyCueSep}>·</span>
      <span>Last:</span>
      {toSyncStatusBadge(latest.status)}
      <span>{formatShortTime(latest.started_at)}</span>
      <ChevronRightRegular style={{ fontSize: 12, marginLeft: 'auto' }} />
    </div>
  );
}

// ── Odoo action row ───────────────────────────────────────────────────────────

function OdooActionRow({
  c, onRefresh, onLatestSync,
}: { c: Connector; onRefresh: () => void; onLatestSync: (at: string) => void }) {
  const { organization } = useOrganization();
  const styles = useStyles();
  const [odooState, setOdooState]         = useState<OdooConnectorState>('idle');
  const [feedback, setFeedback]           = useState<string | null>(null);
  const [feedbackOk, setFeedbackOk]       = useState(true);
  const [syncHistory, setSyncHistory]     = useState<OdooSyncRun[]>([]);
  const [historyDrawerOpen, setHistoryDrawerOpen] = useState(false);
  const [discoverySnapshot, setDiscoverySnapshot] = useState<OdooDiscoverySnapshot | null>(null);
  const [discoveryLoading, setDiscoveryLoading]   = useState(false);
  const [discoveryError, setDiscoveryError]       = useState<string | null>(null);
  const [discoveryDrawerOpen, setDiscoveryDrawerOpen] = useState(false);
  const [backfillDrawerOpen, setBackfillDrawerOpen]   = useState(false);
  const [syncWarnings, setSyncWarnings]               = useState<string[]>([]);

  const showFeedback = useCallback((msg: string, ok: boolean) => {
    setFeedback(msg);
    setFeedbackOk(ok);
    setTimeout(() => setFeedback(null), 5000);
  }, []);

  useEffect(() => {
    if (!organization) return;
    getSyncHistoryOdoo()
      .then(runs => {
        setSyncHistory(runs);
        if (runs.length > 0) onLatestSync(runs[0].started_at);
      })
      .catch(() => { /* history is non-critical */ });

    getOdooDiscovery()
      .then(snap => setDiscoverySnapshot(snap))
      .catch(() => { /* discovery snapshot is non-critical */ });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [organization]);

  async function handleRunDiscovery() {
    if (!organization) return;
    setDiscoveryLoading(true);
    setDiscoveryError(null);
    setDiscoveryDrawerOpen(true);
    try {
      // Execute against THIS connector instance, then read back the persisted snapshot: the
      // generic response carries the entity summary, while the richer snapshot (modules, sync
      // plan, timezone) still comes from the sole-instance read, which has no generic equivalent.
      const run = await runConnectorDiscovery(c.connector_id);
      if (run.status === 'failed') {
        throw new Error(run.message ?? 'Discovery failed');
      }
      setDiscoverySnapshot(await getOdooDiscovery());
    } catch (err) {
      setDiscoveryError(err instanceof Error ? err.message : 'Discovery failed');
    } finally {
      setDiscoveryLoading(false);
    }
  }

  async function handleTest() {
    if (!organization) return;
    setOdooState('testing');
    setFeedback(null);
    try {
      const res = await testConnectorConnection(c.connector_id);
      // Branch on the STATUS field, never on the human-readable message.
      if (res.status === 'succeeded') {
        setOdooState('connection-healthy');
        const detail = res.message ? ` · ${res.message}` : '';
        showFeedback(`Connection healthy${detail}`, true);
      } else {
        setOdooState('connection-error');
        showFeedback(`Connection failed: ${res.message ?? res.status}`, false);
      }
    } catch (err) {
      setOdooState('connection-error');
      showFeedback(err instanceof Error ? err.message : 'Test failed', false);
    }
  }

  async function handleSync() {
    if (odooState === 'syncing') return;
    if (!organization) return;
    setOdooState('syncing');
    setFeedback(null);
    setSyncWarnings([]);
    try {
      const res = await syncConnectorNow(c.connector_id);
      setOdooState(res.status === 'failed' ? 'sync-error' : 'sync-complete');
      const fetched = `${res.records_fetched} record(s) fetched, `;
      const skipped = res.duplicates_skipped > 0 ? ` (${res.duplicates_skipped} skipped)` : '';
      const failed  = res.failed_records > 0 ? ` (${res.failed_records} failed)` : '';
      showFeedback(
        `Sync ${res.status === 'succeeded' ? 'complete' : res.status.replace(/_/g, ' ')} — `
        + `${fetched}${res.events_published} published${skipped}${failed}`,
        res.status !== 'failed',
      );
      if (res.warnings.length > 0) {
        setSyncWarnings(res.warnings);
      }
      onRefresh();
      getSyncHistoryOdoo()
        .then(runs => {
          setSyncHistory(runs);
          if (runs.length > 0) onLatestSync(runs[0].started_at);
        })
        .catch(() => { /* non-critical */ });
    } catch (err) {
      setOdooState('sync-error');
      showFeedback(err instanceof Error ? err.message : 'Sync failed', false);
    }
  }

  // Refresh connector metrics + sync history after a real (non-dry-run) backfill.
  const refreshAfterBackfill = useCallback(() => {
    onRefresh();
    if (!organization) return;
    getSyncHistoryOdoo()
      .then(runs => {
        setSyncHistory(runs);
        if (runs.length > 0) onLatestSync(runs[0].started_at);
      })
      .catch(() => { /* history refresh is non-critical */ });
  }, [onRefresh, organization, onLatestSync]);

  const isTesting     = odooState === 'testing';
  const isSyncing     = odooState === 'syncing';
  // THERE IS NO CREDENTIAL-STATE GATE ON THIS CARD ANY MORE.
  //
  // It used to be `credentials_configured`, a field REMOVED from the connector response in D5-B.
  // It meant "a credential reference string exists", and since the server now derives that
  // reference at registration it is true for every connector from birth — believing it would mean
  // enabling live actions on a connector that has no stored credential at all.
  //
  // The authoritative answer lives in the configuration response (secrets_status /
  // secrets[].configured), which asks the credential store, and in the blocked_reason the server
  // returns when an operation is actually refused. The list route can supply neither without one
  // credential-store read per row, so the card no longer claims to know and no longer pre-disables
  // on a guess. An operation that cannot run is refused by the API and reported with its reason.

  // ROLE GATING vs STATE GATING - these are different things and are rendered differently.
  //
  //   role forbids it   -> the control is NOT RENDERED. It is not part of that role's interface,
  //                        so there is nothing to click, nothing to explain, and no 403 to hit.
  //   role allows it,
  //   state prevents it -> the control RENDERS DISABLED, because the user could perform it once
  //                        the state changes — an operation already in flight being the
  //                        surviving example.
  //
  // Hiding is UX. The API refuses these routes regardless of what is rendered.
  const { canOperate, canManage } = useConnectorPermissions();

  return (
    <>
      <div className={styles.actions} data-testid="odoo-actions">
        {canManage && (
          <ConnectorConfigurationPanel connectorId={c.connector_id} onSaved={onRefresh} />
        )}

        {canOperate && (
        <>
        <Tooltip
          content={isTesting ? 'Testing…' : 'Test connectivity to Odoo'}
          relationship="label"
        >
          <Button
            appearance="outline"
            size="small"
            icon={isTesting ? <Spinner size="tiny" /> : <WifiWarningRegular />}
            onClick={handleTest}
            disabled={isTesting || isSyncing}
            data-testid="odoo-test-btn"
          >
            {isTesting ? 'Testing…' : 'Test Connection'}
          </Button>
        </Tooltip>

        <Tooltip
          content={
            isSyncing ? 'Sync in progress — please wait' : 'Trigger an immediate sync from Odoo'
          }
          relationship="label"
        >
          <Button
            appearance="outline"
            size="small"
            icon={isSyncing ? <Spinner size="tiny" /> : <ArrowSyncRegular />}
            onClick={handleSync}
            disabled={isTesting || isSyncing}
            data-testid="odoo-sync-btn"
            aria-busy={isSyncing}
          >
            {isSyncing ? 'Syncing…' : 'Sync Now'}
          </Button>
        </Tooltip>

        <Tooltip
          content={
            discoveryLoading ? 'Discovering…' : 'Detect available Odoo models and build sync plan'
          }
          relationship="label"
        >
          <Button
            appearance="outline"
            size="small"
            icon={discoveryLoading ? <Spinner size="tiny" /> : <DatabaseSearchRegular />}
            onClick={handleRunDiscovery}
            disabled={isTesting || isSyncing || discoveryLoading}
            data-testid="odoo-run-discovery-btn"
          >
            {discoveryLoading ? 'Discovering…' : 'Run Discovery'}
          </Button>
        </Tooltip>

        </>
        )}

        {/* READ-class: viewing a discovery snapshot inspects state and calls nothing. */}
        {discoverySnapshot && (
          <Tooltip content="View discovery results and sync plan" relationship="label">
            <Button
              appearance="subtle"
              size="small"
              icon={<DatabaseSearchRegular />}
              onClick={() => setDiscoveryDrawerOpen(true)}
              data-testid="odoo-view-discovery-btn"
            >
              View Sync Plan
            </Button>
          </Tooltip>
        )}

        {canManage && (
        <Tooltip
          content={
            'Rebuild events missing from the event store, or reset sync state for a full re-ingest'
          }
          relationship="label"
        >
          <Button
            appearance="subtle"
            size="small"
            icon={<ArrowRepeatAllRegular />}
            onClick={() => setBackfillDrawerOpen(true)}
            disabled={isTesting || isSyncing}
            data-testid="odoo-backfill-btn"
          >
            Rebuild Events
          </Button>
        </Tooltip>
        )}

        {c.health.last_error && (
          <Tooltip content={c.health.last_error.message} relationship="description">
            <Badge color="danger" appearance="tint" style={{ cursor: 'help' }}>
              Last error
            </Badge>
          </Tooltip>
        )}
      </div>

      {/* Describes only controls this role can actually see. Explaining Rebuild Events to a
          manager who has no such button would be noise at best and misleading at worst. */}
      {(canOperate || canManage) && (
        <Text className={styles.muted} block style={{ marginTop: '6px' }} data-testid="odoo-action-hint">
          {canOperate && 'Sync Now fetches recent changes.'}
          {canOperate && canManage && ' '}
          {canManage && 'Rebuild Events reprocesses historical records.'}
        </Text>
      )}


      {feedback && (
        <MessageBar
          intent={feedbackOk ? 'success' : 'error'}
          className={styles.actionFeedback}
          data-testid="odoo-feedback"
        >
          <MessageBarBody style={{ fontSize: '12px' }}>{feedback}</MessageBarBody>
        </MessageBar>
      )}

      {syncWarnings.length > 0 && (
        <div style={{ marginTop: '6px' }} data-testid="odoo-sync-warnings">
          {syncWarnings.map((w, i) => (
            <MessageBar key={i} intent="warning" style={{ marginBottom: '4px' }}>
              <MessageBarBody style={{ fontSize: '11px' }}>{w}</MessageBarBody>
            </MessageBar>
          ))}
        </div>
      )}

      <HistorySummaryCue
        runs={syncHistory}
        onOpen={() => setHistoryDrawerOpen(true)}
      />

      {syncHistory.length > 0 && (
        <SyncHistoryDrawer
          runs={syncHistory}
          open={historyDrawerOpen}
          onClose={() => setHistoryDrawerOpen(false)}
        />
      )}

      <OdooBackfillDrawer
        open={backfillDrawerOpen}
        onClose={() => setBackfillDrawerOpen(false)}
        connectorId={c.connector_id}
        discoverySnapshot={discoverySnapshot}
        onRefresh={refreshAfterBackfill}
      />

      <DetailDrawer
        open={discoveryDrawerOpen}
        onClose={() => setDiscoveryDrawerOpen(false)}
        title="Odoo Discovery"
        subtitle={
          discoverySnapshot
            ? `${discoverySnapshot.sync_plan?.recommended_next_syncs?.length ?? 0} model(s) recommended`
            : 'Detecting available models…'
        }
      >
        <OdooDiscoveryPanel
          snapshot={discoverySnapshot}
          loading={discoveryLoading}
          error={discoveryError}
          onRunDiscovery={handleRunDiscovery}
        />
      </DetailDrawer>
    </>
  );
}

// ── Odoo backfill drawer ──────────────────────────────────────────────────────

function OdooBackfillDrawer({
  open, onClose, connectorId, discoverySnapshot, onRefresh,
}: {
  open: boolean;
  onClose: () => void;
  /** The instance to rebuild. Passed explicitly — a backfill must never be aimed by source system. */
  connectorId: string;
  discoverySnapshot: OdooDiscoverySnapshot | null;
  onRefresh?: () => void;
}) {
  const styles = useStyles();
  const { organization } = useOrganization();
  const [mode, setMode]         = useState<ConnectorBackfillMode>('rebuild_missing');
  const [dryRun, setDryRun]     = useState(true);
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate]     = useState('');
  const [selectedModels, setSelectedModels] = useState<string[] | null>(null);
  // Required acknowledgement for destructive modes (force_republish, reset_sync_state).
  const [confirmDestructive, setConfirmDestructive] = useState(false);
  const [running, setRunning]   = useState(false);
  const [result, setResult]     = useState<ConnectorBackfillResult | null>(null);
  const [error, setError]       = useState<string | null>(null);

  // Extract the full list of accessible + recommended models from the snapshot.
  const availableModels: string[] = (() => {
    if (!discoverySnapshot) return [];
    const out: string[] = [];
    for (const domain of discoverySnapshot.sync_plan.domains) {
      for (const m of domain.models) {
        if (m.accessible && m.sync_enabled_recommended) out.push(m.model);
      }
    }
    return out;
  })();

  // When a snapshot loads, default to all models selected (null = server decides).
  const checkedModels = selectedModels ?? availableModels;

  function toggleModel(model: string) {
    const current = checkedModels;
    if (current.includes(model)) {
      setSelectedModels(current.filter(m => m !== model));
    } else {
      setSelectedModels([...current, model]);
    }
  }

  useEffect(() => {
    if (!open) {
      setResult(null);
      setError(null);
      setConfirmDestructive(false);
    }
  }, [open]);

  async function handleRun() {
    if (!organization) return;
    setRunning(true);
    setError(null);
    setResult(null);
    try {
      // Only send models list if the user has deselected at least one model.
      const modelsToSend = (selectedModels !== null && selectedModels.length !== availableModels.length)
        ? selectedModels
        : undefined;
      const res = await backfillConnector(connectorId, {
        mode,
        dry_run: dryRun,
        from: fromDate || undefined,
        to:   toDate   || undefined,
        // `entities` in the generic contract — the adapter's own execution units, which for Odoo
        // are model names.
        entities: modelsToSend,
        confirm_force_republish: mode === 'force_republish' ? confirmDestructive : undefined,
      });
      setResult(res);
      // Refresh connector metrics + history only after a real (non-dry-run) run
      // changed data. Dry-run previews leave nothing to refresh.
      if (!dryRun) onRefresh?.();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Backfill failed');
    } finally {
      setRunning(false);
    }
  }

  const isSafe   = mode === 'rebuild_missing';
  const isForce  = mode === 'force_republish';
  const isReset  = mode === 'reset_sync_state';
  const needsConfirm = isForce || isReset;
  const canRun   = !running && (!needsConfirm || confirmDestructive);

  return (
    <DetailDrawer
      open={open}
      onClose={onClose}
      title="Rebuild Events"
      subtitle="Scan a historical date range and republish only events missing from Orqentra storage"
    >
      <div data-testid="backfill-panel">

        {/* Context explanation */}
        <MessageBar intent="info" style={{ marginBottom: '16px' }}>
          <MessageBarBody style={{ fontSize: '12px' }}>
            <strong>Sync Now</strong> imports new changes and skips records already synced.{' '}
            <strong>Backfill/Rebuild</strong> scans a selected historical range and republishes only events missing from Orqentra storage — safe to run without creating duplicates.
          </MessageBarBody>
        </MessageBar>

        {/* Mode selector */}
        <div className={styles.backfillSection}>
          <div className={styles.backfillLabel}>Recovery mode</div>
          <RadioGroup
            value={mode}
            onChange={(_, d) => { setMode(d.value as ConnectorBackfillMode); setConfirmDestructive(false); }}
            data-testid="backfill-mode-group"
          >
            <Radio
              value="rebuild_missing"
              label="Rebuild missing events (safe — checks ClickHouse first)"
              data-testid="backfill-mode-rebuild"
            />
            <Radio
              value="force_republish"
              label="Force republish (republish all records, even if already stored)"
              data-testid="backfill-mode-force"
            />
            <Radio
              value="reset_sync_state"
              label="Reset sync state (clear deduplication tables — next sync re-ingests all)"
              data-testid="backfill-mode-reset"
            />
          </RadioGroup>
        </div>

        {/* Date range */}
        <div className={styles.backfillSection}>
          <div className={styles.backfillLabel}>Date range (record last-modified)</div>
          <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
            <div style={{ flex: 1 }}>
              <Label size="small" style={{ display: 'block', marginBottom: '4px' }}>From</Label>
              <Input
                type="date"
                size="small"
                value={fromDate}
                onChange={(_, d) => setFromDate(d.value)}
                data-testid="backfill-from-date"
                style={{ width: '100%' }}
              />
            </div>
            <div style={{ flex: 1 }}>
              <Label size="small" style={{ display: 'block', marginBottom: '4px' }}>To</Label>
              <Input
                type="date"
                size="small"
                value={toDate}
                onChange={(_, d) => setToDate(d.value)}
                data-testid="backfill-to-date"
                style={{ width: '100%' }}
              />
            </div>
          </div>
          {!fromDate && !toDate && isSafe && (
            <Text size={100} style={{ color: tokens.colorNeutralForeground3, marginTop: '4px', display: 'block' }}>
              Leave blank to auto-detect from last stored event per model
            </Text>
          )}
        </div>

        {/* Model selector */}
        {availableModels.length > 0 && (
          <div className={styles.backfillSection}>
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: '6px' }}>
              <div className={styles.backfillLabel}>Models ({checkedModels.length}/{availableModels.length})</div>
              <div style={{ display: 'flex', gap: '8px' }}>
                <Button size="small" appearance="transparent" onClick={() => setSelectedModels(availableModels)}>All</Button>
                <Button size="small" appearance="transparent" onClick={() => setSelectedModels([])}>None</Button>
              </div>
            </div>
            <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: '2px', maxHeight: '160px', overflowY: 'auto' }}>
              {availableModels.map(m => (
                <Checkbox
                  key={m}
                  label={<span style={{ fontFamily: 'monospace', fontSize: '11px' }}>{m}</span>}
                  checked={checkedModels.includes(m)}
                  onChange={() => toggleModel(m)}
                  data-testid={`backfill-model-${m}`}
                />
              ))}
            </div>
          </div>
        )}
        {availableModels.length === 0 && (
          <div className={styles.backfillSection}>
            <Text size={100} style={{ color: tokens.colorNeutralForeground3 }}>
              No discovery snapshot found — all available models will be scanned. Run Discovery first to enable model selection.
            </Text>
          </div>
        )}

        {/* Dry run */}
        <div className={styles.backfillSection}>
          <Checkbox
            label="Dry run — preview what would change without dispatching events"
            checked={dryRun}
            onChange={(_, d) => setDryRun(!!d.checked)}
            data-testid="backfill-dry-run"
          />
        </div>

        {/* Warning + confirmation for destructive modes */}
        {(isReset || isForce) && (
          <MessageBar
            intent={isReset ? 'error' : 'warning'}
            style={{ marginBottom: '12px' }}
            data-testid="backfill-mode-warning"
          >
            <MessageBarBody style={{ fontSize: '12px' }}>
              {isReset
                ? 'Reset sync state clears all deduplication records. The next sync run will re-ingest all records. This cannot be undone.'
                : 'Force republish will re-dispatch all records regardless of whether they are already in the event store. This may create duplicate events in ClickHouse if run multiple times.'}
            </MessageBarBody>
          </MessageBar>
        )}
        {needsConfirm && (
          <div className={styles.backfillSection}>
            <Checkbox
              label={isReset
                ? 'I understand — confirm reset sync state'
                : 'I understand — confirm force republish'}
              checked={confirmDestructive}
              onChange={(_, d) => setConfirmDestructive(!!d.checked)}
              data-testid={isReset ? 'backfill-confirm-reset' : 'backfill-confirm-force'}
            />
          </div>
        )}

        {/* Run button */}
        <Button
          appearance={isReset ? 'primary' : 'outline'}
          style={isReset ? { background: '#DC2626', borderColor: '#DC2626' } : undefined}
          onClick={handleRun}
          disabled={!canRun}
          icon={running ? <Spinner size="tiny" /> : <ArrowRepeatAllRegular />}
          data-testid="backfill-run-btn"
        >
          {running ? 'Running…' : dryRun ? 'Preview' : isReset ? 'Reset Sync State' : 'Rebuild Events'}
        </Button>

        {/* Error */}
        {error && (
          <MessageBar intent="error" style={{ marginTop: '12px' }} data-testid="backfill-error">
            <MessageBarBody style={{ fontSize: '12px' }}>{error}</MessageBarBody>
          </MessageBar>
        )}

        {/* Result */}
        {result && (
          <div style={{ marginTop: '16px' }} data-testid="backfill-result">
            <MessageBar
              // Generic status vocabulary: succeeded | partially_succeeded | failed | skipped.
              // A dry run and a cleared reset both report `skipped` — they completed without
              // publishing, which is a success from the operator's point of view.
              intent={
                result.status === 'succeeded' || result.status === 'skipped'
                  ? 'success'
                  : result.status === 'partially_succeeded' ? 'warning' : 'error'
              }
              style={{ marginBottom: '12px' }}
            >
              <MessageBarBody style={{ fontSize: '12px' }}>
                {result.dry_run
                  ? `Dry run complete — ${result.events_missing} event(s) would be republished.`
                  : result.mode === 'reset_sync_state'
                    ? `Sync state cleared for ${result.item_results.length} unit(s).`
                    : `Backfill complete — ${result.events_published} event(s) republished, ${result.events_already_present} already present.`
                }
              </MessageBarBody>
            </MessageBar>

            {result.warnings && result.warnings.length > 0 && (
              <div style={{ marginBottom: '12px' }} data-testid="backfill-warnings">
                {result.warnings.map((w, i) => (
                  <MessageBar key={i} intent="warning" style={{ marginBottom: '4px' }}>
                    <MessageBarBody style={{ fontSize: '11px' }}>{w}</MessageBarBody>
                  </MessageBar>
                ))}
              </div>
            )}

            {result.item_results.length > 0 && (
              <>
                <div className={`${styles.backfillResultRow} ${styles.backfillResultHeader}`}>
                  <span>Model</span>
                  <span>Scanned</span>
                  <span>Missing</span>
                  <span>Published</span>
                  <span>Present</span>
                  <span>Failed</span>
                </div>
                {result.item_results.map(m => (
                  <div key={m.key} className={styles.backfillResultRow} data-testid="backfill-model-row">
                    <span>
                      <span style={{ fontFamily: 'monospace', fontSize: '11px' }}>{m.key}</span>
                      {m.detected_from && (
                        <span style={{ display: 'block', fontSize: '10px', color: tokens.colorNeutralForeground4, marginTop: '1px' }}>
                          from {new Date(m.detected_from).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' })}
                        </span>
                      )}
                      {!m.detected_from && result.mode === 'rebuild_missing' && (
                        <span style={{ display: 'block', fontSize: '10px', color: tokens.colorNeutralForeground4, marginTop: '1px' }}>
                          no prior events — full fetch
                        </span>
                      )}
                    </span>
                    <span>{m.records_scanned}</span>
                    <span>{m.events_missing}</span>
                    <span>{m.events_published}</span>
                    <span>{m.events_already_present}</span>
                    <span style={m.failed_records > 0 ? { color: tokens.colorStatusDangerForeground1 } : undefined}>
                      {m.failed_records > 0 ? m.failed_records : '—'}
                    </span>
                  </div>
                ))}
              </>
            )}
          </div>
        )}
      </div>
    </DetailDrawer>
  );
}

// ── Credentials cell ──────────────────────────────────────────────────────────

/**
 * THE LIST CANNOT KNOW WHETHER A CREDENTIAL IS STORED, so it no longer claims to.
 *
 * This cell used to render `credentials_configured`, which meant "a credential reference string
 * exists". D5 derives that reference at registration, making it true for every connector from
 * birth — so the badge would have read "Configured" for a connector with nothing stored at all.
 *
 * The honest answer needs the credential store, and answering it here would mean one Vault read
 * PER ROW behind a listing. An N+1 credential lookup is a worse outcome than not showing a badge,
 * so the authoritative state lives one click away in the configuration panel, where it is asked
 * once, for one connector, when somebody is actually looking at it.
 */
function CredentialsCell() {
  const styles = useStyles();
  return (
    <span className={styles.credCheck} data-testid="cred-unknown">
      <SettingsRegular /> See configuration
    </span>
  );
}

// ── Connector row ─────────────────────────────────────────────────────────────

function ConnectorRow({
  c, onRefresh,
}: { c: Connector; onRefresh: () => void }) {
  const styles = useStyles();
  const isOdoo = c.source_system === 'odoo';
  const [latestSyncAt, setLatestSyncAt] = useState<string | null>(null);

  const effectiveLastSync = latestSyncAt ?? c.health.last_successful_sync_at;

  return (
    <TableRow className={styles.tableRow} data-testid={`connector-row-${c.connector_id}`}>
      <TableCell>
        <TableCellLayout
          media={<PlugConnectedRegular style={{ fontSize: 18, color: tokens.colorBrandForeground1 }} />}
        >
          <Text weight="semibold" style={{ fontSize: '13px' }}>
            {formatSourceSystem(c.source_system)}
          </Text>
          <Text className={styles.muted} block>v{c.version}</Text>
          {isOdoo && <OdooActionRow c={c} onRefresh={onRefresh} onLatestSync={setLatestSyncAt} />}
        </TableCellLayout>
      </TableCell>
      <TableCell>{toTypeBadge(c.connector_type)}</TableCell>
      <TableCell>{toHealthBadge(c.health.health_status)}</TableCell>
      <TableCell>
        <Text style={{ fontSize: '12px' }}>{formatLastSync(effectiveLastSync)}</Text>
      </TableCell>
      <TableCell>
        <div style={{ display: 'flex', flexDirection: 'column', gap: '2px' }}>
          <Text style={{ fontSize: '13px', fontVariantNumeric: 'tabular-nums' }}
                data-testid="events-today-count">
            {c.health.events_ingested_today.toLocaleString()}
          </Text>
          {(c.health.records_fetched_today > 0 || c.health.duplicates_skipped_today > 0) && (
            <Text className={styles.muted} data-testid="sync-activity-today">
              {c.health.records_fetched_today} fetched · {c.health.duplicates_skipped_today} skipped
            </Text>
          )}
        </div>
      </TableCell>
      <TableCell>
        <CredentialsCell
        />
      </TableCell>
      <TableCell>
        <Text className={styles.idCell} data-testid="connector-id-cell">
          {c.connector_id.slice(0, 8)}…
        </Text>
      </TableCell>
    </TableRow>
  );
}

// ── Page ──────────────────────────────────────────────────────────────────────

export function ConnectorsPage() {
  const styles = useStyles();
  const { connectors, loading, error, reload } = useConnectors();
  const { canManage } = useConnectorPermissions();

  return (
    <>
      <PageHeader
        title="Connectors"
        subtitle="Manage source system integrations"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Connectors' }]}
      />

      {error && (
        <div className={styles.errorBanner} role="alert" data-testid="connectors-error">
          Failed to load connectors: {error}
        </div>
      )}

      <div className={styles.toolbar}>
        <Text className={styles.sectionTitle}>Installed Connectors</Text>
        {/* Registration is a ConnectorManage route, so it is not part of a non-admin's interface.
            For an admin the EXISTING disabled state is preserved unchanged: the feature is still
            unbuilt, and being an admin is not a reason to offer something that does not work. */}
        {canManage && (
          <Tooltip content="Connector setup coming soon" relationship="description">
            <Button appearance="primary" icon={<AddRegular />} disabled>
              Add Connector
            </Button>
          </Tooltip>
        )}
      </div>

      {loading && (
        <div className={styles.loadingContainer} data-testid="connectors-loading">
          <Spinner size="medium" />
          <Text style={{ fontSize: '13px', color: tokens.colorNeutralForeground3 }}>
            Loading connectors…
          </Text>
        </div>
      )}

      {!loading && !error && connectors.length === 0 && (
        <EmptyState
          icon={<PlugConnectedRegular style={{ fontSize: 40 }} />}
          heading="No connectors configured yet"
          body="Connector setup is coming soon. Once available, you'll connect source systems here to start ingesting events into Orqentra."
        />
      )}

      {!loading && connectors.length > 0 && (
        <Table aria-label="Installed connectors" data-testid="connectors-table">
          <TableHeader>
            <TableRow>
              <TableHeaderCell>Connector</TableHeaderCell>
              <TableHeaderCell style={{ width: '130px' }}>Type</TableHeaderCell>
              <TableHeaderCell style={{ width: '110px' }}>Health</TableHeaderCell>
              <TableHeaderCell style={{ width: '150px' }}>Last Sync</TableHeaderCell>
              <TableHeaderCell style={{ width: '110px' }}>Events Today</TableHeaderCell>
              <TableHeaderCell style={{ width: '130px' }}>Credentials</TableHeaderCell>
              <TableHeaderCell style={{ width: '110px' }}>ID</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {connectors.map(c => (
              <ConnectorRow key={c.connector_id} c={c} onRefresh={reload} />
            ))}
          </TableBody>
        </Table>
      )}

      {!loading && (
        <div style={{ marginTop: '20px', display: 'flex', justifyContent: 'flex-end' }}>
          <Button
            appearance="subtle"
            icon={<ArrowClockwiseRegular />}
            onClick={reload}
            data-testid="connectors-reload"
          >
            Reload
          </Button>
        </div>
      )}
    </>
  );
}
