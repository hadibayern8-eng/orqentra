import { useState } from 'react';
import {
  tokens,
  Table, TableHeader, TableHeaderCell, TableBody, TableRow, TableCell, TableCellLayout,
  Text, Badge, Button, Spinner,
} from '@fluentui/react-components';
import {
  ArrowClockwiseRegular,
  PlugConnectedRegular, SettingsRegular,
} from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { EmptyState } from '@/components/EmptyState';
import { AddConnectorDialog } from '@/components/AddConnectorDialog';
import { ConnectorConfigurationPanel } from '@/components/ConnectorConfigurationPanel';
import { GenericConnectorActionRow } from '@/components/GenericConnectorActionRow';
import { useConnectorStyles } from '@/components/connectorStyles';
import { useConnectors } from '@/hooks/useConnectors';
import { useConnectorPermissions } from '@/hooks/useConnectorPermissions';
import { resolveActionRow } from '@/connectors/adapterRegistry';
import { CONNECTOR_ADAPTERS } from '@/connectors/connectorAdapters';
import type { Connector } from '@/types/connector';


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
  const styles = useConnectorStyles();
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
  const styles = useConnectorStyles();
  const { canManage } = useConnectorPermissions();
  const [latestSyncAt, setLatestSyncAt] = useState<string | null>(null);

  // WHICH action row. The page does not know Odoo exists: it asks the registry what this
  // connector's source system registered, and an unregistered adapter gets the GENERIC row, whose
  // operations come from this connector's own capabilities response (AF-4). `source_system` is a
  // lookup key here and never a module path - see adapterRegistry.
  const ActionRow = resolveActionRow(CONNECTOR_ADAPTERS, c.source_system, GenericConnectorActionRow);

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
          {/* GENERIC, for every adapter. Configuration is schema-driven and connector-id
              addressed, so it works for a connector this bundle has never heard of. It used to
              live inside the Odoo action row, which meant any other source system rendered no
              way to configure itself at all. */}
          {canManage && (
            <div className={styles.actions} data-testid="generic-connector-actions">
              <ConnectorConfigurationPanel connectorId={c.connector_id} onSaved={onRefresh} />
            </div>
          )}

          {/* ADAPTER-SPECIFIC when registered, otherwise the capability-driven generic row. */}
          <ActionRow c={c} onRefresh={onRefresh} onLatestSync={setLatestSyncAt} />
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
  const styles = useConnectorStyles();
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
        {/* Registration is a ConnectorManage route, so it is not part of a non-admin's interface: the
            entry point is ABSENT for every other role, not disabled. AF-1/AF-2: catalog type choice,
            registration review, Create, then the generic configuration editor for the returned
            connector_id. Every list refresh goes through the page's one loader. The API remains the
            authorization boundary. */}
        {canManage && <AddConnectorDialog onConnectorsChanged={reload} />}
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
          body={canManage
            ? 'Use Add Connector to connect a source system and start ingesting events into Orqentra.'
            : 'Connected source systems will appear here once an administrator adds them.'}
        />
      )}

      {!loading && connectors.length > 0 && (
        // The six fixed-width columns total 740px; below that plus room for the Connector column (its name, Configure
        // and the row actions) the fixed table layout collapsed that column to zero and its controls slid underneath
        // the neighbouring cells, unclickable (AF-5, 1024px). A minimum width keeps the column usable and the table
        // scrolls sideways inside its own region instead; at desktop widths the table is wider and nothing changes.
        <div style={{ overflowX: 'auto' }} data-testid="connectors-table-region">
        <Table aria-label="Installed connectors" data-testid="connectors-table" style={{ minWidth: '1000px' }}>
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
        </div>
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
