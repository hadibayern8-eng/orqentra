import { makeStyles, tokens, Text, Input, Button, Divider } from '@fluentui/react-components';
import { WarningRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';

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
  card: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '20px',
    marginBottom: '20px',
  },
  sectionTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    marginBottom: '16px',
  },
  fieldGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '16px',
    marginBottom: '16px',
    '@media (max-width: 700px)': {
      gridTemplateColumns: '1fr',
    },
  },
  fieldLabel: {
    fontSize: '12px',
    fontWeight: '500',
    color: tokens.colorNeutralForeground2,
    marginBottom: '4px',
    display: 'block',
  },
  actions: {
    display: 'flex',
    gap: '8px',
    justifyContent: 'flex-end',
    marginTop: '4px',
  },
});

export function OrganizationSettingsPage() {
  const styles = useStyles();
  return (
    <>
      <PageHeader
        title="Organization Settings"
        subtitle="Organization profile, timezone, and configuration"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Organization Settings' }]}
      />
      <div className={styles.banner}>
        <WarningRegular style={{ fontSize: 14 }} />
        PLACEHOLDER — Form fields are structural only. Not connected to API.
      </div>

      {/* Organization profile */}
      <div className={styles.card}>
        <Text className={styles.sectionTitle}>Organization Profile</Text>
        <div className={styles.fieldGrid}>
          <div>
            <label className={styles.fieldLabel} htmlFor="org-name">Organization Name</label>
            <Input id="org-name" placeholder="e.g. Your Organization" disabled style={{ width: '100%' }} />
          </div>
          <div>
            <label className={styles.fieldLabel} htmlFor="org-slug">Slug</label>
            <Input id="org-slug" placeholder="e.g. your-organization" disabled style={{ width: '100%' }} />
          </div>
          <div>
            <label className={styles.fieldLabel} htmlFor="org-timezone">Timezone</label>
            <Input id="org-timezone" placeholder="e.g. UTC, America/New_York" disabled style={{ width: '100%' }} />
          </div>
          <div>
            <label className={styles.fieldLabel} htmlFor="org-industry">Industry</label>
            <Input id="org-industry" placeholder="e.g. Manufacturing" disabled style={{ width: '100%' }} />
          </div>
        </div>
        <div className={styles.actions}>
          <Button appearance="subtle" disabled>Cancel</Button>
          <Button appearance="primary" disabled>Save Changes</Button>
        </div>
      </div>

      <Divider />

      {/* Departments */}
      <div className={styles.card} style={{ marginTop: 20 }}>
        <Text className={styles.sectionTitle}>Departments</Text>
        <Text style={{ fontSize: 13, color: '#6B7280' }}>
          Department management will appear here. Used for event routing, alert targeting, and executive reports.
        </Text>
      </div>
    </>
  );
}
