import { useState } from 'react';
import {
  makeStyles,
  tokens,
  Table, TableHeader, TableHeaderCell, TableBody, TableRow, TableCell, TableCellLayout,
  Text, Badge, Button, Spinner, Tooltip,
} from '@fluentui/react-components';
import { ArrowClockwiseRegular, DocumentSearchRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { SeverityBadge } from '@/components/SeverityBadge';
import { EmptyState } from '@/components/EmptyState';
import { DetailDrawer } from '@/components/DetailDrawer';
import { useEvents } from '@/hooks/useEvents';
import type { OrqentraEvent } from '@/types/event';
import type { Severity } from '@/types/ui';

const useStyles = makeStyles({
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
  tableRow: {
    cursor: 'pointer',
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
  },
  muted: {
    color: tokens.colorNeutralForeground3,
    fontSize: '12px',
  },
  detailGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '16px',
  },
  detailField: {
    marginBottom: '4px',
  },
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
  sourceStack: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
  },
  sectionHeading: {
    fontSize: '12px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground2,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
    marginTop: '20px',
    marginBottom: '12px',
    paddingBottom: '6px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke2}`,
  },
});

function toSeverity(raw: string): Severity {
  const map: Record<string, Severity> = {
    critical: 'critical',
    high: 'high',
    warning: 'warning',
    warn: 'warning',
    info: 'info',
    resolved: 'resolved',
  };
  return map[raw.toLowerCase()] ?? 'unclassified';
}

function formatTime(raw: string): string {
  let normalized = raw.replace(' ', 'T');
  if (!normalized.includes('Z') && !normalized.includes('+')) normalized += 'Z';
  const d = new Date(normalized);
  if (isNaN(d.getTime())) return raw;
  return d.toLocaleString('en-US', {
    month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit',
  });
}

function getDisplayTitle(evt: OrqentraEvent): string {
  const t = evt.payload?.['_display_title'];
  if (typeof t === 'string' && t) return t;
  return evt.source_raw ?? evt.source_system ?? '—';
}

function getOdooSecondary(evt: OrqentraEvent): string | null {
  const model   = evt.payload?.['_source_record_model'];
  const evtType = evt.payload?.['_source_event_type'];
  const parts   = [model, evtType].filter((s): s is string => typeof s === 'string' && s !== '');
  return parts.length > 0 ? parts.join(' · ') : null;
}

function DetailField({ label, value }: { label: string; value: string | null | undefined }) {
  const styles = useStyles();
  if (value == null || value === '') return null;
  return (
    <div className={styles.detailField}>
      <div className={styles.detailLabel}>{label}</div>
      <div className={styles.detailValue}>{value}</div>
    </div>
  );
}

export function EventsPage() {
  const styles = useStyles();
  const { events, loading, error, refetch } = useEvents();
  const [selected, setSelected] = useState<OrqentraEvent | null>(null);

  const firstEntity = selected?.entities?.[0];
  const payload     = selected?.payload;

  return (
    <>
      <PageHeader
        title="Events"
        subtitle="Recent events from all connected source systems"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Events' }]}
      />

      {error && (
        <div className={styles.errorBanner} role="alert">
          <span>Failed to load events: {error}</span>
          <Button
            size="small"
            appearance="subtle"
            icon={<ArrowClockwiseRegular />}
            onClick={refetch}
          >
            Retry
          </Button>
        </div>
      )}

      {!error && loading && (
        <div className={styles.loadingContainer} data-testid="events-loading">
          <Spinner size="medium" label="Loading events…" />
        </div>
      )}

      {!error && !loading && events.length === 0 && (
        <EmptyState
          icon={<DocumentSearchRegular style={{ fontSize: 40 }} />}
          heading="No events found"
          body="No events have been received from connected source systems yet."
        />
      )}

      {!error && !loading && events.length > 0 && (
        <Table aria-label="Recent events">
          <TableHeader>
            <TableRow>
              <TableHeaderCell style={{ width: '130px' }}>Time</TableHeaderCell>
              <TableHeaderCell style={{ width: '90px' }}>Severity</TableHeaderCell>
              <TableHeaderCell style={{ width: '160px' }}>Source</TableHeaderCell>
              <TableHeaderCell style={{ width: '130px' }}>System / Category</TableHeaderCell>
              <TableHeaderCell style={{ width: '160px' }}>Category</TableHeaderCell>
              <TableHeaderCell style={{ width: '150px' }}>Department</TableHeaderCell>
              <TableHeaderCell style={{ width: '130px' }}>Location</TableHeaderCell>
              <TableHeaderCell>Status</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {events.map(evt => (
              <TableRow
                key={evt.event_id}
                className={styles.tableRow}
                onClick={() => setSelected(evt)}
              >
                <TableCell>
                  <Tooltip
                    content={`Source: ${formatTime(evt.event_time)}\nIngested: ${formatTime(evt.ingestion_time)}`}
                    relationship="description"
                  >
                    <Text size={200}>{formatTime(evt.event_time)}</Text>
                  </Tooltip>
                </TableCell>
                <TableCell>
                  <SeverityBadge severity={toSeverity(evt.preliminary_severity)} size="small" />
                </TableCell>
                <TableCell>
                  <TableCellLayout>
                    <div className={styles.sourceStack}>
                      <Text size={200}>{getDisplayTitle(evt)}</Text>
                      {getOdooSecondary(evt) && (
                        <Text className={styles.muted}>{getOdooSecondary(evt)}</Text>
                      )}
                    </div>
                  </TableCellLayout>
                </TableCell>
                <TableCell>
                  <Text size={200}>{evt.source_system}</Text>
                  <Text className={styles.muted}>&nbsp;·&nbsp;{evt.source_category}</Text>
                </TableCell>
                <TableCell>
                  <Text size={200}>{evt.category}</Text>
                  <Text className={styles.muted}>&nbsp;·&nbsp;{evt.subcategory}</Text>
                </TableCell>
                <TableCell>
                  <Text size={200}>{evt.department ?? '—'}</Text>
                </TableCell>
                <TableCell>
                  <Text size={200}>{evt.location ?? '—'}</Text>
                </TableCell>
                <TableCell>
                  {evt.entity_resolution_status ? (
                    <Badge size="small" appearance="outline">
                      {evt.entity_resolution_status}
                    </Badge>
                  ) : (
                    <Text className={styles.muted}>—</Text>
                  )}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}

      <DetailDrawer
        open={!!selected}
        onClose={() => setSelected(null)}
        title={selected ? getDisplayTitle(selected) : 'Event Detail'}
        subtitle={selected ? formatTime(selected.event_time) : undefined}
      >
        {selected && (
          <>
            <div className={styles.sectionHeading}>Event</div>
            <div className={styles.detailGrid}>
              <DetailField label="Event ID"    value={selected.event_id} />
              <DetailField label="Severity"    value={selected.preliminary_severity} />
              <DetailField label="Source"      value={getDisplayTitle(selected)} />
              <DetailField label="System"      value={selected.source_system} />
              <DetailField label="Category"    value={`${selected.category} · ${selected.subcategory}`} />
              <DetailField label="Department"  value={selected.department} />
              <DetailField label="Location"    value={selected.location} />
              <DetailField label="Resolution"  value={selected.entity_resolution_status} />
            </div>

            {payload && (
              typeof payload['order_name'] === 'string' ||
              typeof payload['partner_name'] === 'string' ||
              payload['amount_total'] != null
            ) && (
              <>
                <div className={styles.sectionHeading}>Order</div>
                <div className={styles.detailGrid}>
                  {typeof payload['order_name']   === 'string' && (
                    <DetailField label="Order Name"   value={payload['order_name']} />
                  )}
                  {typeof payload['partner_name'] === 'string' && (
                    <DetailField label="Partner"      value={payload['partner_name']} />
                  )}
                  {payload['amount_total'] != null && (
                    <DetailField label="Amount Total" value={String(payload['amount_total'])} />
                  )}
                </div>
              </>
            )}

            {firstEntity && (
              <>
                <div className={styles.sectionHeading}>Entity</div>
                <div className={styles.detailGrid}>
                  <DetailField label="Name" value={firstEntity.name} />
                  <DetailField label="Type" value={firstEntity.type} />
                  <DetailField label="Role" value={firstEntity.role} />
                </div>
              </>
            )}
          </>
        )}
      </DetailDrawer>
    </>
  );
}
