import { makeStyles, tokens } from '@fluentui/react-components';
import {
  ArrowTrendingRegular,
  ArrowTrendingDownRegular,
} from '@fluentui/react-icons';
import type { KpiCardData } from '@/types/ui';

const useStyles = makeStyles({
  card: {
    backgroundColor: tokens.colorNeutralBackground2,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: '6px',
    padding: '20px',
    cursor: 'default',
    transition: 'box-shadow 0.15s ease',
    ':hover': {
      boxShadow: '0 1px 6px rgba(0,0,0,0.08)',
    },
  },
  clickable: {
    cursor: 'pointer',
  },
  label: {
    fontSize: '12px',
    fontWeight: '500',
    color: tokens.colorNeutralForeground3,
    textTransform: 'uppercase',
    letterSpacing: '0.06em',
    marginBottom: '8px',
  },
  value: {
    fontSize: '28px',
    fontWeight: '600',
    lineHeight: '1.2',
    color: tokens.colorNeutralForeground1,
    marginBottom: '8px',
  },
  trendRow: {
    display: 'flex',
    alignItems: 'center',
    gap: '4px',
    fontSize: '12px',
    fontWeight: '500',
  },
  trendPositive: {
    color: '#16A34A',
  },
  trendNegative: {
    color: '#DC2626',
  },
  trendNeutral: {
    color: tokens.colorNeutralForeground3,
  },
});

export function KpiCard({ label, value, trend, trendLabel, onClick }: KpiCardData) {
  const styles = useStyles();

  const trendClass =
    trend === undefined
      ? styles.trendNeutral
      : trend > 0
      ? styles.trendPositive
      : styles.trendNegative;

  return (
    <div
      className={`${styles.card}${onClick ? ` ${styles.clickable}` : ''}`}
      onClick={onClick}
      role={onClick ? 'button' : undefined}
      tabIndex={onClick ? 0 : undefined}
      onKeyDown={onClick ? (e) => e.key === 'Enter' && onClick() : undefined}
      aria-label={onClick ? `${label}: ${value}` : undefined}
    >
      <div className={styles.label}>{label}</div>
      <div className={styles.value}>{value}</div>
      {trend !== undefined && (
        <div className={`${styles.trendRow} ${trendClass}`}>
          {trend > 0 ? (
            <ArrowTrendingRegular style={{ fontSize: 14 }} />
          ) : (
            <ArrowTrendingDownRegular style={{ fontSize: 14 }} />
          )}
          <span>
            {trend > 0 ? '+' : ''}{trend}%{trendLabel ? ` ${trendLabel}` : ''}
          </span>
        </div>
      )}
    </div>
  );
}
