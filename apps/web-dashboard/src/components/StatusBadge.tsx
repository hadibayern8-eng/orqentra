import { makeStyles } from '@fluentui/react-components';
import type { ConnectorHealth, IncidentStatus } from '@/types/ui';

type StatusValue = ConnectorHealth | IncidentStatus | 'active' | 'inactive' | 'pending';

interface StatusBadgeProps {
  status: StatusValue;
  size?: 'small' | 'medium';
}

const statusConfig: Record<StatusValue, { label: string; color: string; bg: string }> = {
  healthy:        { label: 'Healthy',        color: '#16A34A', bg: 'rgba(22, 163, 74, 0.12)' },
  degraded:       { label: 'Degraded',       color: '#D97706', bg: 'rgba(217, 119, 6, 0.12)' },
  failed:         { label: 'Failed',         color: '#DC2626', bg: 'rgba(220, 38, 38, 0.12)' },
  disabled:       { label: 'Disabled',       color: '#6B7280', bg: 'rgba(107, 114, 128, 0.12)' },
  open:           { label: 'Open',           color: '#3478F6', bg: 'rgba(52, 120, 246, 0.12)' },
  in_progress:    { label: 'In Progress',    color: '#7C3AED', bg: 'rgba(124, 58, 237, 0.12)' },
  awaiting_rca:   { label: 'Awaiting RCA',   color: '#EA580C', bg: 'rgba(234, 88, 12, 0.12)' },
  resolved:       { label: 'Resolved',       color: '#16A34A', bg: 'rgba(22, 163, 74, 0.12)' },
  closed:         { label: 'Closed',         color: '#6B7280', bg: 'rgba(107, 114, 128, 0.12)' },
  active:         { label: 'Active',         color: '#16A34A', bg: 'rgba(22, 163, 74, 0.12)' },
  inactive:       { label: 'Inactive',       color: '#6B7280', bg: 'rgba(107, 114, 128, 0.12)' },
  pending:        { label: 'Pending',        color: '#D97706', bg: 'rgba(217, 119, 6, 0.12)' },
};

const useStyles = makeStyles({
  badge: {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '4px',
    borderRadius: '9999px',
    fontWeight: '500',
    whiteSpace: 'nowrap',
  },
  small: {
    fontSize: '11px',
    lineHeight: '16px',
    padding: '1px 8px',
  },
  medium: {
    fontSize: '12px',
    lineHeight: '20px',
    padding: '2px 10px',
  },
});

export function StatusBadge({ status, size = 'medium' }: StatusBadgeProps) {
  const styles = useStyles();
  const config = statusConfig[status] ?? statusConfig.inactive;

  return (
    <span
      className={`${styles.badge} ${styles[size]}`}
      style={{ color: config.color, backgroundColor: config.bg }}
      data-status={status}
      role="status"
      aria-label={`Status: ${config.label}`}
    >
      {config.label}
    </span>
  );
}
