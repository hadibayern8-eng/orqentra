import { useCallback, useEffect, useState } from 'react';
import {
  makeStyles, tokens,
  Table, TableHeader, TableHeaderCell, TableBody, TableRow, TableCell,
  Text, Badge, Spinner, MessageBar, MessageBarBody, Card, CardHeader,
} from '@fluentui/react-components';
import { PageHeader } from '@/components/PageHeader';
import {
  fetchPlatformHealth, describeReason, PlatformAccessDeniedError,
  type PlatformHealth, type HealthState,
} from '@/services/platformHealthApi';

const POLL_INTERVAL_MS = 20_000;

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalL },
  card: { padding: tokens.spacingVerticalM },
  overall: { display: 'flex', alignItems: 'center', columnGap: tokens.spacingHorizontalM },
  muted: { color: tokens.colorNeutralForeground3 },
  numeric: { fontVariantNumeric: 'tabular-nums' },
});

function statusBadge(status: HealthState) {
  const appearance = status === 'healthy' ? 'success' : status === 'degraded' ? 'warning' : 'danger';
  return <Badge appearance="filled" color={appearance}>{status}</Badge>;
}

/** Renders "-" for a not-applicable metric. Never shows 0 for a stage that has none. */
function metric(value: number | null) {
  return value === null ? <Text className="muted">&mdash;</Text> : <Text>{value}</Text>;
}

export function PlatformHealthPage() {
  const styles = useStyles();
  const [health, setHealth] = useState<PlatformHealth | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [denied, setDenied] = useState(false);
  const [loading, setLoading] = useState(true);

  const load = useCallback(async () => {
    try {
      const result = await fetchPlatformHealth();
      setHealth(result);
      setError(null);
      setDenied(false);
    } catch (err) {
      if (err instanceof PlatformAccessDeniedError) {
        setDenied(true);
        setError(null);
      } else {
        setError(err instanceof Error ? err.message : 'Failed to load platform health');
      }
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load();
    const timer = setInterval(() => void load(), POLL_INTERVAL_MS);
    return () => clearInterval(timer);
  }, [load]);

  if (denied) {
    return (
      <div className={styles.root}>
        <PageHeader title="Platform Health" subtitle="Infrastructure and pipeline status" />
        <MessageBar intent="warning">
          <MessageBarBody>
            Platform health is restricted to platform operators. Your account does not have the
            platform role.
          </MessageBarBody>
        </MessageBar>
      </div>
    );
  }

  return (
    <div className={styles.root}>
      <PageHeader
        title="Platform Health"
        subtitle="Infrastructure and normalization pipeline status"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Platform Health' }]}
      />

      {error && <MessageBar intent="error"><MessageBarBody>{error}</MessageBarBody></MessageBar>}
      {loading && !health && <Spinner label="Loading platform health..." />}

      {health && (
        <>
          <Card className={styles.card}>
            <CardHeader header={<Text weight="semibold">Overall</Text>} />
            <div className={styles.overall}>
              {statusBadge(health.overall)}
              <Text className={styles.muted}>
                last checked {new Date(health.checked_at).toLocaleTimeString()}
              </Text>
            </div>
          </Card>

          <Card className={styles.card}>
            <CardHeader header={<Text weight="semibold">Infrastructure</Text>} />
            <Table size="small" aria-label="Infrastructure health">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>Component</TableHeaderCell>
                  <TableHeaderCell>Status</TableHeaderCell>
                  <TableHeaderCell>Latency</TableHeaderCell>
                  <TableHeaderCell>Detail</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {health.infrastructure.map((c) => (
                  <TableRow key={c.component}>
                    <TableCell>{c.component}</TableCell>
                    <TableCell>{statusBadge(c.status)}</TableCell>
                    <TableCell className={styles.numeric}>
                      {c.latency_ms === null ? '—' : `${c.latency_ms} ms`}
                    </TableCell>
                    <TableCell className={styles.muted}>{describeReason(c.reason) ?? ''}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Card>

          <Card className={styles.card}>
            <CardHeader
              header={<Text weight="semibold">Pipeline</Text>}
              description={
                <Text className={styles.muted}>
                  ingest &rarr; validate &rarr; resolve &rarr; classify &rarr; enrich &rarr; store
                </Text>
              }
            />
            <Table size="small" aria-label="Pipeline health">
              <TableHeader>
                <TableRow>
                  <TableHeaderCell>Stage</TableHeaderCell>
                  <TableHeaderCell>Status</TableHeaderCell>
                  <TableHeaderCell>Active consumers</TableHeaderCell>
                  <TableHeaderCell>Lag</TableHeaderCell>
                  <TableHeaderCell>Last activity</TableHeaderCell>
                  <TableHeaderCell>Freshness</TableHeaderCell>
                  <TableHeaderCell>Detail</TableHeaderCell>
                </TableRow>
              </TableHeader>
              <TableBody>
                {health.pipeline.map((s) => (
                  <TableRow key={s.stage}>
                    <TableCell>{s.stage}</TableCell>
                    <TableCell>{statusBadge(s.status)}</TableCell>
                    <TableCell className={styles.numeric}>{metric(s.active_members)}</TableCell>
                    <TableCell className={styles.numeric}>
                      {s.lag === null ? '—' : s.lag}
                    </TableCell>
                    <TableCell className={styles.muted}>
                      {s.last_processed_at
                        ? new Date(s.last_processed_at).toLocaleString()
                        : '—'}
                    </TableCell>
                    <TableCell className={styles.muted}>{s.freshness ?? '—'}</TableCell>
                    <TableCell className={styles.muted}>{describeReason(s.reason) ?? ''}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Card>
        </>
      )}
    </div>
  );
}
