import { makeStyles, tokens, Text, Button } from '@fluentui/react-components';
import { WarningRegular, ArrowDownloadRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { KpiCard } from '@/components/KpiCard';
import { PlaceholderTable } from '@/components/PlaceholderTable';

const useStyles = makeStyles({
  banner: {
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    padding: '8px 12px',
    background: 'rgba(217, 119, 6, 0.08)',
    border: '1px solid rgba(217, 119, 6, 0.3)',
    borderRadius: '4px',
    fontSize: '12px',
    color: '#92400E',
    marginBottom: '20px',
  },
  kpiRow: {
    display: 'grid',
    gridTemplateColumns: 'repeat(4, 1fr)',
    gap: '12px',
    marginBottom: '24px',
    '@media (max-width: 900px)': { gridTemplateColumns: '1fr 1fr' },
  },
  sectionHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '12px',
    marginTop: '8px',
  },
  sectionTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
  },
});

const INVOICE_COLUMNS = [
  { key: 'period',   label: 'Billing Period' },
  { key: 'plan',     label: 'Plan',         width: '120px' },
  { key: 'events',   label: 'Events',       width: '110px' },
  { key: 'amount',   label: 'Amount',       width: '100px' },
  { key: 'status',   label: 'Status',       width: '90px' },
  { key: 'invoice',  label: 'Invoice',      width: '100px' },
];

export function UsageBillingPage() {
  const styles = useStyles();
  return (
    <>
      <PageHeader
        title="Usage & Billing"
        subtitle="Platform consumption, plan limits, and invoices"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Usage & Billing' }]}
      />
      <div className={styles.banner}>
        <WarningRegular style={{ fontSize: 14 }} />
        PLACEHOLDER — Usage data is structural only. Not connected to billing API.
      </div>

      <div className={styles.kpiRow}>
        <KpiCard label="Events This Month"    value="—" />
        <KpiCard label="Monthly Limit"        value="—" />
        <KpiCard label="Active Connectors"    value="—" />
        <KpiCard label="Current Plan"         value="—" />
      </div>

      <div className={styles.sectionHeader}>
        <Text className={styles.sectionTitle}>Invoice History</Text>
        <Button appearance="outline" icon={<ArrowDownloadRegular />} disabled size="small">
          Export
        </Button>
      </div>
      <PlaceholderTable
        columns={INVOICE_COLUMNS}
        rowCount={6}
        caption="Invoice history placeholder"
      />
    </>
  );
}
