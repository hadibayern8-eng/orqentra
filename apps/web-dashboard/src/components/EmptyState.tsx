import { makeStyles, tokens, Text, Button } from '@fluentui/react-components';
import type { JSX } from 'react';

interface EmptyStateProps {
  icon?: JSX.Element;
  heading: string;
  body: string;
  actionLabel?: string;
  onAction?: () => void;
}

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '64px 24px',
    gap: '12px',
    textAlign: 'center',
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
  },
  iconWrapper: {
    color: tokens.colorNeutralForeground3,
    fontSize: '40px',
    lineHeight: '1',
    marginBottom: '4px',
  },
  heading: {
    fontSize: '15px',
    fontWeight: '600',
    color: tokens.colorNeutralForeground1,
  },
  body: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
    maxWidth: '360px',
  },
});

export function EmptyState({ icon, heading, body, actionLabel, onAction }: EmptyStateProps) {
  const styles = useStyles();
  return (
    <div className={styles.root} role="status">
      {icon && <div className={styles.iconWrapper}>{icon}</div>}
      <Text className={styles.heading}>{heading}</Text>
      <Text className={styles.body}>{body}</Text>
      {actionLabel && onAction && (
        <Button appearance="primary" onClick={onAction} style={{ marginTop: '4px' }}>
          {actionLabel}
        </Button>
      )}
    </div>
  );
}
