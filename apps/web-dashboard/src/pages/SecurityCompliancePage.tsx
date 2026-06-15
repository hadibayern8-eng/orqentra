import { makeStyles, tokens, Text, Button } from '@fluentui/react-components';
import { WarningRegular, ShieldRegular, LockClosedRegular, PeopleRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { StatusBadge } from '@/components/StatusBadge';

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
  grid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '16px',
    '@media (max-width: 800px)': { gridTemplateColumns: '1fr' },
  },
  card: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '20px',
  },
  cardHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '12px',
  },
  cardTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
  },
  cardBody: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
    lineHeight: '1.5',
    marginBottom: '12px',
  },
});

const sections = [
  {
    title: 'MFA Policy',
    icon: <LockClosedRegular />,
    body: 'Configure multi-factor authentication requirements. Enforce for all users, admins only, or off.',
    status: 'active' as const,
  },
  {
    title: 'SSO / SAML / OIDC',
    icon: <ShieldRegular />,
    body: 'Configure identity provider integration. Supports SAML 2.0 and OIDC. Metadata exchange and test SSO flow.',
    status: 'inactive' as const,
  },
  {
    title: 'SCIM Provisioning',
    icon: <PeopleRegular />,
    body: 'Enable automatic user provisioning from your identity provider. SCIM 2.0 endpoint and bearer token management.',
    status: 'inactive' as const,
  },
  {
    title: 'Data Residency',
    icon: <ShieldRegular />,
    body: 'Current region assignment and region change request workflow. Enterprise tier required for multi-region.',
    status: 'active' as const,
  },
  {
    title: 'Retention Policies',
    icon: <LockClosedRegular />,
    body: 'Configure hot / warm / cold / archive tier durations for event data. Read-only on non-Enterprise plans.',
    status: 'active' as const,
  },
  {
    title: 'GDPR Deletion',
    icon: <ShieldRegular />,
    body: 'Initiate data deletion workflows, view deletion history, and download confirmation reports for compliance.',
    status: 'pending' as const,
  },
];

export function SecurityCompliancePage() {
  const styles = useStyles();
  return (
    <>
      <PageHeader
        title="Security & Compliance"
        subtitle="MFA, SSO, SCIM, data residency, and retention"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Security & Compliance' }]}
      />
      <div className={styles.banner}>
        <WarningRegular style={{ fontSize: 14 }} />
        PLACEHOLDER — Security controls are structural only. Not connected to API.
      </div>

      <div className={styles.grid}>
        {sections.map((s) => (
          <div key={s.title} className={styles.card}>
            <div className={styles.cardHeader}>
              <Text className={styles.cardTitle}>
                {s.icon}
                {s.title}
              </Text>
              <StatusBadge status={s.status} size="small" />
            </div>
            <Text className={styles.cardBody}>{s.body}</Text>
            <Button size="small" appearance="outline" disabled>Configure</Button>
          </div>
        ))}
      </div>
    </>
  );
}
