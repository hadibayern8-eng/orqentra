import { makeStyles, tokens, Text, Button, Input } from '@fluentui/react-components';
import { WarningRegular, CodeRegular, KeyRegular, DocumentRegular, PlugConnectedRegular } from '@fluentui/react-icons';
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
  cardTitle: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
    marginBottom: '8px',
  },
  cardBody: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
    lineHeight: '1.5',
    marginBottom: '12px',
  },
  tokenRow: {
    display: 'flex',
    gap: '8px',
    alignItems: 'center',
    marginBottom: '8px',
  },
  monoValue: {
    fontFamily: 'monospace',
    fontSize: '12px',
    background: tokens.colorNeutralBackground3,
    padding: '4px 8px',
    borderRadius: '4px',
    color: tokens.colorNeutralForeground2,
    flex: 1,
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
  },
  webhookRow: {
    display: 'flex',
    gap: '8px',
    alignItems: 'center',
  },
});

export function DeveloperPortalPage() {
  const styles = useStyles();
  return (
    <>
      <PageHeader
        title="Developer Portal"
        subtitle="API keys, webhooks, event schema reference, and SDK downloads"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Developer Portal' }]}
      />
      <div className={styles.banner}>
        <WarningRegular style={{ fontSize: 14 }} />
        PLACEHOLDER — Developer tools are structural only. Not connected to API.
      </div>

      <div className={styles.grid}>
        {/* API Keys */}
        <div className={styles.card}>
          <Text className={styles.cardTitle}><KeyRegular /> API Keys</Text>
          <Text className={styles.cardBody}>
            Generate and manage API keys for programmatic access. Keys are scoped to your organization and can be restricted by role.
          </Text>
          <div className={styles.tokenRow}>
            <span className={styles.monoValue}>orq_live_••••••••••••••••••••••••••••••</span>
            <Button size="small" appearance="outline" disabled>Reveal</Button>
            <Button size="small" appearance="outline" disabled>Revoke</Button>
          </div>
          <Button size="small" appearance="primary" disabled>Generate New Key</Button>
        </div>

        {/* Webhooks */}
        <div className={styles.card}>
          <Text className={styles.cardTitle}><PlugConnectedRegular /> Webhooks</Text>
          <Text className={styles.cardBody}>
            Register webhook endpoints to receive real-time push notifications when events, incidents, or alert thresholds are triggered.
          </Text>
          <div className={styles.webhookRow}>
            <Input placeholder="https://your-endpoint.example.com/orqentra" disabled style={{ flex: 1 }} />
            <Button size="small" appearance="primary" disabled>Register</Button>
          </div>
        </div>

        {/* Event Schema Reference */}
        <div className={styles.card}>
          <Text className={styles.cardTitle}><DocumentRegular /> Event Schema Reference</Text>
          <Text className={styles.cardBody}>
            Browse the Universal Event Schema. Explore field definitions, required headers, and payload examples for every event type and connector.
          </Text>
          <Button size="small" appearance="outline" disabled>Open Schema Browser</Button>
        </div>

        {/* SDK & Downloads */}
        <div className={styles.card}>
          <Text className={styles.cardTitle}><CodeRegular /> SDK & Downloads</Text>
          <Text className={styles.cardBody}>
            Download official client libraries for Node.js, Python, Go, and Java. Access OpenAPI specifications, Postman collections, and CLI tools.
          </Text>
          <Button size="small" appearance="outline" disabled>View Downloads</Button>
        </div>
      </div>
    </>
  );
}
