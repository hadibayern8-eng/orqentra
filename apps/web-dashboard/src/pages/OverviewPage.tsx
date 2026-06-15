import { useMemo } from 'react';
import {
  makeStyles, tokens, Text, Divider, Spinner, Button,
} from '@fluentui/react-components';
import {
  ShieldRegular,
  PlugConnectedRegular,
  DataTrendingRegular,
  BuildingRegular,
  HistoryRegular,
  ErrorCircleRegular,
  ArrowClockwiseRegular,
} from '@fluentui/react-icons';
import { PageHeader }    from '@/components/PageHeader';
import { KpiCard }       from '@/components/KpiCard';
import { SeverityBadge } from '@/components/SeverityBadge';
import { useEvents }     from '@/hooks/useEvents';
import {
  computeKpis, topCounts, formatEventTime,
  effectiveSeverity, effectiveSource, parseEventTimeMs,
} from '@/utils/eventKpis';
import type { Severity } from '@/types/ui';

const SEVERITY_ORDER: Severity[] = [
  'critical', 'high', 'warning', 'info', 'resolved', 'unclassified',
];

const useStyles = makeStyles({
  loadingWrapper: {
    display: 'flex',
    justifyContent: 'center',
    paddingTop: '60px',
  },
  errorWrapper: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    gap: '12px',
    padding: '40px 20px',
    textAlign: 'center',
    color: '#991B1B',
  },
  kpiGrid: {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(160px, 1fr))',
    gap: '16px',
    marginBottom: '28px',
  },
  sectionTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    marginBottom: '12px',
    marginTop: '4px',
    display: 'block',
  },
  twoColGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '20px',
    marginBottom: '28px',
    '@media (max-width: 900px)': {
      gridTemplateColumns: '1fr',
    },
  },
  section: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '16px',
  },
  fullWidthSection: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '16px',
    marginBottom: '28px',
  },
  // severity distribution
  sevRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '7px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    ':last-child': { borderBottom: 'none' },
  },
  sevCount: {
    fontSize: '13px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    minWidth: '24px',
    textAlign: 'right',
  },
  // top lists
  topRow: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '8px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    ':last-child': { borderBottom: 'none' },
  },
  topLabel: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground1,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    maxWidth: '160px',
  },
  topMeta: {
    fontSize: '12px',
    color: tokens.colorNeutralForeground3,
    whiteSpace: 'nowrap',
  },
  emptyNote: {
    fontSize: '12px',
    color: tokens.colorNeutralForeground3,
    fontStyle: 'italic',
    padding: '8px 0',
    display: 'block',
  },
  // recent events
  recentHeaderRow: {
    display: 'grid',
    gridTemplateColumns: '130px 80px 140px 1fr 120px',
    gap: '12px',
    padding: '0 0 8px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    fontSize: '11px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
  },
  recentRow: {
    display: 'grid',
    gridTemplateColumns: '130px 80px 140px 1fr 120px',
    alignItems: 'center',
    gap: '12px',
    padding: '8px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    ':last-child': { borderBottom: 'none' },
    fontSize: '12px',
  },
  recentTime: {
    color: tokens.colorNeutralForeground3,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  recentSource: {
    color: tokens.colorNeutralForeground1,
    fontWeight: '500',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  recentCat: {
    color: tokens.colorNeutralForeground3,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  recentDept: {
    color: tokens.colorNeutralForeground3,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
});

export function OverviewPage() {
  const styles = useStyles();
  const { events, loading, error, refetch } = useEvents(200);

  const kpis         = useMemo(() => computeKpis(events), [events]);
  const topSystems   = useMemo(() => topCounts(events, e => e.source_system), [events]);
  const topCats      = useMemo(() => topCounts(events, e => e.source_category), [events]);
  const topDepts     = useMemo(() => topCounts(events, e => e.department), [events]);
  const recentEvents = useMemo(
    () =>
      [...events]
        .sort(
          (a, b) =>
            parseEventTimeMs(b.event_time || b.ingestion_time) -
            parseEventTimeMs(a.event_time || a.ingestion_time),
        )
        .slice(0, 10),
    [events],
  );

  if (loading) {
    return (
      <div data-testid="overview-loading" className={styles.loadingWrapper}>
        <Spinner size="medium" label="Loading overview…" />
      </div>
    );
  }

  if (error) {
    return (
      <div role="alert" className={styles.errorWrapper}>
        <ErrorCircleRegular style={{ fontSize: 32, color: '#DC2626' }} />
        <Text>Failed to load overview: {error}</Text>
        <Button
          appearance="primary"
          icon={<ArrowClockwiseRegular />}
          onClick={refetch}
        >
          Retry
        </Button>
      </div>
    );
  }

  return (
    <>
      <PageHeader
        title="Overview"
        subtitle="Organization health at a glance"
        breadcrumbs={[{ label: 'Overview' }]}
      />

      {/* KPI row */}
      <div className={styles.kpiGrid}>
        <KpiCard label="Total Events"      value={kpis.total} />
        <KpiCard label="Last 24 Hours"     value={kpis.last24h} />
        <KpiCard label="Critical"          value={kpis.bySeverity.critical} />
        <KpiCard label="High"              value={kpis.bySeverity.high} />
        <KpiCard label="Open / Unresolved" value={kpis.openCount} />
        <KpiCard label="Source Systems"    value={kpis.sourceSystemsCount} />
        <KpiCard label="Departments"       value={kpis.departmentsCount} />
      </div>

      <Divider style={{ marginBottom: '24px' }} />

      {/* Severity distribution + Top source systems */}
      <div className={styles.twoColGrid}>
        <div className={styles.section}>
          <Text className={styles.sectionTitle}>
            <ShieldRegular style={{ marginRight: 6 }} />
            Severity Distribution
          </Text>
          {SEVERITY_ORDER.map(sev => (
            <div key={sev} className={styles.sevRow}>
              <SeverityBadge severity={sev} size="small" />
              <span className={styles.sevCount}>{kpis.bySeverity[sev]}</span>
            </div>
          ))}
        </div>

        <div className={styles.section}>
          <Text className={styles.sectionTitle}>
            <PlugConnectedRegular style={{ marginRight: 6 }} />
            Top Source Systems
          </Text>
          {topSystems.length === 0 ? (
            <Text className={styles.emptyNote}>No data available</Text>
          ) : (
            topSystems.map(({ label, count }) => (
              <div key={label} className={styles.topRow}>
                <span className={styles.topLabel}>{label}</span>
                <span className={styles.topMeta}>
                  {count} event{count !== 1 ? 's' : ''}
                </span>
              </div>
            ))
          )}
        </div>
      </div>

      {/* Source categories + Top departments */}
      <div className={styles.twoColGrid}>
        <div className={styles.section}>
          <Text className={styles.sectionTitle}>
            <DataTrendingRegular style={{ marginRight: 6 }} />
            Source Categories
          </Text>
          {topCats.length === 0 ? (
            <Text className={styles.emptyNote}>No data available</Text>
          ) : (
            topCats.map(({ label, count }) => (
              <div key={label} className={styles.topRow}>
                <span className={styles.topLabel}>{label}</span>
                <span className={styles.topMeta}>
                  {count} event{count !== 1 ? 's' : ''}
                </span>
              </div>
            ))
          )}
        </div>

        <div className={styles.section}>
          <Text className={styles.sectionTitle}>
            <BuildingRegular style={{ marginRight: 6 }} />
            Top Departments
          </Text>
          {topDepts.length === 0 ? (
            <Text className={styles.emptyNote}>No departments available</Text>
          ) : (
            topDepts.map(({ label, count }) => (
              <div key={label} className={styles.topRow}>
                <span className={styles.topLabel}>{label}</span>
                <span className={styles.topMeta}>
                  {count} event{count !== 1 ? 's' : ''}
                </span>
              </div>
            ))
          )}
        </div>
      </div>

      {/* Recent events */}
      <div className={styles.fullWidthSection}>
        <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: '12px' }}>
          <Text className={styles.sectionTitle} style={{ marginBottom: 0 }}>
            <HistoryRegular style={{ marginRight: 6 }} />
            Recent Events
          </Text>
          {kpis.latestEventTime && (
            <Text style={{ fontSize: '12px', color: tokens.colorNeutralForeground3 }}>
              Latest: {formatEventTime(kpis.latestEventTime)}
            </Text>
          )}
        </div>

        {recentEvents.length === 0 ? (
          <Text className={styles.emptyNote}>No events available</Text>
        ) : (
          <>
            <div className={styles.recentHeaderRow}>
              <span>Time</span>
              <span>Severity</span>
              <span>Source</span>
              <span>Category</span>
              <span>Department</span>
            </div>
            {recentEvents.map(ev => (
              <div key={ev.event_id} className={styles.recentRow}>
                <span className={styles.recentTime}>
                  {formatEventTime(ev.event_time || ev.ingestion_time)}
                </span>
                <SeverityBadge severity={effectiveSeverity(ev)} size="small" />
                <span className={styles.recentSource}>{effectiveSource(ev)}</span>
                <span className={styles.recentCat}>
                  {ev.category}{ev.subcategory ? ` · ${ev.subcategory}` : ''}
                </span>
                <span className={styles.recentDept}>{ev.department ?? '—'}</span>
              </div>
            ))}
          </>
        )}
      </div>
    </>
  );
}
