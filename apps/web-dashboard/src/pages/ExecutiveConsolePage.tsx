import { makeStyles, tokens, Text, Button, Textarea, Divider } from '@fluentui/react-components';
import { WarningRegular, SendRegular, SparkleRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';

const SUGGESTED_QUESTIONS = [
  'What are the top 3 risks facing the organization this week?',
  'Which systems pose the highest operational risk this month?',
  'Summarize open incidents with SLA breach risk.',
  'What was the root cause of last week\'s production delay?',
  'Which connectors are degraded and what is the impact?',
  'Show me forecast risks with >70% probability.',
];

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
  queryBox: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '8px',
    padding: '20px',
    marginBottom: '24px',
  },
  queryLabel: {
    fontSize: '14px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
    marginBottom: '12px',
    display: 'flex',
    alignItems: 'center',
    gap: '8px',
  },
  queryInput: {
    width: '100%',
    marginBottom: '12px',
    fontSize: '14px',
  },
  queryActions: {
    display: 'flex',
    justifyContent: 'flex-end',
  },
  suggestedLabel: {
    fontSize: '12px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.04em',
    marginBottom: '10px',
    marginTop: '4px',
  },
  suggestedGrid: {
    display: 'grid',
    gridTemplateColumns: '1fr 1fr',
    gap: '8px',
    marginBottom: '24px',
    '@media (max-width: 800px)': {
      gridTemplateColumns: '1fr',
    },
  },
  suggestedBtn: {
    textAlign: 'left',
    padding: '10px 14px',
    fontSize: '13px',
    cursor: 'pointer',
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    backgroundColor: tokens.colorNeutralBackground2,
    color: tokens.colorNeutralForeground1,
    ':hover': {
      backgroundColor: tokens.colorNeutralBackground3,
    },
  },
  answerArea: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '8px',
    padding: '20px',
  },
  answerLabel: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
    fontStyle: 'italic',
  },
});

export function ExecutiveConsolePage() {
  const styles = useStyles();
  return (
    <>
      <PageHeader
        title="Executive Console"
        subtitle="Natural language organizational intelligence"
        breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Executive Console' }]}
      />
      <div className={styles.banner}>
        <WarningRegular style={{ fontSize: 14 }} />
        PLACEHOLDER — AI query interface. Not connected to orqentra-api SSE endpoint.
      </div>

      {/* Query input */}
      <div className={styles.queryBox}>
        <div className={styles.queryLabel}>
          <SparkleRegular style={{ fontSize: 18 }} />
          Ask anything about your organization
        </div>
        <Textarea
          className={styles.queryInput}
          placeholder="e.g. What caused last week's production delay? Which systems pose the highest risk this month?"
          resize="vertical"
          rows={3}
          disabled
          aria-label="Executive console query input (placeholder)"
        />
        <div className={styles.queryActions}>
          <Button appearance="primary" icon={<SendRegular />} disabled>
            Ask Orqentra
          </Button>
        </div>
      </div>

      {/* Suggested questions */}
      <Text className={styles.suggestedLabel}>Suggested questions</Text>
      <div className={styles.suggestedGrid}>
        {SUGGESTED_QUESTIONS.map((q) => (
          <button key={q} className={styles.suggestedBtn} disabled>
            {q}
          </button>
        ))}
      </div>

      <Divider style={{ marginBottom: '20px' }} />

      {/* Answer area */}
      <div className={styles.answerArea}>
        <Text className={styles.answerLabel}>
          Answers will stream here with inline evidence citations, related event IDs, and recommended actions.
          Every AI output includes confidence level, evidence chain, and a feedback rating.
        </Text>
      </div>
    </>
  );
}
