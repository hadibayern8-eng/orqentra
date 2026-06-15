import { makeStyles, tokens, Badge, Spinner, Text, Button, MessageBar, MessageBarBody } from '@fluentui/react-components';
import {
  CheckmarkCircleRegular, DismissCircleRegular, WarningRegular,
  DatabaseSearchRegular, ArrowSyncRegular,
} from '@fluentui/react-icons';
import type { OdooDiscoverySnapshot, OdooDiscoveryDomain, OdooDiscoveryModelResult } from '@/types/connector';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    gap: '16px',
    padding: '4px 0',
  },
  statusBanner: {
    padding: '10px 12px',
    borderRadius: '4px',
    fontSize: '12px',
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
  },
  statusSuccess: {
    background: 'rgba(16, 124, 16, 0.08)',
    border: '1px solid rgba(16, 124, 16, 0.25)',
    color: tokens.colorPaletteGreenForeground1,
  },
  statusFailed: {
    background: 'rgba(196, 49, 75, 0.08)',
    border: '1px solid rgba(196, 49, 75, 0.25)',
    color: tokens.colorPaletteRedForeground1,
  },
  statusPartial: {
    background: 'rgba(200, 120, 0, 0.08)',
    border: '1px solid rgba(200, 120, 0, 0.25)',
    color: tokens.colorPaletteMarigoldForeground1,
  },
  metaGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '8px',
  },
  metaField: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
  },
  metaLabel: {
    fontSize: '10px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
  },
  metaValue: {
    fontSize: '12px',
    color: tokens.colorNeutralForeground1,
    fontFamily: 'monospace',
  },
  sectionHeading: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground2,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
    paddingBottom: '6px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
    marginBottom: '6px',
  },
  domainBlock: {
    marginBottom: '12px',
  },
  domainHeader: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    marginBottom: '6px',
  },
  domainTitle: {
    fontSize: '12px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    textTransform: 'capitalize',
  },
  modelRow: {
    display: 'grid',
    gridTemplateColumns: '1fr auto',
    alignItems: 'center',
    gap: '8px',
    padding: '4px 8px',
    borderRadius: '3px',
    fontSize: '11px',
    color: tokens.colorNeutralForeground3,
    ':hover': { background: tokens.colorNeutralBackground1Hover },
  },
  modelRowWarning: {
    color: tokens.colorPaletteMarigoldForeground1,
  },
  modelRowDenied: {
    color: tokens.colorPaletteRedForeground1,
    textDecoration: 'line-through',
  },
  modelName: {
    fontFamily: 'monospace',
  },
  recommendedSection: {
    background: tokens.colorBrandBackground2,
    border: `1px solid ${tokens.colorBrandStroke2}`,
    borderRadius: '4px',
    padding: '10px 12px',
  },
  recommendedTitle: {
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorBrandForeground1,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginBottom: '6px',
  },
  recommendedList: {
    display: 'flex',
    flexWrap: 'wrap',
    gap: '4px',
  },
  discoveredAt: {
    fontSize: '10px',
    color: tokens.colorNeutralForeground4,
    textAlign: 'right',
  },
  loadingBox: {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    padding: '20px 0',
  },
});

// ── Helpers ───────────────────────────────────────────────────────────────────

function domainLabel(domain: string): string {
  const labels: Record<string, string> = {
    company_context: 'Company/Context',
    sales: 'Sales', crm: 'CRM',
    finance: 'Finance', inventory: 'Inventory',
    purchase: 'Purchase', products: 'Products',
    pos: 'Point of Sale', manufacturing: 'Manufacturing',
    projects: 'Projects & Service',
  };
  return labels[domain] ?? domain.replace(/_/g, ' ');
}

function domainStatusBadge(status: OdooDiscoveryDomain['status']) {
  switch (status) {
    case 'available':   return <Badge color="success"     appearance="tint" size="small">Available</Badge>;
    case 'partial':     return <Badge color="warning"     appearance="tint" size="small">Partial</Badge>;
    case 'unavailable': return <Badge color="subtle"      appearance="tint" size="small">Not installed</Badge>;
    default:            return <Badge color="informative" appearance="tint" size="small">{status}</Badge>;
  }
}

function modelStatusIcon(m: OdooDiscoveryModelResult) {
  if (!m.available)  return <DismissCircleRegular style={{ color: tokens.colorNeutralForeground3 }} />;
  if (!m.accessible) return <DismissCircleRegular style={{ color: tokens.colorPaletteRedForeground1 }} />;
  if (m.warnings.length > 0) return <WarningRegular style={{ color: tokens.colorPaletteMarigoldForeground1 }} />;
  return <CheckmarkCircleRegular style={{ color: tokens.colorPaletteGreenForeground1 }} />;
}

// ── Sub-components ────────────────────────────────────────────────────────────

function ModelRow({ model }: { model: OdooDiscoveryModelResult }) {
  const styles = useStyles();
  const rowClass =
    !model.available ? styles.modelRow :
    !model.accessible ? `${styles.modelRow} ${styles.modelRowDenied}` :
    model.warnings.length > 0 ? `${styles.modelRow} ${styles.modelRowWarning}` :
    styles.modelRow;

  const tooltip = model.access_error
    ? model.access_error
    : model.warnings.length > 0
    ? model.warnings.join('; ')
    : undefined;

  return (
    <div className={rowClass} title={tooltip}>
      <span className={styles.modelName}>{model.model}</span>
      {modelStatusIcon(model)}
    </div>
  );
}

function DomainBlock({ domain }: { domain: OdooDiscoveryDomain }) {
  const styles = useStyles();
  return (
    <div className={styles.domainBlock} data-testid={`domain-${domain.domain}`}>
      <div className={styles.domainHeader}>
        <span className={styles.domainTitle}>{domainLabel(domain.domain)}</span>
        {domainStatusBadge(domain.status)}
      </div>
      {domain.models.map(m => (
        <ModelRow key={m.model} model={m} />
      ))}
    </div>
  );
}

// ── Main panel ────────────────────────────────────────────────────────────────

export interface OdooDiscoveryPanelProps {
  snapshot: OdooDiscoverySnapshot | null;
  loading: boolean;
  error: string | null;
  onRunDiscovery: () => void;
}

export function OdooDiscoveryPanel({
  snapshot, loading, error, onRunDiscovery,
}: OdooDiscoveryPanelProps) {
  const styles = useStyles();

  if (loading) {
    return (
      <div className={styles.loadingBox} data-testid="discovery-loading">
        <Spinner size="small" />
        <Text size={200}>Running discovery…</Text>
      </div>
    );
  }

  if (error) {
    return (
      <MessageBar intent="error">
        <MessageBarBody>{error}</MessageBarBody>
      </MessageBar>
    );
  }

  const statusClass =
    !snapshot ? '' :
    snapshot.status === 'success' ? styles.statusSuccess :
    snapshot.status === 'failed'  ? styles.statusFailed  :
    styles.statusPartial;

  return (
    <div className={styles.root} data-testid="discovery-panel">
      {/* Status banner */}
      {snapshot && (
        <div className={`${styles.statusBanner} ${statusClass}`} data-testid="discovery-status-banner">
          {snapshot.status === 'success'
            ? <CheckmarkCircleRegular />
            : snapshot.status === 'failed'
            ? <DismissCircleRegular />
            : <WarningRegular />}
          <span>
            {snapshot.status === 'success' ? 'Discovery completed successfully'
              : snapshot.status === 'failed'  ? `Discovery failed: ${snapshot.error ?? 'unknown error'}`
              : 'Discovery completed with warnings'}
          </span>
        </div>
      )}

      {/* Connector metadata */}
      {snapshot && (
        <div className={styles.metaGrid} data-testid="discovery-meta">
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>Odoo Version</span>
            <span className={styles.metaValue}>{snapshot.odoo_version ?? '—'}</span>
          </div>
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>API Mode</span>
            <span className={styles.metaValue}>{snapshot.api_mode ?? '—'}</span>
          </div>
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>Timezone</span>
            <span className={styles.metaValue}>{snapshot.timezone ?? '—'}</span>
          </div>
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>Date Format</span>
            <span className={styles.metaValue}>{snapshot.date_format ?? '—'}</span>
          </div>
        </div>
      )}

      {/* Recommended sync plan */}
      {snapshot?.sync_plan?.recommended_next_syncs?.length > 0 && (
        <div className={styles.recommendedSection} data-testid="recommended-syncs">
          <div className={styles.recommendedTitle}>
            <DatabaseSearchRegular style={{ marginRight: '4px' }} />
            Recommended sync models
          </div>
          <div className={styles.recommendedList}>
            {snapshot.sync_plan.recommended_next_syncs.map(m => (
              <Badge key={m} color="brand" appearance="tint" size="small">
                {m}
              </Badge>
            ))}
          </div>
        </div>
      )}

      {/* Domain-by-domain breakdown */}
      {snapshot?.sync_plan?.domains?.length > 0 && (
        <div>
          <div className={styles.sectionHeading}>Model Availability</div>
          {snapshot.sync_plan.domains.map(d => (
            <DomainBlock key={d.domain} domain={d} />
          ))}
        </div>
      )}

      {/* No discovery yet */}
      {!snapshot && !loading && (
        <div style={{ textAlign: 'center', padding: '20px 0', color: tokens.colorNeutralForeground3, fontSize: '12px' }}>
          No discovery snapshot found.{' '}
          <span
            style={{ color: tokens.colorBrandForeground1, cursor: 'pointer' }}
            onClick={onRunDiscovery}
            data-testid="run-discovery-inline-link"
          >
            Run Discovery
          </span>{' '}
          to detect available models.
        </div>
      )}

      {/* Re-run button */}
      {snapshot && (
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
          <span className={styles.discoveredAt}>
            Discovered {new Date(snapshot.discovered_at).toLocaleString(undefined, {
              month: 'short', day: 'numeric',
              hour: '2-digit', minute: '2-digit',
            })}
          </span>
          <Button
            size="small"
            appearance="subtle"
            icon={<ArrowSyncRegular />}
            onClick={onRunDiscovery}
            data-testid="rerun-discovery-button"
          >
            Re-run
          </Button>
        </div>
      )}
    </div>
  );
}
