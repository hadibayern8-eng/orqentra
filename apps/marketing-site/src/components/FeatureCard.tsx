import { colors, radius, shadows, typography } from '@/theme/tokens';
import type { CSSProperties, ReactNode } from 'react';

interface FeatureCardProps {
  icon: ReactNode;
  title: string;
  description: string;
  accent?: boolean;
}

export function FeatureCard({ icon, title, description, accent = false }: FeatureCardProps) {
  const cardStyle: CSSProperties = {
    backgroundColor: colors.surfaceWhite,
    border: `1px solid ${accent ? colors.primaryBlue + '40' : colors.borderGray}`,
    borderRadius: radius.lg,
    padding: '28px',
    boxShadow: shadows.card,
    display: 'flex',
    flexDirection: 'column',
    gap: '12px',
  };

  const iconWrapStyle: CSSProperties = {
    width: '44px',
    height: '44px',
    borderRadius: radius.md,
    backgroundColor: accent ? colors.primaryBlueLight : '#F3F4F6',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    flexShrink: 0,
    color: accent ? colors.primaryBlue : colors.textMuted,
    fontSize: '20px',
  };

  return (
    <div style={cardStyle}>
      <div style={iconWrapStyle}>{icon}</div>
      <h3 style={{ ...typography.headingSm, color: colors.textDark }}>{title}</h3>
      <p style={{ ...typography.bodyMd, color: colors.textMuted }}>{description}</p>
    </div>
  );
}
