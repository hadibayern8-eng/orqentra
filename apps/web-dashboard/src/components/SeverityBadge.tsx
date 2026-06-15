import { makeStyles, tokens } from '@fluentui/react-components';
import { orqentraColors, severityBgColors } from '@/theme/tokens';
import type { Severity } from '@/types/ui';

interface SeverityBadgeProps {
  severity: Severity;
  size?: 'small' | 'medium';
}

const useStyles = makeStyles({
  badge: {
    display: 'inline-flex',
    alignItems: 'center',
    borderRadius: '9999px',
    fontWeight: '600',
    letterSpacing: '0.01em',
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
  critical: {
    backgroundColor: severityBgColors.critical,
    color: orqentraColors.severityCritical,
  },
  high: {
    backgroundColor: severityBgColors.high,
    color: orqentraColors.severityHigh,
  },
  warning: {
    backgroundColor: severityBgColors.warning,
    color: orqentraColors.severityWarning,
  },
  info: {
    backgroundColor: severityBgColors.info,
    color: orqentraColors.severityInfo,
  },
  resolved: {
    backgroundColor: severityBgColors.resolved,
    color: orqentraColors.severityResolved,
  },
  unclassified: {
    backgroundColor: severityBgColors.unclassified,
    color: orqentraColors.severityUnclassified,
  },
  // suppress unused warning — tokens imported for potential future use
  _tokens: { color: tokens.colorNeutralForeground1 },
});

const severityLabels: Record<Severity, string> = {
  critical: 'Critical',
  high: 'High',
  warning: 'Warning',
  info: 'Info',
  resolved: 'Resolved',
  unclassified: 'Unclassified',
};

export function SeverityBadge({ severity, size = 'medium' }: SeverityBadgeProps) {
  const styles = useStyles();
  return (
    <span
      className={`${styles.badge} ${styles[size]} ${styles[severity]}`}
      data-severity={severity}
      role="status"
      aria-label={`Severity: ${severityLabels[severity]}`}
    >
      {severityLabels[severity]}
    </span>
  );
}
