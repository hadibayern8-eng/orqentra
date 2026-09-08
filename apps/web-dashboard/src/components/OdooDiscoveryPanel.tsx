import { makeStyles, tokens, Badge, Spinner, Text, Button, MessageBar, MessageBarBody } from '@fluentui/react-components';
import {
  CheckmarkCircleRegular, DismissCircleRegular, WarningRegular,
  DatabaseSearchRegular, ArrowSyncRegular,
} from '@fluentui/react-icons';
import type {
  ConnectorDiscoverySnapshot, ConnectorDiscoveredEntity, OdooDiscoveryDetail,
} from '@/types/connectorRead';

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

export type DiscoveryGroupStatus = 'available' | 'partial' | 'unavailable';

/** One presentation group — for Odoo, one functional domain. */
export interface DiscoveryGroup {
  group: string;
  status: DiscoveryGroupStatus;
  entities: ConnectorDiscoveredEntity[];
}

/**
 * Groups generic discovered entities for presentation. PURE — no hooks, no state, no fetching.
 *
 * The generic read contract carries a flat `entities[]` with a `group` per entity, deliberately
 * dropping the legacy backend's nested `domains[]` tree and its per-domain `status`. This rebuilds
 * exactly what the panel renders and nothing more; it does NOT reconstruct OdooSyncPlan or any other
 * backend-shaped object.
 *
 * ORDER IS INSERTION ORDER of first appearance, which reproduces the legacy domain order for free:
 * the backend emits domains sorted by key and each domain's models consecutively, so grouping in
 * arrival order yields the same sequence the nested tree did.
 *
 * STATUS REPRODUCES THE LEGACY RULE EXACTLY (OdooDiscoveryService's own derivation):
 *   0 accessible                → 'unavailable'
 *   all members accessible      → 'available'
 *   otherwise                   → 'partial'
 * Fidelity holds because the generic projection flattens EVERY catalog model, unavailable ones
 * included, so a group's member set is identical to the legacy domain's `models[]`.
 *
 * Entities with a null `group` are collected under '' — the source reported no grouping. Odoo always
 * reports one, so this is defensive rather than a rendered case.
 */
export function groupDiscoveredEntities(
  entities: readonly ConnectorDiscoveredEntity[],
): DiscoveryGroup[] {
  const order: string[] = [];
  const members = new Map<string, ConnectorDiscoveredEntity[]>();

  for (const entity of entities) {
    const key = entity.group ?? '';
    const existing = members.get(key);
    if (existing) {
      existing.push(entity);
    } else {
      members.set(key, [entity]);
      order.push(key);
    }
  }

  return order.map(key => {
    const groupEntities = members.get(key)!;
    const accessible = groupEntities.filter(e => e.accessible).length;
    const status: DiscoveryGroupStatus =
      accessible === 0 ? 'unavailable' :
      accessible === groupEntities.length ? 'available' :
      'partial';
    return { group: key, status, entities: groupEntities };
  });
}

function domainStatusBadge(status: DiscoveryGroupStatus) {
  switch (status) {
    case 'available':   return <Badge color="success"     appearance="tint" size="small">Available</Badge>;
    case 'partial':     return <Badge color="warning"     appearance="tint" size="small">Partial</Badge>;
    case 'unavailable': return <Badge color="subtle"      appearance="tint" size="small">Not installed</Badge>;
    default:            return <Badge color="informative" appearance="tint" size="small">{status}</Badge>;
  }
}

function modelStatusIcon(m: ConnectorDiscoveredEntity) {
  if (!m.available)  return <DismissCircleRegular style={{ color: tokens.colorNeutralForeground3 }} />;
  if (!m.accessible) return <DismissCircleRegular style={{ color: tokens.colorPaletteRedForeground1 }} />;
  if (m.warnings.length > 0) return <WarningRegular style={{ color: tokens.colorPaletteMarigoldForeground1 }} />;
  return <CheckmarkCircleRegular style={{ color: tokens.colorPaletteGreenForeground1 }} />;
}

// ── Sub-components ────────────────────────────────────────────────────────────

function ModelRow({ entity }: { entity: ConnectorDiscoveredEntity }) {
  const styles = useStyles();
  const rowClass =
    !entity.available ? styles.modelRow :
    !entity.accessible ? `${styles.modelRow} ${styles.modelRowDenied}` :
    entity.warnings.length > 0 ? `${styles.modelRow} ${styles.modelRowWarning}` :
    styles.modelRow;

  const tooltip = entity.access_error
    ? entity.access_error
    : entity.warnings.length > 0
    ? entity.warnings.join('; ')
    : undefined;

  return (
    <div className={rowClass} title={tooltip}>
      <span className={styles.modelName}>{entity.name}</span>
      {modelStatusIcon(entity)}
    </div>
  );
}

function DomainBlock({ group }: { group: DiscoveryGroup }) {
  const styles = useStyles();
  return (
    <div className={styles.domainBlock} data-testid={`domain-${group.group}`}>
      <div className={styles.domainHeader}>
        <span className={styles.domainTitle}>{domainLabel(group.group)}</span>
        {domainStatusBadge(group.status)}
      </div>
      {group.entities.map(e => (
        <ModelRow key={e.name} entity={e} />
      ))}
    </div>
  );
}

// ── Main panel ────────────────────────────────────────────────────────────────

export interface OdooDiscoveryPanelProps {
  /** The generic persisted snapshot — GET /v1/connectors/{connectorId}/discovery. */
  snapshot: ConnectorDiscoverySnapshot | null;
  /**
   * Odoo-only metadata — GET /v1/connectors/{connectorId}/odoo/discovery-detail.
   *
   * Independently nullable from `snapshot` ON PURPOSE: the two are fetched in parallel, and if only
   * the detail read fails the panel still renders the full entity breakdown with the four metadata
   * fields falling back to '—'. A detail failure must not blank a discovery result that arrived.
   */
  detail: OdooDiscoveryDetail | null;
  loading: boolean;
  error: string | null;
  onRunDiscovery: () => void;
}

export function OdooDiscoveryPanel({
  snapshot, detail, loading, error, onRunDiscovery,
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

  // Derived from entities[], not from a reconstructed sync plan. Both lists the panel needs come
  // from the same flat array the generic contract returns.
  const groups = snapshot ? groupDiscoveredEntities(snapshot.entities) : [];
  const recommended = snapshot
    ? snapshot.entities.filter(e => e.recommended_for_sync).map(e => e.name)
    : [];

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
          {/* Odoo-only metadata, from the discovery-detail route. `detail?.x ?? '—'` covers both a
              null field and a detail read that failed while the snapshot itself arrived. */}
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>Odoo Version</span>
            <span className={styles.metaValue}>{detail?.odoo_version ?? '—'}</span>
          </div>
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>API Mode</span>
            <span className={styles.metaValue}>{detail?.api_mode ?? '—'}</span>
          </div>
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>Timezone</span>
            <span className={styles.metaValue}>{detail?.timezone ?? '—'}</span>
          </div>
          <div className={styles.metaField}>
            <span className={styles.metaLabel}>Date Format</span>
            <span className={styles.metaValue}>{detail?.date_format ?? '—'}</span>
          </div>
        </div>
      )}

      {/* Recommended models — derived from entities[].recommended_for_sync.
          ORDER NOTE: this is the generic entity order (groups by key, models within a group in
          catalog order), not the legacy backend's curated model ranking. Accepted for C+1-D:
          replicating that Odoo-specific ranking table in React would duplicate backend domain
          knowledge for badge-chip cosmetics. */}
      {recommended.length > 0 && (
        <div className={styles.recommendedSection} data-testid="recommended-syncs">
          <div className={styles.recommendedTitle}>
            <DatabaseSearchRegular style={{ marginRight: '4px' }} />
            Recommended sync models
          </div>
          <div className={styles.recommendedList}>
            {recommended.map(m => (
              <Badge key={m} color="brand" appearance="tint" size="small">
                {m}
              </Badge>
            ))}
          </div>
        </div>
      )}

      {/* Group-by-group breakdown — derived from entities[].group */}
      {groups.length > 0 && (
        <div>
          <div className={styles.sectionHeading}>Model Availability</div>
          {groups.map(g => (
            <DomainBlock key={g.group} group={g} />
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
