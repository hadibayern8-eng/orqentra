import {
  makeStyles, tokens, Text, Badge, Button, Spinner,
  Table, TableHeader, TableHeaderCell, TableBody, TableRow, TableCell, TableCellLayout,
} from '@fluentui/react-components';
import { ArrowClockwiseRegular, DocumentSearchRegular } from '@fluentui/react-icons';
import { PageHeader }    from '@/components/PageHeader';
import { SeverityBadge } from '@/components/SeverityBadge';
import { EmptyState }    from '@/components/EmptyState';
import { useEvents }     from '@/hooks/useEvents';
import {
  effectiveSeverity, effectiveSource, formatEventTime,
} from '@/utils/eventKpis';

const useStyles = makeStyles({
  toolbar: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '16px',
  },
  toolbarMeta: {
    fontSize: '12px',
    color: tokens.colorNeutralForeground3,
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
  tableRow: {
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
  },
  muted: {
    color: tokens.colorNeutralForeground3,
    fontSize: '12px',
  },
  timeStack: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
  },
  sourceStack: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
  },
});

export function LiveDashboardPage() {
  const styles = useStyles();
  const { events, loading, error, refetch } = useEvents(50);

  return (
    <>
      <PageHeader
        title="Live Dashboard"
        subtitle="Real-time event feed"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Live Dashboard' }]}
      />

      <div className={styles.toolbar}>
        <Text className={styles.toolbarMeta}>
          {loading ? 'Loading…' : `${events.length} event${events.length !== 1 ? 's' : ''} loaded`}
        </Text>
        <Button
          appearance="subtle"
          icon={<ArrowClockwiseRegular />}
          onClick={refetch}
          disabled={loading}
        >
          Refresh
        </Button>
      </div>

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
        <div className={styles.loadingContainer} data-testid="live-loading">
          <Spinner size="medium" label="Loading events…" />
        </div>
      )}

      {!error && !loading && events.length === 0 && (
        <EmptyState
          icon={<DocumentSearchRegular style={{ fontSize: 40 }} />}
          heading="No events found"
          body="No events have been received from connected source systems yet."
          actionLabel="Refresh"
          onAction={refetch}
        />
      )}

      {!error && !loading && events.length > 0 && (
        <Table aria-label="Live event stream">
          <TableHeader>
            <TableRow>
              <TableHeaderCell style={{ width: '155px' }}>Ingested</TableHeaderCell>
              <TableHeaderCell style={{ width: '90px'  }}>Severity</TableHeaderCell>
              <TableHeaderCell style={{ width: '150px' }}>Source</TableHeaderCell>
              <TableHeaderCell style={{ width: '130px' }}>System / Category</TableHeaderCell>
              <TableHeaderCell style={{ width: '160px' }}>Category</TableHeaderCell>
              <TableHeaderCell style={{ width: '140px' }}>Department</TableHeaderCell>
              <TableHeaderCell style={{ width: '120px' }}>Location</TableHeaderCell>
              <TableHeaderCell>Status</TableHeaderCell>
            </TableRow>
          </TableHeader>
          <TableBody>
            {events.map(ev => (
              <TableRow key={ev.event_id} className={styles.tableRow}>
                <TableCell>
                  <div className={styles.timeStack}>
                    <Text size={200} data-testid="ingestion-time">
                      {formatEventTime(ev.ingestion_time)}
                    </Text>
                    <Text className={styles.muted} title="Odoo order time">
                      order: {formatEventTime(ev.event_time)}
                    </Text>
                  </div>
                </TableCell>
                <TableCell>
                  <SeverityBadge severity={effectiveSeverity(ev)} size="small" />
                </TableCell>
                <TableCell>
                  <TableCellLayout>
                    <div className={styles.sourceStack}>
                      <Text size={200}>{effectiveSource(ev)}</Text>
                      {(() => {
                        const model   = ev.payload?.['_source_record_model'];
                        const evtType = ev.payload?.['_source_event_type'];
                        const parts   = [model, evtType].filter((s): s is string => typeof s === 'string' && s !== '');
                        return parts.length > 0
                          ? <Text className={styles.muted}>{parts.join(' · ')}</Text>
                          : null;
                      })()}
                    </div>
                  </TableCellLayout>
                </TableCell>
                <TableCell>
                  <Text size={200}>{ev.source_system}</Text>
                  <Text className={styles.muted}>&nbsp;·&nbsp;{ev.source_category}</Text>
                </TableCell>
                <TableCell>
                  <Text size={200}>{ev.category}</Text>
                  <Text className={styles.muted}>&nbsp;·&nbsp;{ev.subcategory}</Text>
                </TableCell>
                <TableCell>
                  <Text size={200}>{ev.department ?? '—'}</Text>
                </TableCell>
                <TableCell>
                  <Text size={200}>{ev.location ?? '—'}</Text>
                </TableCell>
                <TableCell>
                  {ev.entity_resolution_status ? (
                    <Badge size="small" appearance="outline">
                      {ev.entity_resolution_status}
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
    </>
  );
}
